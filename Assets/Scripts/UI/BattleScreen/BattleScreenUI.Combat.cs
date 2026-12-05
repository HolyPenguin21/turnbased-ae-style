using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Game.Ai;
using Game.Aviation;
using Game.Cameras;
using Game.Cards;
using Game.Combat;
using Game.Core;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Styles;
using Game.Terrain;
using Game.Units;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // Attack resolution and battle-end handling half of BattleScreenUI — split out purely for
    // file size, same reasoning as HexSelectionController's own multi-file split. Shares this
    // class's fields (_grid/_attacker/_defender/etc.) and the methods in the main file
    // (Show/Hide, ShowAiThought) automatically via `partial`. The attacks themselves run through
    // BattleFlowDriver (BattleScreenUI.Flow.cs presents them).
    public partial class BattleScreenUI
    {
        // Same terrain + Base-building defense bonus an attack folds into the real tokens roll
        // (BattleEngine.Execute(Attack)), exposed for card/detail display so a unit's shown Defense
        // always matches what it would actually roll with right now. Only ever the original battle
        // _defender's own hex — the attacker (or a mid-exchange role reversal) never gets this.
        public int GetDisplayedDefenseBonus(UnitData unit)
        {
            return _battleEngine != null
                ? _battleEngine.GetDefenseBreakdown(unit, map).TotalBonus
                : 0;
        }

        // The range this unit attacks with in this battle (BattleGrid.AttackRange: the battle's
        // weather applied to its current Range) - the same number target legality uses.
        public int GetDisplayedAttackRange(UnitData unit)
        {
            BattleGrid grid = _battleEngine?.State?.Grid;
            return grid != null ? grid.AttackRange(unit) : unit?.Range ?? 0;
        }

        private void ShowUnitRemovalThought(BattleUnitRemoval removal)
        {
            ShowArmyThought(removal.DeadSide, AiThoughtCategory.UnitDied, removal.Unit?.Name);
            if (removal.AnnounceKiller)
                ShowArmyThought(removal.KillerSide, AiThoughtCategory.EnemyKilled, removal.Unit?.Name);
        }

        // Re-opens the attack popup's full Result screen once per Splash/Scorcher side-hit, in
        // order, each advancing to the next on Ok (or auto-closing in an all-AI fight — see
        // BattleAttackPopupUI.ShowSecondaryAttackResult). onDone runs after the last one.
        private void ShowSecondaryResultsThen(UnitData attacker, IReadOnlyList<BattleSecondaryHit> hits, Action onDone)
        {
            int index = 0;
            int generation = _attackPresentationGeneration;
            void ShowNext()
            {
                if (generation != _attackPresentationGeneration) return;
                if (attackPopup == null || _presentationSuppressed || index >= hits.Count)
                {
                    onDone();
                    return;
                }
                BattleSecondaryHit hit = hits[index++];
                string hitLine = hit.Damage > 0 ? "Hit!" : "Absorbed";
                string outcomeLine = hit.Died ? "\nThe target was destroyed." : string.Empty;
                string summary = $"Attacker ID: {attacker?.Name}\nTarget ID: {hit.Victim.Name}\n" +
                    $"Skill: {hit.Skill}\nHit Assessment: {hitLine}\nDamage Assessment: {hit.Damage} Damage{outcomeLine}";
                attackPopup.ShowSecondaryAttackResult(attacker, hit.Victim, summary, hit.Died, ShowNext,
                    automateHumanSides: _fastResolve);
            }
            ShowNext();
        }

        // ---- UnitAbilities.RaiseTheRots — battle-only summoned units ----

        // Configured from BattleScreenUI.Show; the driver's SpawnSummons inputs run it for each side
        // before arrangement. Every non-summoned member carrying UnitAbilities.RaiseTheRots conjures
        // UnitAbilityCatalog.raiseTheRotsUnitsPerSummoner copies of the configured card into that
        // side's own free grid cells; it simply stops early once the side of the grid is full ("если
        // на поле есть место"). The units are added to the real ArmyData for the battle and flagged
        // UnitData.IsSummoned so StripSummonedUnits can pull them back out afterward.
        private void ConfigureRaiseTheRots()
        {
            if (_battleEngine == null || hexSelectionController == null || attackPopup == null)
                return;

            CardDefinition template = attackPopup.RaiseTheRotsCard;
            if (template == null)
            {
                foreach (ArmyData army in new[] { _attacker, _defender })
                    if (army?.Owner != null && army.Members.Exists(m => !m.IsSummoned && m.HasAbility(UnitAbilities.RaiseTheRots)))
                        BattleDebugLog.Write("[RaiseTheRots] a carrier is present but UnitAbilityCatalog resolved no summon card - skipped");
                return;
            }

            _battleEngine.ConfigureSummons(template, Mathf.Max(0, attackPopup.RaiseTheRotsUnitsPerSummoner),
                (card, owner) => hexSelectionController.SpawnUnit(
                    card.displayName, owner, card.moveMax, card.activationApCost, false,
                    card.commandRating, card.art, card.grantedAbilities, card.attack, card.range,
                    card.hitPoints, card.initiative, card.luck, card.defenseRating,
                    card.unitTypeTags, card.detailArt,
                    card.apCost, card.resourceCost, catalogDefinition: card));
        }

        // A hero-only army (see BattleInitiator.IsEngageable vs IsCombatCapable) is a poor fit
        // for the full Tactical Battle Module — heroes never act in a Ground Combat round (see
        // BattleTurnOrder's own "heroes never act" rule) and can't be attacked as a regular grid
        // target either, so there's nothing for a normal battle to actually DO against one.
        // Contact with one (see HexSelectionController.Movement.cs / GameTurnController's own
        // delayed-battle branch) comes straight here instead — no grid, no Arrangement/Round-
        // start, this popup (attackPopup) IS the entire encounter. `hunterArmy` needing its own
        // non-hero units is the caller's responsibility to have already checked (same rule
        // the battle end's own trigger enforces) — this doesn't re-check it.
        // No Fast Resolve here (BattleContactPopupUI hides it for a hero-only target): its result
        // popup lives under panelRoot, which this encounter never activates, so a human hunter
        // waited forever on an invisible "Capture/Kill resolved." popup (playtest 2026-10-15).
        public void BeginCaptureKillEncounter(ArmyData hunterArmy, ArmyData targetArmy, Action onClosed)
        {
            CancelFlow();
            CancelAttackPresentation();
            if (attackPopup == null || hunterArmy == null || targetArmy == null)
            {
                onClosed?.Invoke();
                return;
            }

            ArmyDestructionEffect.Appearance hunterMarkerAtStart =
                ArmyDestructionEffect.Capture(hunterArmy.Controller?.Visual);
            ArmyDestructionEffect.Appearance targetMarkerAtStart =
                ArmyDestructionEffect.Capture(targetArmy.Controller?.Visual);

            // Deliberately does NOT activate panelRoot — no grid/Arrangement/turn-order chrome
            // makes sense for a hero-only encounter, and per the user's own spec this needs to
            // stay a light popup-only interaction, reusable for every future Challenge type
            // (Retreat/Assassination/Sabotage/Sniper/...), not each one opening the whole battle
            // screen. attackPopup itself is the only UI this ever shows. IsShowing already covers
            // attackPopup on its own (see its own comment) so GameTurnController.InputBlocked
            // still works without panelRoot's involvement — just needs telling that it changed.
            //
            // cardHand deliberately stays VISIBLE (unlike Show's own cardHand?.Hide() — the map
            // isn't covered by a full battle screen here, just this one popup), per the user's
            // own report — only dragging needs to be blocked, and CardDraggingBlocked already
            // does that on its own once VisibilityChanged fires below (see GameTurnController.
            // RecomputeBlockedState's own battleScreen.IsShowing term).
            _onClosed = onClosed;
            _fastResolve = false;
            _presentationSuppressed = ShouldSuppressPresentation(hunterArmy, targetArmy);
            SelectRoutineHost();
            if (_presentationSuppressed)
                AiActivityFeed.Report(AiActivity.HuntingHero);
            _tacticsCritical = TacticBattleContext.IsCritical(hunterArmy.Hex, hunterArmy, targetArmy);
            hexSelectionController?.Deselect();
            if (!_presentationSuppressed)
                TakeMapChrome(hideCardHand: false);

            _localArmy = null;
            if (PlayerControlRules.IsDecidedHere(hunterArmy.Owner))
                _localArmy = hunterArmy;
            else if (PlayerControlRules.IsDecidedHere(targetArmy.Owner))
                _localArmy = targetArmy;

            // STEALTH-COMBAT-01: reveal is now the committed-encounter coordinator's job, run by
            // every caller (TryBeginBattleAt, ResolveHexAfterVictory, TryChainPendingRetreatContact,
            // ResolveDelayedBattlesThen) before it ever routes into this method — kept here only
            // as an idempotent safety net (a fully-hidden target never reaches here anyway, see
            // BattleInitiator.FindEnemyAt), same as BattleScreenUI.Show's own safety-net copy.
            bool hunterHadHidden = hunterArmy.Members.Exists(m => m.IsHidden);
            bool targetHadHidden = targetArmy.Members.Exists(m => m.IsHidden);
            if (hunterHadHidden || targetHadHidden)
                BattleDebugLog.Write("[STEALTH-COMBAT] BeginCaptureKillEncounter received hidden participant after committed encounter preparation");
            Game.Map.StealthSystem.RevealArmy(targetArmy);
            Game.Map.StealthSystem.RevealArmy(hunterArmy);

            unchecked
            {
                int seed = 17;
                seed = seed * 31 + hunterArmy.Hex.Q;
                seed = seed * 31 + hunterArmy.Hex.R;
                seed = seed * 31 + hunterArmy.Id;
                seed = seed * 31 + targetArmy.Id;
                _battleState = new BattleState(hunterArmy.Hex, hunterArmy, targetArmy,
                    new BattleGrid(), seed, _tacticsCritical);
            }
            _battleEngine = new BattleEngine(_battleState,
                attackPopup != null ? attackPopup.Magnitudes : AbilityMagnitudes.Default,
                new System.Random(_battleState.BattleSeed), map) { Selection = hexSelectionController };
            BattleEngine.CreateTargetOnlyCaptureKillSequence(_battleState, hunterArmy, targetArmy);
            _huntEncounter = true;

            // Reuses this exact same class's own Hide() for cleanup (restores cardHand/camera
            // panning, resets _localArmy, invokes _onClosed, and fires VisibilityChanged itself
            // unconditionally — covering the closing edge) — nothing else here needs a bespoke
            // teardown since _grid/_attacker/_defender were never touched in the first place.
            // targetArmy itself might, though: if every hero in it just got Killed/Captured, it's
            // now empty and — unlike a normal battle's _attacker/_defender (torn down by
            // OnBattleOutcomeAcknowledged) — nothing else would ever clean it up, since this
            // encounter never goes through that method at all.
            //
            // suppressAiThoughts: true — aiThoughts lives under panelRoot, which this encounter
            // deliberately never activates (see this method's own comment above), so its
            // AiЕhoughts_Text is still inactive here; routing a thought through it threw
            // "Coroutine couldn't be started because the game object ... is inactive" (see the
            // user's own report). A real battle's capture/kill steps run while its panelRoot IS
            // already showing, so those still narrate.
            BattleState targetOnlyState = _battleState;
            Action finishEncounter = () =>
            {
                if (_battleState != targetOnlyState || !BattleEncounterCoordinator.TryAcknowledge(targetOnlyState, out var finalization, hexSelectionController)) return;
                // This hero-only encounter never goes through OnBattleOutcomeAcknowledged (see
                // this method's own comment — attackPopup IS the entire encounter), so unlike a
                // normal battle it never got that method's own Luck replenish either. Without
                // this, a hero who spent Luck defending here (e.g. an Escaped outcome) stayed
                // permanently short on a LATER Capture Kill attempt against the same hero —
                // LuckMax stayed correct as the roll's own pool size (see BeginCaptureKill), but
                // the actual current Luck available to spend during the duel never recovered
                // (see the project owner's own report: the defending side's Luck wasn't full on
                // a second capture attempt). Both sides, same as OnBattleOutcomeAcknowledged.
                HexCoord hunterHex = hunterArmy.Hex;


                EncounterResolved?.Invoke(hunterArmy, targetArmy);
                // The last Challenge just closed. The engine has already removed any wiped
                // army; show its original marker as a detached two-second map effect.
                PlayDefeatedArmyMarker(hunterArmy, hunterMarkerAtStart);
                PlayDefeatedArmyMarker(targetArmy, targetMarkerAtStart);

                // Same "what's left on this hex" resolution as a normal battle, but the engine
                // has already handled Luck, roster cleanup, building transfer, vision and restack.
                ResolveHexAfterVictory(hunterHex, finalization.Survivor);
            };
            var driver = new BattleFlowDriver(_battleEngine, null) { Presenter = this };
            _flow = driver;
            // The first step runs here, so its popup opens before this method's caller gets control
            // back (as before the driver). A shown hunt goes on from the popup's result (PumpHunt; the
            // battle screen's object may be inactive here); an off-screen one on the routine host.
            _hunt = RunHunt(driver, finishEncounter);
            PumpHunt();
            VisibilityChanged?.Invoke(); // opening edge — attackPopup is showing as of this call
        }

        private IEnumerator _hunt;

        // Runs the hunt to its next wait: a shown capture popup waits for its result (which pumps
        // again), an off-screen step waits a frame on the routine host.
        private void PumpHunt()
        {
            IEnumerator hunt = _hunt;
            if (hunt == null || !hunt.MoveNext()) return;
            if (_presentationSuppressed) _flowRoutine = StartBattleRoutine(ResumeFromWait(hunt));
        }

        private static IEnumerator ResumeFromWait(IEnumerator started)
        {
            do yield return started.Current;
            while (started.MoveNext());
        }

        // The hunt's capture/kill steps (BattleFlowDriver), then its end.
        private IEnumerator RunHunt(BattleFlowDriver driver, Action finishEncounter)
        {
            BattleEngine engine = _battleEngine;
            IEnumerator steps = driver.RunCaptureKills(() => _battleEngine != engine);
            while (steps.MoveNext()) yield return steps.Current;
            if (_battleEngine != engine) yield break;
            _flowRoutine = null;
            _hunt = null;
            finishEncounter();
        }

        // The battle was completed by the driver's CompleteBattle input; this shows its outcome.
        private void FinishBattleEnd(bool attackerAlive, bool defenderAlive)
        {
            FireBattleEndThought(_attacker, attackerAlive);
            FireBattleEndThought(_defender, defenderAlive);

            string title;
            if (_localArmy == null)
                title = attackerAlive ? "Attacker wins." : defenderAlive ? "Defender wins." : "Draw.";
            else
            {
                bool localWon = _localArmy == _attacker ? attackerAlive : defenderAlive;
                title = localWon ? "Victory!" : "Defeat!";
            }

            // Which army actually beat which, plus (on its own line) what happens once this
            // popup closes — per the user's own request for the newly added Message field.
            // `survivor` here mirrors OnBattleOutcomeAcknowledged's own attackerHere/defenderHere
            // check below: at THIS point (no retreat involved, straight combat resolution to a
            // wipeout) attacker/defender are still exactly where they started, so attackerAlive/
            // defenderAlive already answers the same question that check re-derives from Hex.
            string detail = attackerAlive != defenderAlive
                ? $"{(attackerAlive ? _attacker : _defender)?.Name} defeated {(attackerAlive ? _defender : _attacker)?.Name}."
                : $"{_attacker?.Name} and {_defender?.Name} destroy each other.";
            ArmyData survivor = attackerAlive != defenderAlive ? (attackerAlive ? _attacker : _defender) : null;
            string message = $"{detail}\n{DescribeNextAction(survivor)}";

            // No human involved in this fight (AI vs. neutrals/event guards/another AI) — nobody's
            // there to click Ok, so the popup closes itself after a beat instead of stalling the
            // AI's turn (see BattleOutcomePopupUI.Show's own comment).
            if (outcomePopup != null && !_presentationSuppressed)
                outcomePopup.Show(title, message, OutcomeAcknowledgment(), autoCloseNoHuman: _localArmy == null);
            else
                OnBattleOutcomeAcknowledged();
        }

        // Whether the battle screen is about to chain straight into another fight on this same
        // hex, or return to the map — same question OnBattleOutcomeAcknowledged (below) answers
        // for real right after this popup closes, computed early here just to describe it in the
        // BattleOutcome popup's own Message field (see FinishBattleEnd/ResolveRetreat, its only
        // two callers). `survivor` is null for a mutual wipeout — nothing to chain into either way.
        private string DescribeNextAction(ArmyData survivor)
        {
            bool hasNext = BattleEncounterCoordinator.HasContinuation(_battleHex, survivor);
            return hasNext ? "Proceeding to the next battle." : "Returning to the map.";
        }

        private void FireBattleEndThought(ArmyData army, bool survived)
        {
            ShowArmyThought(army, survived ? AiThoughtCategory.BattleWon : AiThoughtCategory.BattleLost);
        }

        private static void PlayDefeatedArmyMarker(ArmyData army, ArmyDestructionEffect.Appearance appearance)
        {
            // Avoid effects for ordinary transfers, surviving/retreated forces or an empty
            // garrison that the game rules intentionally preserve in the army registry.
            if (army != null && army.Members.Count == 0 && !ArmyRegistry.IsRegistered(army))
                ArmyDestructionEffect.Play(appearance);
        }

        private Action OutcomeAcknowledgment()
        {
            BattleState expected = _battleState;
            return () => { if (_battleState == expected) OnBattleOutcomeAcknowledged(); };
        }

        private void OnBattleOutcomeAcknowledged()
        {
            if (!BattleEncounterCoordinator.TryAcknowledge(_battleState, out var finalization, hexSelectionController)) return;
            ArmyData resolvedAttacker = _attacker;
            ArmyData resolvedDefender = _defender;
            HexCoord hex = _battleHex;


            EncounterResolved?.Invoke(resolvedAttacker, resolvedDefender);
            ArmyDestructionEffect.Appearance attackerMarker = _attackerMarkerAtStart;
            ArmyDestructionEffect.Appearance defenderMarker = _defenderMarkerAtStart;
            ResetBattlePanel();
            // CompleteBattle deleted the defeated marker BEFORE showing results. Restore
            // its appearance on the map now, on the frame the outcome popup disappears.
            PlayDefeatedArmyMarker(resolvedAttacker, attackerMarker);
            PlayDefeatedArmyMarker(resolvedDefender, defenderMarker);

            ResolveHexAfterVictory(hex, finalization.Survivor);
        }

        // Shared by OnBattleOutcomeAcknowledged and BeginCaptureKillEncounter's own ending
        // callback (see its own comment on why it needs this too) — once `survivor` is the only
        // side left standing on `hex`, decides what happens next.
        //
        // hexPending (DelayedBattleRegistry.IsHexPending) covers two distinct things at once, on
        // purpose: it guards against re-offering a Fight/Delay choice for an army that's already
        // reserved for a different pending battle at this same hex (e.g. queued earlier this turn
        // by a different attacker's own Delay choice — per the user's own call, a reserved army
        // can't be signed up for a second one), AND it holds the event trigger back too — per the
        // user's own call, a hex with a still-undelivered Delay isn't actually "clear" yet, even
        // though FindEnemyAt has nothing left to report right this moment. Both are left
        // unresolved here on purpose; GameTurnController's own end-of-turn sweep is what
        // eventually forces the delayed pairing, and once THAT battle also ends, this same method
        // runs again and finds the hex genuinely clear.
        //
        // Hex Events, "collision hex" case: an unrelated pre-existing neutral army (or, same code
        // path since this method is shared, an event's own guard, spawned only once Explore was
        // actually chosen — see HexEventRegistry.Entry.ResolvedGuardMembers) shared this event's
        // hex (see CitadelSetupController.MapContent.GenerateRandomEvents), so the ordinary
        // contact flow forced combat here before the event's own choice popup ever got a chance
        // to show (see HexSelectionController.Movement.cs's own HasUnclaimedCleanEventHex, which
        // deliberately never claims a hex like this). Only reached once nextEnemy == null and
        // nothing is still pending — nothing hostile left standing here at all, regardless of
        // whether that took one fight or a whole chain of them — matching the user's own
        // "triggers only after full battle resolution" rule. survivor.Owner.IsNeutral is excluded
        // so a neutral-vs-neutral mutual fight (if that's ever reachable) never triggers anything.
        // TriggerHexEventIfClear (HexSelectionController.Events.cs) is what actually tells "hex
        // just went clear of an unrelated army" apart from "the event's own guard just lost" —
        // see its own comment.
        private void ResolveHexAfterVictory(HexCoord hex, ArmyData survivor)
        {
            BattleEncounterContinuation continuation =
                BattleEncounterCoordinator.ResolveContinuation(hex, survivor);
            BattleEncounterContext encounter = continuation.NextEncounter;

            if (encounter != null)
            {
                ArmyData nextEnemy = encounter.Target;
                BattleDebugLog.Write($"[HeroChallengeDiag] ResolveHexAfterVictory at ({hex.Q},{hex.R}): survivor={survivor?.Name} " +
                    $"({survivor?.Owner?.Nickname}) -> nextEnemy={nextEnemy?.Name} ({nextEnemy?.Owner?.Nickname}, " +
                    $"members={nextEnemy?.Members.Count ?? 0}, heroes={nextEnemy?.Members.Count(m => m.IsHero) ?? 0}, " +
                    $"IsCombatCapable={BattleInitiator.IsCombatCapable(nextEnemy)})");

                var participants = encounter.Participants.ToList();
                if (survivor.Owner != null && survivor.Owner.IsHuman && battleContactPopup != null)
                {
                    battleContactPopup.Show(hex, participants, encounter.PresentationObserver,
                        onFight: fastResolve => ShowEncounter(encounter, _onClosed, fastResolve),
                        onDelay: () =>
                        {
                            DelayedBattleRegistry.Add(new PendingBattle { Hex = hex, Participants = participants });
                            if (!TryChainPendingRetreatContact())
                                Hide();
                        });
                }
                else
                {
                    ShowEncounter(encounter, _onClosed);
                }
                return;
            }

            bool eventOpenedBattle = false;
            if (continuation.CanTriggerEvent)
                eventOpenedBattle = hexSelectionController?.TriggerHexEventIfClear(hex, survivor) ?? false;

            if (eventOpenedBattle)
                return;

            if (!TryChainPendingRetreatContact())
                Hide();
        }
    }
}
