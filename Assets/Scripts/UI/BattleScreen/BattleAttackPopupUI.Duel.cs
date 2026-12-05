using System;
using System.Collections;
using System.Collections.Generic;
using Game.Cards;
using Game.Combat;
using Game.Map;
using Game.Units;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // Ground Combat roll and Luck duel: Roll Token, then alternating defender/attacker turns
    // (human or AI) until both sides decline back-to-back (see the class comment in BattleAttackPopupUI.cs).
    public partial class BattleAttackPopupUI
    {
        private void OnRollClicked()
        {
            if (_phase != Phase.NotRolled)
                return;

            BattleChallengeMode mode = _kind == ChallengeKind.CaptureKill
                ? BattleChallengeMode.CaptureKill
                : BattleChallengeMode.GroundCombat;
            _challengeSession ??= new BattleChallengeSession(
                mode, _attacker, _defender,
                _attackerTokenPoolSize, _defenderTokenPoolSize,
                _attackerLuckRemaining, _defenderLuckRemaining,
                Magnitudes, _defenderIsRetreating, tacticsCritical: _tacticsCritical);

            _phase = Phase.InProgress;
            if (rollButton != null)
                rollButton.interactable = false;
            StartCoroutine(RunRollAndDuel());
        }

        // Rolls, reveals both rows, then runs the Luck duel (see RunDuel) and resolves once it's
        // actually over — waits for both rows' own flip animation to actually land before opening
        // the duel (per the user's own request, 2026-08-24: Spend/Accept shouldn't become
        // available, and an AI shouldn't react, before the tokens are visibly done spinning).
        private IEnumerator RunRollAndDuel()
        {
            if (_challengeSession == null)
                yield break;

            _challengeSession.Execute(new ChallengeInput(ChallengeInputKind.Roll));
            yield return PresentRoll();
            FireRollThought();
            yield return RunDuel();
            Resolve();
        }

        // The fresh roll on both rows; the duel opens once the flips land (a mirror shows the authority's roll the same way).
        private IEnumerator PresentRoll()
        {
            SyncChallengePresentationState();

            var result = new ChallengeResult(_attackerTokens, _defenderTokens);

            BattleDebugLog.Write($"[RollDiag] {_kind}: {_attacker?.Name} ({_attacker?.Owner?.Nickname}) " +
                $"vs {_defender?.Name} ({_defender?.Owner?.Nickname}) -> " +
                $"attacker={BattleDebugLog.TokenString(_attackerTokens)} ({result.AttackerSuccesses} hits), " +
                $"defender={BattleDebugLog.TokenString(_defenderTokens)} ({result.DefenderSuccesses} hits), rawDamage={result.Damage}");

            // Wait for the initial roll's own flip animation to actually land before anything
            // downstream happens — the success counts, the Luck duel, and Spend/Accept becoming
            // interactable all used to fire the instant the tokens were rolled, which let a human
            // click Spend (or an AI decide) while the strip was still visibly mid-flip (per the
            // user's own request, 2026-08-24). Every later Luck-spend reroll inside the duel gets
            // the same treatment via RunHumanTurn/RunAiTurn's own wait on _rerollAnimDone.
            bool attackerAnimDone = attackerRow == null;
            bool defenderAnimDone = defenderRow == null;
            attackerRow?.SetTokens(_attackerTokens, onComplete: () => attackerAnimDone = true);
            defenderRow?.SetTokens(_defenderTokens, onComplete: () => defenderAnimDone = true);
            // Nobody human is watching this roll land (see RunsAutomatically) — don't gate the duel
            // on the flip animation actually finishing, per the user's own request (2026-08-24) to
            // stop pacing an AI-vs-AI/AI-vs-neutral fight for a spectator's benefit. SetTokens already
            // ran above so _attackerTokens/_defenderTokens are the real values either way.
            if (!RunsAutomatically)
                yield return new WaitUntil(() => attackerAnimDone && defenderAnimDone);

            PrepareTacticPresentation(HumanParticipant());
            RefreshTacticTotals();
        }

        // First-look reaction to the fresh roll, before any Luck is spent — fires for whichever
        // side(s) are AI-controlled, independent of whether that side even has a hero (a hero-less
        // side still "feels" about its own roll, it just can't act on it with Luck).
        private void FireRollThought()
        {
            if (_challengeSession == null || _onAiThought == null)
                return;
            // Equal successes kill the hunted hero, so a tie favors the hunter in Capture/Kill.
            // These are provisional tokens reactions; Luck and ability modifiers can change the result.
            bool attackerFavored = _challengeSession.Mode == BattleChallengeMode.CaptureKill
                ? _challengeSession.ResolveCaptureKillOutcome() != CaptureKillOutcome.Escaped
                : _challengeSession.RawDamage > 0;
            if (IsAiSide(_attacker))
                _onAiThought.Invoke(_attacker, attackerFavored ? AiThoughtCategory.GoodRoll : AiThoughtCategory.BadRoll, _defender?.Name);
            if (IsAiSide(_defender))
                _onAiThought.Invoke(_defender, attackerFavored ? AiThoughtCategory.BadRoll : AiThoughtCategory.GoodRoll, _attacker?.Name);
        }

        private bool IsAiSide(UnitData unit) => unit?.Owner != null && (_automateHumanSides || !Game.Players.PlayerControlRules.IsDecidedHere(unit.Owner));

        // Whether a Spend button should ever be interactable for `hero` — needs both a hero AND
        // Luck to spend from a human's own hand (an AI side spends automatically instead, see
        // RunAiTurn). NOT the same question as "should this turn pause for Accept" — a human side
        // with no hero (e.g. a CaptureKill hunter army with no hero of its own — see
        // BeginCaptureKill's own note) still has nothing to SPEND, but still clicked Roll Token and
        // still needs to see the result and click Accept themselves.
        private bool CanSpend(UnitData hero) => !_automateHumanSides && IsHumanSide(hero);

        // The Luck duel itself. Defender's Prerogative: the defender always goes first. Declining
        // (Accept, or an AI/no-Luck side auto-declining — see RunHumanTurn/RunAiTurn) hands the
        // turn to the OTHER side rather than ending the duel — that side still gets its own look
        // at the roll and a chance to spend, since the tokens it would be reacting to just changed.
        // Tracked per side (defenderDone/attackerDone) rather than a single "two declines in a
        // row" counter: a side is done the instant ITS OWN turn ends (RunHumanTurn/RunAiTurn
        // always end in a decline, whether chosen or forced by having nothing left to spend), and
        // is only reopened when the OTHER side's turn actually spent Luck — declining changes
        // nothing, so it must never reopen anyone. The duel ends once both sides are done. Per
        // the user's own report: with a plain "two declines in a row" counter, a defender with no
        // hero (permanently nothing to decide, e.g. an army without a hero) still counted as a
        // fresh decline every time it was asked, so its second forced auto-decline — after the
        // attacker had already spent, reconsidered, and explicitly declined — wrongly earned the
        // attacker one more redundant round against tokens that hadn't changed at all.
        private IEnumerator RunDuel()
        {
            if (_challengeSession == null || !_challengeSession.HasAnyDecision)
            {
                // Neither side has any Luck left to spend, so there's no Spend-or-Accept turn for
                // anyone to take — but resolving with zero pause right after the tokens land reads as
                // the roll being skipped entirely. Same beat as RunHumanTurn/RunAiTurn's own
                // auto-decline (aiAcceptDelay) so this case doesn't feel instant/broken — except
                // when nobody human is in this fight at all (2026-08-24), where instant IS the goal.
                if (!RunsAutomatically && aiAcceptDelay > 0f)
                    yield return new WaitForSeconds(aiAcceptDelay);
                yield break;
            }

            while (_challengeSession.Execute(new ChallengeInput(ChallengeInputKind.BeginDecisionTurn)) is var turn
                && turn.Accepted)
            {
                bool isDefenderTurn = turn.DefenderTurn;
                yield return RunTurn(isDefenderTurn);
                _challengeSession.Execute(new ChallengeInput(ChallengeInputKind.EndDecisionTurn, isDefenderTurn));
            }
        }

        // One side's whole decision window, which can include SEVERAL Spends before it concludes
        // (see the user's own example: defender Spend → Accept; attacker Spend, Spend-again,
        // *then* effectively done) — a single Spend does NOT hand the turn to the other side by
        // itself anymore; only Accept (human) or the AI running out of reasons to keep going does.
        // AI evaluates and acts on its own (see RunAiTurn); a human side with nothing to Spend on
        // auto-declines instead of forcing an empty click (see RunHumanTurn's own canSpend gate).
        private IEnumerator RunTurn(bool isDefenderTurn)
        {
            UnitData actingUnit = isDefenderTurn ? _defender : _attacker;
            if (_inputSource != null && _inputSource.Owns(isDefenderTurn))
            {
                yield return RunRemoteTurn(isDefenderTurn);
                yield break;
            }
            if (IsAiSide(actingUnit))
            {
                yield return RunAiTurn(isDefenderTurn);
                yield break;
            }
            yield return RunHumanTurn(isDefenderTurn);
        }

        // Loops Spend-or-Accept for as long as this side keeps spending — each successful Spend
        // re-offers the SAME choice (Spend again / Accept) rather than ending the turn, per the
        // user's own report: Accept used to silently mean "give up the whole challenge" the moment
        // ANY Spend had happened, when it should just mean "I'm done deciding for THIS turn."
        // Whether the turn changed the result is tracked by the session (EndDecisionTurn).
        private IEnumerator RunHumanTurn(bool isDefenderTurn)
        {
            while (true)
            {
                UnitData hero = isDefenderTurn ? _defenderHero : _attackerHero;
                bool[] ownTokens = isDefenderTurn ? _defenderTokens : _attackerTokens;
                int luckRemaining = isDefenderTurn ? _defenderLuckRemaining : _attackerLuckRemaining;
                bool canSpend = CanSpend(hero) && _challengeSession != null
                    && _challengeSession.CanSpend(isDefenderTurn);

                // Nothing this side could possibly do this turn (no hero, no Luck, or no miss
                // left to reroll) — auto-decline after a short beat instead of forcing a click on
                // a decision that isn't actually one (mirrors RunAiTurn's own aiAcceptDelay pause).
                if (!canSpend && !(_challengeSession?.HasTactic(isDefenderTurn) == true) && _pendingTactic == null)
                {
                    if (aiAcceptDelay > 0f)
                        yield return new WaitForSeconds(aiAcceptDelay);
                    break;
                }

                OpenHumanDecision(isDefenderTurn, canSpend);

                // Diagnostics for the project owner's own report (Ground Combat, 2026-08-26):
                // the duel sometimes ends before the defender gets to react to/make a reroll.
                // Nothing in RunDuel/RunHumanTurn's own structure looked wrong on inspection —
                // this side always opens Spend/Accept first per Defender's Prerogative — so this
                // logs the exact moment the window opens (and OnAcceptClicked logs the moment it
                // closes) rather than guessing at a fix blind; compare timestamps/sequence next
                // time this reproduces.
                BattleDebugLog.Write($"[LuckDuelDiag] Spend/Accept OPEN for {(isDefenderTurn ? "defender" : "attacker")} " +
                    $"{hero?.Name} (luck={luckRemaining}, tokens={BattleDebugLog.TokenString(ownTokens)})");

                yield return new WaitUntil(() => _humanSpent || _humanDeclined);

                CloseHumanDecision();

                if (_humanDeclined)
                    break;

                // Wait for the reroll's own flip animation to land before offering Spend-or-
                // Accept again — otherwise the next Spend became available while the die just
                // spent on was still visibly mid-flip (see _rerollAnimDone's own comment).
                yield return new WaitUntil(() => _rerollAnimDone);
                RefreshTacticTotals();

                // A human may keep spending (even all their Luck in one turn) after any reroll,
                // hit or miss; the turn passes to the other side only on Accept, or automatically
                // once nothing is left to spend (no Luck or no missed die — the canSpend gate above).
            }
        }

        // A person's decision window at this screen: Spend (when there is something to reroll), the tactic hand, Accept.
        private void OpenHumanDecision(bool isDefenderTurn, bool canSpend)
        {
            _defenderTurnActive = isDefenderTurn;
            _humanSpent = false;
            _humanDeclined = false;
            _awaitingHumanDecision = true;
            if (isDefenderTurn)
                defenderRow?.SetSpendInteractable(canSpend);
            else
                attackerRow?.SetSpendInteractable(canSpend);
            if (acceptButton != null)
                acceptButton.interactable = true;

            OpenTacticDecision(isDefenderTurn);

            OfferLuckTutorial(isDefenderTurn ? defenderRow : attackerRow, isDefenderTurn, canSpend);
        }

        private void CloseHumanDecision()
        {
            _awaitingHumanDecision = false;
            CloseTacticDecision();
            defenderRow?.SetSpendInteractable(false);
            attackerRow?.SetSpendInteractable(false);
            if (acceptButton != null)
                acceptButton.interactable = false;
        }

        // AI path for a whole decision turn — mirrors the human Spend/Accept loop exactly (may spend
        // more than once), just decided via BattleChallengeSession.ShouldAiSpend instead of a click. Per the
        // user's own correction: the AI isn't "obligated" to keep rerolling — it evaluates the
        // CURRENT tokens fresh before EVERY reroll (same as a human deciding again after each one).
        // A defender keeps trying an unfavorable result even after a failed reroll; an attacker
        // retains its stop-on-failed-reroll policy.
        // spentThisTurn is kept here only for the AI's spoken reactions (LuckSpendWorthIt/Skip).
        private IEnumerator RunAiTurn(bool isDefenderTurn)
        {
            UnitData hero = isDefenderTurn ? _defenderHero : _attackerHero;
            bool couldSpend = hero != null && _challengeSession != null
                && _challengeSession.CanSpend(isDefenderTurn);
            bool spentThisTurn = false;
            UnitData acting = isDefenderTurn ? _defender : _attacker;
            UnitData opposing = isDefenderTurn ? _attacker : _defender;

            while (true)
            {
                int luckRemaining = isDefenderTurn ? _defenderLuckRemaining : _attackerLuckRemaining;
                bool shouldSpend = hero != null && _challengeSession != null
                    && _challengeSession.ShouldAiSpend(isDefenderTurn);
                BattleDebugLog.Write($"[LuckDuelDiag] {(isDefenderTurn ? "defender" : "attacker")} " +
                    $"{(isDefenderTurn ? _defender?.Name : _attacker?.Name)} (hero {hero?.Name}, luck={luckRemaining}): " +
                    $"attacker={BattleDebugLog.TokenString(_attackerTokens)} defender={BattleDebugLog.TokenString(_defenderTokens)} " +
                    $"-> shouldSpend={shouldSpend}");
                if (!shouldSpend)
                {
                    // Skipped entirely for a battle with no human in it at all (2026-08-24) — same
                    // RunsAutomatically carve-out as RunDuel's own no-Luck-to-spend beat above.
                    if (!RunsAutomatically && aiAcceptDelay > 0f)
                        yield return new WaitForSeconds(aiAcceptDelay);
                    break;
                }

                if (_challengeSession == null)
                    break;
                var spend = _challengeSession.Execute(new ChallengeInput(ChallengeInputKind.SpendLuck, isDefenderTurn));
                if (!spend.Accepted)
                    break;
                int rerolledIndex = spend.RerolledIndex;
                bool rerolledHit = spend.RerolledHit;
                SyncChallengePresentationState();
                int remainingAfterSpend = isDefenderTurn ? _defenderLuckRemaining : _attackerLuckRemaining;
                // Announce spending when it actually happens, once per turn, before its animation.
                if (!spentThisTurn)
                    _onAiThought?.Invoke(acting, AiThoughtCategory.LuckSpendWorthIt, opposing?.Name);
                spentThisTurn = true;
                BattleDebugLog.Write($"[LuckDuelDiag] {(isDefenderTurn ? "defender" : "attacker")} {hero.Name} spent Luck " +
                    $"(remaining={remainingAfterSpend}), rerolled slot {rerolledIndex} -> " +
                    $"{(isDefenderTurn ? _defenderTokens : _attackerTokens)[rerolledIndex]}");

                PlayRerollAnimation(isDefenderTurn, rerolledIndex);
                // Wait for this reroll's own flip animation to land before deciding whether to
                // keep going — matches RunHumanTurn's own reroll gate (see _rerollAnimDone's own
                // comment): the AI shouldn't react to a die that isn't visibly done spinning yet.
                // Skipped when nobody human is in this fight (2026-08-24) — same reasoning as
                // RunRollAndDuel's own initial-roll anim gate.
                if (!RunsAutomatically)
                    yield return new WaitUntil(() => _rerollAnimDone);

                RefreshTacticTotals();

                if (!AiLuckSpendPolicy.ContinuesAfterReroll(isDefenderTurn, rerolledHit))
                    break;
                // Loop back — re-evaluate from scratch against the now-updated tokens before
                // deciding whether another reroll is still worth it.
            }

            var tactic = _challengeSession?.ChooseAiTactic(isDefenderTurn, _interceptor);
            if (tactic != null && _challengeSession.Execute(
                    new ChallengeInput(ChallengeInputKind.PlayTactic, isDefenderTurn, tactic.RuntimeId)).Accepted)
            {
                spentThisTurn = true;
                ShowTacticResult(tactic);
            }

            if (couldSpend && !spentThisTurn)
                _onAiThought?.Invoke(acting, AiThoughtCategory.LuckSpendSkip, opposing?.Name);
        }

        private void OfferLuckTutorial(BattleCombatantRowUI row, bool defender, bool canSpend)
        {
            if (!canSpend || row?.TutorialSpendButton == null) return;
            TutorialHintController.Offer(TutorialHintId.Luck, row.TutorialSpendButton.transform as RectTransform,
                () => this != null && IsShowing && _awaitingHumanDecision && !_humanSpent && !_humanDeclined
                    && _defenderTurnActive == defender && !TacticInputBlocked && !RunsAutomatically && !TacticDragInProgress
                    && (_kind == ChallengeKind.ResearchProduction
                        ? Game.Players.PlayerControlRules.IsDecidedHere(_rpHero?.Owner) && CanSpendResearchProductionLuck()
                        : Game.Players.PlayerControlRules.IsDecidedHere((defender ? _defender : _attacker)?.Owner)
                            && _challengeSession?.CanSpend(defender) == true)
                    && row != null && row.TutorialSpendButton != null && row.TutorialSpendButton.IsInteractable());
        }

        private void OnAcceptClicked()
        {
            if (!_awaitingHumanDecision || _humanSpent || _humanDeclined || TacticInputBlocked)
                return;
            if (_kind == ChallengeKind.ResearchProduction)
            {
                OnResearchProductionAccept();
                return;
            }
            if (!CommitPendingTactic()) return;
            // See RunHumanTurn's own OPEN log — the matching close, for the same diagnostics.
            BattleDebugLog.Write($"[LuckDuelDiag] Accept clicked for {(_defenderTurnActive ? "defender" : "attacker")} " +
                $"{(_defenderTurnActive ? _defenderHero?.Name : _attackerHero?.Name)}");
            if (_mirror != null)
            {
                SubmitToAuthority(new ChallengeInput(ChallengeInputKind.EndDecisionTurn, _defenderTurnActive));
                _humanDeclined = true;
                return;
            }
            _humanDeclined = true;
            defenderRow?.SetSpendInteractable(false);
            attackerRow?.SetSpendInteractable(false);
            if (acceptButton != null)
                acceptButton.interactable = false;
        }

        private void Resolve()
        {
            if (_challengeSession != null && !_challengeSession.IsAccepted
                && !_challengeSession.Execute(new ChallengeInput(ChallengeInputKind.Accept)).Accepted) return;
            _phase = Phase.Resolved;
            CloseTacticDecision();
            if (_kind == ChallengeKind.CaptureKill)
                ResolveCaptureKill();
            else
                ResolveDamage();
        }

        // Both rows' Spend buttons. Research/Production has its own transition (attacker row only,
        // including its cancel-on-failure handling); the battle challenge spends through the session.
        private void OnSpendClicked(bool defenderSide)
        {
            if (!_awaitingHumanDecision || _humanSpent || _humanDeclined || TacticInputBlocked) return;
            if (_kind == ChallengeKind.ResearchProduction)
            {
                if (!defenderSide) OnResearchProductionSpend();
                return;
            }
            UnitData hero = defenderSide ? _defenderHero : _attackerHero;
            if (_defenderTurnActive != defenderSide || hero == null || _challengeSession == null)
                return;
            if (_mirror != null)
            {
                if (!_challengeSession.CanSpend(defenderSide)) return;
                TutorialHintController.Complete(TutorialHintId.Luck);
                SubmitToAuthority(new ChallengeInput(ChallengeInputKind.SpendLuck, defenderSide));
                _humanSpent = true;
                return;
            }
            var spend = _challengeSession.Execute(new ChallengeInput(ChallengeInputKind.SpendLuck, defenderSide));
            if (!spend.Accepted)
                return;
            int rerolledIndex = spend.RerolledIndex;
            TutorialHintController.Complete(TutorialHintId.Luck);
            SyncChallengePresentationState();
            (defenderSide ? defenderRow : attackerRow)?.SetSpendInteractable(false);
            if (acceptButton != null)
                acceptButton.interactable = false;
            PlayRerollAnimation(defenderSide, rerolledIndex);
            _humanSpent = true;
            BattleDebugLog.Write($"[LuckDuelDiag] {(defenderSide ? "defender" : "attacker")} {hero.Name} (human) spent Luck " +
                $"(remaining={(defenderSide ? _defenderLuckRemaining : _attackerLuckRemaining)}), rerolled slot {rerolledIndex} -> " +
                $"{(defenderSide ? _defenderTokens : _attackerTokens)[rerolledIndex]}");
        }

        // Flips only the rerolled token (a plain before/after diff cannot tell "rerolled to the
        // same value" from "unchanged") and shows the remaining Luck; _rerollAnimDone turns true
        // when the flip lands, or at once without a row.
        private void PlayRerollAnimation(bool defenderSide, int rerolledIndex)
        {
            var row = defenderSide ? defenderRow : attackerRow;
            _rerollAnimDone = row == null;
            row?.SetTokens(defenderSide ? _defenderTokens : _attackerTokens, rerolledIndex, () => _rerollAnimDone = true);
            row?.SetLuckDisplay(defenderSide ? _defenderLuckRemaining : _attackerLuckRemaining);
        }

        private void SyncChallengePresentationState()
        {
            if (_challengeSession == null)
                return;
            _attackerTokens = _challengeSession.AttackerTokens;
            _defenderTokens = _challengeSession.DefenderTokens;
            _attackerLuckRemaining = _challengeSession.AttackerLuckRemaining;
            _defenderLuckRemaining = _challengeSession.DefenderLuckRemaining;
        }
    }
}
