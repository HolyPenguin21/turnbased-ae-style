using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.Map;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.UI;
using UnityEngine;

namespace Game.Turns
{
    public partial class GameTurnController
    {
        internal GameConfig SaveConfiguration => gameConfig;
        // phase: Settled for every offline save; AwaitingConfirmation only for an online snapshot (S10a). validation:
        // Settled for every save; FinalTurnSubmission / FinalReview only for the online end of a match (S11b).
        public bool CanSaveMatch(out string reason, SnapshotPhase phase = SnapshotPhase.Settled,
            MatchSaveValidation validation = MatchSaveValidation.Settled)
        {
            reason=MatchSaveEligibility.UnavailableReason(ReadSaveConditions(),phase,validation);return reason==null;
        }
        public MatchSaveConditions ReadSaveConditions() => new MatchSaveConditions
        {
            HasMatch=!string.IsNullOrWhiteSpace(GameSession.MatchId)&&TurnNumber>0,
            HumanTurn=CurrentPlayer!=null&&CurrentPlayer.IsHuman,ActorEliminated=CurrentPlayer!=null&&CurrentPlayer.IsEliminated,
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

        // The same GameTurnState in either phase; the phase only selects the eligibility rule. FinalReview (S11b): the
        // finished match has no current player; the index keeps the position the match ended on.
        public GameTurnState CaptureTurnState(SnapshotPhase phase = SnapshotPhase.Settled,
            MatchSaveValidation validation = MatchSaveValidation.Settled)
        {
            if (!CanSaveMatch(out string reason, phase, validation)) throw new InvalidOperationException(reason);
            bool finished = validation == MatchSaveValidation.FinalReview;
            if (CurrentTurnOrder == null || CurrentTurnOrder.Count == 0) throw new InvalidOperationException("The match has no turn order.");
            var state = new GameTurnState
            {
                Round = TurnNumber,
                PlayerOrder = CurrentTurnOrder.Select(p => p.PlayerId).ToArray(),
                CurrentPlayerIndex = finished ? Math.Min(_currentPlayerIndex, CurrentTurnOrder.Count - 1) : _currentPlayerIndex,
                Completed = GameSession.Players.Select(p => new PlayerTurnCount
                    { PlayerId = p.PlayerId, CompletedTurns = CompletedTurnsFor(p) }).ToArray(),
                GreetingsShown = _matchGreetingsShown.Select(p => p.PlayerId).ToArray(),
                PendingMessages = _pendingAviationMessages.Select(p => new PlayerTurnMessages
                    { PlayerId = p.Key.PlayerId, Messages = p.Value.ToArray() }).ToArray(),
            };
            if (finished) state.ValidateFinished(GameSession.Players);
            else state.Validate(GameSession.Players.Select(p => p.PlayerId), CurrentPlayer.PlayerId);
            return state;
        }

        // phase and mayAct matter online only (S10b): the snapshot's phase and this machine's right to act, which the
        // network bridge alone grants (an equal PlayerId never does). Offline both are ignored. validation: Settled except
        // the host's restore of a turn handed in with FinalTurnSubmission (S11b; its acting human may be eliminated).
        public void ResumeGame(GameTurnState state, SnapshotPhase phase = SnapshotPhase.Settled, bool mayAct = true,
            MatchSaveValidation validation = MatchSaveValidation.Settled)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            var players = GameSession.Players;
            // The settled turn is whichever living human's turn was saved (hotseat: any of them).
            var human = state.ValidateHumanTurn(players, validation);
            if(exiting)throw new InvalidOperationException("Cannot resume an outgoing scene controller.");
            Phase=StrategicTurnPhase.Ready;
            ApplyTurnPosition(state, players);
            CurrentPlayer = human;
            _gameOver = false;
            TurnConfirmed = true;
            if (LocalSeat.IsOnline) { ResumeOnline(human, phase, mayAct); return; }
            // Round/AP/income/movement/AA are already restored by their owners. Do not call
            // BeginGame, BeginNewTurn, BeginPlayerTurn or CompleteTurnConfirmation here.
            PresentRestoredWorld(human);
            RecomputeBlockedState();
            TurnStateChanged?.Invoke();
            // Hotseat: the loaded human takes the screen through the curtain (no BeginPlayerTurn —
            // that would refill movement/AA). One human: seated implicitly, nothing shown.
            ResumeSeatAfterLoad(human);
        }

        // The online finished match's map (S11b, FinalReview): the restored position, then the shared finished view at
        // once. No turn starts: no initiative, income, AI, lease or turn popup. The viewer stays this machine's player.
        internal void ResumeFinished(GameTurnState state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            var players = GameSession.Players;
            state.ValidateFinished(players);
            if(exiting)throw new InvalidOperationException("Cannot resume an outgoing scene controller.");
            PlayerSetupData local = OnlineViewer();
            ApplyTurnPosition(state, players);
            CurrentPlayer = null;
            TurnConfirmed = false;
            PresentRestoredWorld(local);
            EnterFinished(null, Survivors());
        }

        // Online the picture is always this machine's player (S10b), whoever's turn or result the world holds.
        private static PlayerSetupData OnlineViewer() => LocalSeat.Current
            ?? throw new InvalidOperationException("An online match has no local player to show.");

        // The restored world shown from viewer's side (every resume: offline, online, the finished map).
        private void PresentRestoredWorld(PlayerSetupData viewer)
        {
            VisionSystem.CurrentViewer = viewer;
            InitializeMatchPresentation();
            cardHand?.HideAiHandDebug();
            resourceBar?.HideRootDebug();
        }

        // The restored turn position and the controller's own per-match records (shared by both resumes).
        private void ApplyTurnPosition(GameTurnState state, List<PlayerSetupData> players)
        {
            var byId = players.ToDictionary(p => p.PlayerId, StringComparer.Ordinal);
            matchStarted = true; matchGeneration = GameSession.Generation;
            TurnNumber = state.Round;
            if (map != null) map.Growth.EnsureStarted(GameSession.MatchId, TurnNumber);
            CurrentTurnOrder = state.PlayerOrder.Select(id => byId[id]).ToList();
            _currentPlayerIndex = state.CurrentPlayerIndex;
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
            _commandsClosed = false;
            ConfigureStealthTurnProviders();
            _accountOutcome.Reset();
            matchResult = null;
        }

        // Online (S10b): the picture is always this machine's player, whoever's turn the snapshot holds; only the right
        // to act opens the turn. Nothing is captured or published here (the host publishes from BeginPlayerTurn).
        private void ResumeOnline(PlayerSetupData current, SnapshotPhase phase, bool mayAct)
        {
            PlayerSetupData local = OnlineViewer();
            bool plays = mayAct && LocalSeat.Is(current);
            if (mayAct && !plays) Debug.LogError("Resume: may act but the current player is not local");
            if (plays && phase == SnapshotPhase.Settled) { TurnConfirmed = true; Phase = StrategicTurnPhase.Ready; }
            else { TurnConfirmed = false; Phase = plays ? StrategicTurnPhase.AwaitingConfirmation : StrategicTurnPhase.ExternalTurn; }
            PresentRestoredWorld(local);
            RecomputeBlockedState();
            // The viewer changed with the restored world: fog, markers, events and resources redraw for it (as SeatPlayer).
            TurnStateChanged?.Invoke();
            if (plays && phase == SnapshotPhase.AwaitingConfirmation) PresentHumanTurnStart(current);
            else if (!plays && popupPanel != null) popupPanel.ShowForOther(current);
        }
    }
}
