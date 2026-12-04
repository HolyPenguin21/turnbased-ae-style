using System.Collections;
using Game.Cards;
using Game.Combat;
using Game.Multiplayer;
using Game.Units;
using UnityEngine;

namespace Game.UI
{
    // A live challenge with a person on another machine (S15b, Protocol.md §3.7).
    // Authority (this machine plays the turn): that person's side reads its inputs from an IChallengeInputSource (the
    // ChallengeMirror) and this popup executes them on its session like a click; once the side has gone to the AI (a
    // timeout, a failed mirror) RunAiTurn finishes it.
    // Mirror (this machine owns the remote side): the popup shows the authority's steps as they come (TryTakeEvent) and
    // opens its own side's controls on its own decision turn; Spend, a tactic and Accept go to the authority instead of
    // the session and come back as steps. The result is shown from the authority's close; nothing reaches the world here.
    public partial class BattleAttackPopupUI
    {
        private IChallengeInputSource _inputSource;
        private ChallengeMirror _mirror;
        // The person here acted; the controls stay closed until the authority's next step.
        private bool _mirrorAwaitingEcho;
        // ... and after Accept, until the authority's turn order moves on (the card played with it comes back first).
        private bool _mirrorTurnEnded;

        // A side decided elsewhere still has something to decide: Luck to spend on a miss (with a hero), or a playable
        // tactic. Both ends ask the same of the same state, so neither waits for a turn the other has ended.
        private bool SideHasDecision(bool defenderSide)
        {
            if (_challengeSession == null) return false;
            UnitData hero = defenderSide ? _defenderHero : _attackerHero;
            return hero != null && _challengeSession.CanSpend(defenderSide) || _challengeSession.HasTactic(defenderSide);
        }

        // ---- Authority ----

        private IEnumerator RunRemoteTurn(bool isDefenderTurn)
        {
            IChallengeInputSource source = _inputSource;
            int generation = _presentationGeneration;
            bool Cancelled() => generation != _presentationGeneration || _challengeSession == null || _challengeSession.IsCancelled;
            while (source.Owns(isDefenderTurn) && SideHasDecision(isDefenderTurn))
            {
                bool got = false;
                ChallengeInput input = default;
                yield return source.NextInput(isDefenderTurn, i => { input = i; got = true; }, Cancelled);
                if (Cancelled()) yield break;
                if (!got) break;
                if (input.Kind == ChallengeInputKind.EndDecisionTurn) yield break;   // RunDuel closes the turn
                CardData card = input.Kind == ChallengeInputKind.PlayTactic ? HandCard(isDefenderTurn, input.CardRuntimeId) : null;
                ChallengeInputResult result = _challengeSession.Execute(input);
                if (!result.Accepted) continue;
                if (input.Kind == ChallengeInputKind.SpendLuck)
                {
                    SyncChallengePresentationState();
                    PlayRerollAnimation(isDefenderTurn, result.RerolledIndex);
                    if (!RunsAutomatically)
                        yield return new WaitUntil(() => _rerollAnimDone || Cancelled());
                    RefreshTacticTotals();
                }
                else if (card != null) ShowTacticResult(card);
            }
            if (Cancelled()) yield break;
            if (source.Owns(isDefenderTurn))
            {
                // Nothing (left) to decide on that side: its turn ends, as a person's here would.
                if (!RunsAutomatically && aiAcceptDelay > 0f)
                    yield return new WaitForSeconds(aiAcceptDelay);
                yield break;
            }
            yield return RunAiTurn(isDefenderTurn);
        }

        private CardData HandCard(bool defenderSide, long runtimeId)
        {
            var hand = (defenderSide ? _defender : _attacker)?.Owner?.Tactics;
            if (hand == null) return null;
            foreach (CardData card in hand.Cards)
                if (card != null && card.RuntimeId == runtimeId) return card;
            return null;
        }

        // ---- Mirror ----

        private void SubmitToAuthority(ChallengeInput input)
        {
            _mirror?.Submit(input);
            _mirrorAwaitingEcho = true;
            if (input.Kind == ChallengeInputKind.EndDecisionTurn) _mirrorTurnEnded = true;
            CloseHumanDecision();
        }

        // The popup lets go of its mirror; one not closed yet hands its side to the authority's AI.
        private void ReleaseMirror()
        {
            ChallengeMirror mirror = _mirror;
            _mirror = null;
            _inputSource = null;
            _mirrorAwaitingEcho = _mirrorTurnEnded = false;
            if (mirror != null && !mirror.IsClosed) mirror.Abandon("the challenge window closed");
        }

        private IEnumerator RunMirror(ChallengeMirror mirror, int generation)
        {
            bool Current() => generation == _presentationGeneration && ReferenceEquals(_mirror, mirror);
            _phase = Phase.InProgress;
            while (Current())
            {
                if (!mirror.TryTakeEvent(out ChallengeMirror.Event e))
                {
                    RefreshMirrorDecision(mirror);
                    yield return null;
                    continue;
                }
                _mirrorAwaitingEcho = false;
                if (e.Kind != ChallengeMirror.EventKind.Step || e.Input.Kind != ChallengeInputKind.SpendLuck
                    && e.Input.Kind != ChallengeInputKind.PlayTactic) _mirrorTurnEnded = false;
                if (_awaitingHumanDecision) CloseHumanDecision();
                switch (e.Kind)
                {
                    case ChallengeMirror.EventKind.Step:
                        yield return PresentMirrorStep(e, Current);
                        break;
                    case ChallengeMirror.EventKind.Rebuilt:
                        // The session was rebuilt from the setup and the journal: show where it stands now.
                        _challengeSession = mirror.Session;
                        _pendingTactic = null;
                        SyncChallengePresentationState();
                        attackerRow?.SetTokens(_attackerTokens);
                        defenderRow?.SetTokens(_defenderTokens);
                        attackerRow?.SetLuckDisplay(_attackerLuckRemaining);
                        defenderRow?.SetLuckDisplay(_defenderLuckRemaining);
                        RefreshTacticTotals();
                        break;
                    case ChallengeMirror.EventKind.FellBack:
                        // The authority's AI plays this side now; the result comes with the close.
                        _pendingTactic = null;
                        RefreshTacticTotals();
                        break;
                    case ChallengeMirror.EventKind.Closed:
                        ShowMirrorResult(mirror.Result);
                        yield break;
                }
            }
        }

        private IEnumerator PresentMirrorStep(ChallengeMirror.Event e, System.Func<bool> current)
        {
            if (!e.Result.Accepted) yield break;
            switch (e.Input.Kind)
            {
                case ChallengeInputKind.Roll:
                    yield return PresentRoll();
                    break;
                case ChallengeInputKind.SpendLuck:
                    SyncChallengePresentationState();
                    PlayRerollAnimation(e.Input.DefenderSide, e.Result.RerolledIndex);
                    yield return new WaitUntil(() => _rerollAnimDone || !current());
                    RefreshTacticTotals();
                    break;
                case ChallengeInputKind.PlayTactic:
                    if (e.Card != null) ShowTacticResult(e.Card);
                    break;
            }
        }

        // The person's own side opens on its own decision turn once every step is shown, while in step with the authority.
        private void RefreshMirrorDecision(ChallengeMirror mirror)
        {
            bool? turn = mirror.OpenTurn;
            bool mine = _phase == Phase.InProgress && turn.HasValue && mirror.OwnsSide(turn.Value) && mirror.Interactive
                && !_mirrorAwaitingEcho && !_mirrorTurnEnded && SideHasDecision(turn.Value);
            if (mine && !_awaitingHumanDecision)
            {
                bool side = turn.Value;
                OpenHumanDecision(side, CanSpend(side ? _defenderHero : _attackerHero) && _challengeSession.CanSpend(side));
            }
            else if (!mine && _awaitingHumanDecision) CloseHumanDecision();
        }

        // The authority's result on the same screen as offline (null: the challenge ended without one — the popup closes).
        private void ShowMirrorResult(BattleChallengeRollResult? result)
        {
            if (!result.HasValue) { Hide(); return; }
            BattleChallengeRollResult roll = result.Value;
            _phase = Phase.Resolved;
            CloseTacticDecision();
            if (_kind == ChallengeKind.CaptureKill)
                ResolveCaptureKill(BattleRules.ResolveCaptureKill(roll.AttackerTokens, roll.DefenderTokens,
                    roll.AttackerModifier, roll.DefenderModifier), new ChallengeResult(roll.AttackerTokens, roll.DefenderTokens,
                    roll.AttackerModifier, roll.DefenderModifier));
            else
                ResolveDamage(BattleRules.ResolveGroundAttack(roll.AttackerTokens, roll.DefenderTokens, _attacker, _defender,
                    Magnitudes, roll.AttackerModifier, roll.DefenderModifier), roll);
        }
    }
}
