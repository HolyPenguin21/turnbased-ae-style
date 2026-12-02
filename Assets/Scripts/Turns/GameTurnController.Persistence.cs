using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.Map;
using Game.Players;
using Game.Setup;
using Game.UI;
using UnityEngine;

namespace Game.Turns
{
    public partial class GameTurnController
    {
        internal GameConfig SaveConfiguration => gameConfig;
        // phase: Settled for every offline save; AwaitingConfirmation only for an online snapshot (S10a).
        public bool CanSaveMatch(out string reason, SnapshotPhase phase = SnapshotPhase.Settled)
        {
            reason=MatchSaveEligibility.UnavailableReason(ReadSaveConditions(),phase);return reason==null;
        }
        public MatchSaveConditions ReadSaveConditions() => new MatchSaveConditions
        {
            HasMatch=!string.IsNullOrWhiteSpace(GameSession.MatchId)&&TurnNumber>0,
            HumanTurn=CurrentPlayer!=null&&CurrentPlayer.IsHuman&&!CurrentPlayer.IsEliminated,
            TurnConfirmed=TurnConfirmed&&!_turnConfirmationInProgress&&Phase==StrategicTurnPhase.Ready,
            AwaitingConfirmation=Phase==StrategicTurnPhase.AwaitingConfirmation&&!TurnConfirmed&&!_turnConfirmationInProgress,
            GameOver=_gameOver,Restoring=MatchRestoreScope.IsRestoring||GameSession.PendingRestore!=null,
            Combat=(battleScreen!=null&&battleScreen.HasUnsettledEncounter)||(battleContactPopup!=null&&battleContactPopup.HasPendingDecision)
                ||(hexSelectionController!=null&&(hexSelectionController.IsBattleActive||
                (hexSelectionController.AviationCombatPresenter!=null&&hexSelectionController.AviationCombatPresenter.HasPendingOperation))),
            Moving=ArmyRegistry.HasMovementInProgress,
            Production=(hexSelectionController!=null&&hexSelectionController.HasProductionTransaction)
                ||(GameSession.Players!=null&&GameSession.Players.Any(p=>p?.BlueprintQuota?.HasPendingOperations==true)),
            BlockingDecision=(popupPanel!=null&&popupPanel.HasPendingDecision)||(armyViewerModal!=null&&armyViewerModal.HasPendingRename)
                ||(eventChoicePopup!=null&&eventChoicePopup.HasPendingDecision)||(eventRewardPopup!=null&&eventRewardPopup.HasPendingAcknowledgement)
                ||_aviationMessageQueue.Count>0,
            CardOperation=_attachModeActive||(cardHand!=null&&cardHand.HasPendingCardOperation)||(armyViewerModal!=null&&armyViewerModal.HasPendingCardOperation),
        };

        // The same GameTurnState in either phase; the phase only selects the eligibility rule.
        public GameTurnState CaptureTurnState(SnapshotPhase phase = SnapshotPhase.Settled)
        {
            if (!CanSaveMatch(out string reason, phase)) throw new InvalidOperationException(reason);
            var state = new GameTurnState
            {
                Round = TurnNumber,
                PlayerOrder = CurrentTurnOrder.Select(p => p.PlayerId).ToArray(),
                CurrentPlayerIndex = _currentPlayerIndex,
                Completed = GameSession.Players.Select(p => new PlayerTurnCount
                    { PlayerId = p.PlayerId, CompletedTurns = CompletedTurnsFor(p) }).ToArray(),
                GreetingsShown = _matchGreetingsShown.Select(p => p.PlayerId).ToArray(),
                PendingMessages = _pendingAviationMessages.Select(p => new PlayerTurnMessages
                    { PlayerId = p.Key.PlayerId, Messages = p.Value.ToArray() }).ToArray(),
            };
            state.Validate(GameSession.Players.Select(p => p.PlayerId), CurrentPlayer.PlayerId);
            return state;
        }

        // phase and mayAct matter online only (S10b): the snapshot's phase and this machine's right to act, which the
        // network bridge alone grants (an equal PlayerId never does). Offline both are ignored.
        public void ResumeGame(GameTurnState state, SnapshotPhase phase = SnapshotPhase.Settled, bool mayAct = true)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            var players = GameSession.Players;
            // The settled turn is whichever living human's turn was saved (hotseat: any of them).
            var human = state.ValidateHumanTurn(players);
            var byId = players.ToDictionary(p => p.PlayerId, StringComparer.Ordinal);
            if(exiting)throw new InvalidOperationException("Cannot resume an outgoing scene controller.");
            matchStarted = true;Phase=StrategicTurnPhase.Ready; matchGeneration = GameSession.Generation;
            TurnNumber = state.Round;
            if (map != null) map.Growth.EnsureStarted(GameSession.MatchId, TurnNumber);
            CurrentTurnOrder = state.PlayerOrder.Select(id => byId[id]).ToList();
            _currentPlayerIndex = state.CurrentPlayerIndex;
            CurrentPlayer = human;
            _completedTurns.Clear();
            foreach (var entry in state.Completed) _completedTurns.Add(byId[entry.PlayerId], entry.CompletedTurns);
            _matchGreetingsShown.Clear();
            foreach (string id in state.GreetingsShown) _matchGreetingsShown.Add(byId[id]);
            _pendingAviationMessages.Clear();
            foreach (var entry in state.PendingMessages)
                _pendingAviationMessages.Add(byId[entry.PlayerId], new List<string>(entry.Messages));
            _aviationMessageQueue.Clear();
            _turnConfirmationInProgress = false;
            _otherTurnPopupSuspended = false;
            _suspendedOtherTurnPlayer = null;
            _attachModeActive = false;
            _gameOver = false;
            TurnConfirmed = true;
            ConfigureStealthTurnProviders();
            _accountOutcome.Reset();
            matchResult = null;
            if (LocalSeat.IsOnline) { ResumeOnline(human, phase, mayAct); return; }
            VisionSystem.CurrentViewer = human;
            // Round/AP/income/movement/AA are already restored by their owners. Do not call
            // BeginGame, BeginNewTurn, BeginPlayerTurn or CompleteTurnConfirmation here.
            InitializeMatchPresentation();
            cardHand?.HideAiHandDebug();
            resourceBar?.HideRootDebug();
            RecomputeBlockedState();
            TurnStateChanged?.Invoke();
            // Hotseat: the loaded human takes the screen through the curtain (no BeginPlayerTurn —
            // that would refill movement/AA). One human: seated implicitly, nothing shown.
            ResumeSeatAfterLoad(human);
        }

        // Online (S10b): the picture is always this machine's player, whoever's turn the snapshot holds; only the right
        // to act opens the turn. Nothing is captured or published here (the host publishes from BeginPlayerTurn).
        private void ResumeOnline(PlayerSetupData current, SnapshotPhase phase, bool mayAct)
        {
            PlayerSetupData local = LocalSeat.Current
                ?? throw new InvalidOperationException("An online match has no local player to show.");
            VisionSystem.CurrentViewer = local;
            bool plays = mayAct && LocalSeat.Is(current);
            if (mayAct && !plays) Debug.LogError("Resume: may act but the current player is not local");
            if (plays && phase == SnapshotPhase.Settled) { TurnConfirmed = true; Phase = StrategicTurnPhase.Ready; }
            else { TurnConfirmed = false; Phase = plays ? StrategicTurnPhase.AwaitingConfirmation : StrategicTurnPhase.ExternalTurn; }
            InitializeMatchPresentation();
            cardHand?.HideAiHandDebug();
            resourceBar?.HideRootDebug();
            RecomputeBlockedState();
            // The viewer changed with the restored world: fog, markers, events and resources redraw for it (as SeatPlayer).
            TurnStateChanged?.Invoke();
            if (plays && phase == SnapshotPhase.AwaitingConfirmation) PresentHumanTurnStart(current);
            else if (!plays && popupPanel != null) popupPanel.ShowForOther(current);
        }
    }
}
