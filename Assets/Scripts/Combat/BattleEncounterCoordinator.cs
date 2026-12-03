using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Game.HexGrid;
using Game.Map;
using Game.Players;

namespace Game.Combat
{
    public readonly struct BattleEncounterContinuation
    {
        public readonly bool HexPending;
        public readonly BattleEncounterContext NextEncounter;
        public readonly bool CanTriggerEvent;

        public BattleEncounterContinuation(bool hexPending,
            BattleEncounterContext nextEncounter, bool canTriggerEvent)
        {
            HexPending = hexPending;
            NextEncounter = nextEncounter;
            CanTriggerEvent = canTriggerEvent;
        }
    }

    // STEALTH-COMBAT-01: the one authoritative lifecycle boundary between "contact just
    // happened" and "any battle/pre-battle UI is allowed to show". Every entry point that's
    // about to display a Fight/Delay popup, a delayed-battle "Continue" popup, a Tactical
    // Battle Module screen, or a Capture Kill Challenge — TryBeginBattleAt,
    // ResolveHexAfterVictory's chained-battle branch, TryChainPendingRetreatContact,
    // GameTurnController.ResolveDelayedBattlesThen — must call PrepareCommittedEncounter
    // FIRST, right before it shows anything, and use ITS OWN TargetHeroOnly rather than
    // re-deriving one before the reveal has run.
    //
    // Deliberately NOT a speculative query: this is only ever called once contact has actually
    // committed to becoming a real encounter (BattleInitiator already found a real opponent, or
    // a queued/delayed contact is finally being drained) — never from a hover preview, a
    // FindEnemyAt probe, or anything that might not actually turn into a fight.
    public static class BattleEncounterCoordinator
    {
        // Legacy finish signatures have no state argument. Bind them to the current encounter,
        // replacing the binding when a new BattleState is created for either participant.
        private static ConditionalWeakTable<ArmyData, BattleState> CurrentEncounters =
            new ConditionalWeakTable<ArmyData, BattleState>();
        internal static void ResetForMatch() => CurrentEncounters = new ConditionalWeakTable<ArmyData, BattleState>();
        internal static void RegisterEncounter(BattleState state)
        {
            foreach (var army in new[] { state.Attacker, state.Defender })
                if (army != null) { CurrentEncounters.Remove(army); CurrentEncounters.Add(army, state); }
        }
        internal static BattleState GetLegacyEncounter(ArmyData hunter, ArmyData target)
        {
            if (CurrentEncounters.TryGetValue(hunter, out var state))
            {
                bool samePair = (state.Attacker == hunter && state.Defender == target)
                    || (state.Defender == hunter && state.Attacker == target);
                bool sameContext = target == null || (CurrentEncounters.TryGetValue(target, out var other)
                    && ReferenceEquals(state, other));
                return samePair && sameContext ? state : null;
            }
            if (target != null && CurrentEncounters.TryGetValue(target, out _)) return null;
            return new BattleState(hunter.Hex, hunter, target, new BattleGrid(), 0);
        }

        public static BattleEncounterFinalization Apply(BattleState state, HexSelectionController selection = null)
        {
            if (state == null) return default;
            if (state.FinalizationApplied) return state.Finalization;
            if (state.Engine != null)
            {
                if (!state.Engine.CanFinalize) return default;
            }
            else
            {
                bool attackerAlive = state.Attacker != null && state.Attacker.Hex.Equals(state.BattleHex)
                    && BattleInitiator.IsCombatCapable(state.Attacker);
                bool defenderAlive = state.Defender != null && state.Defender.Hex.Equals(state.BattleHex)
                    && BattleInitiator.IsCombatCapable(state.Defender);
                if ((attackerAlive && defenderAlive) || BattleEngine.BuildCaptureKillQueue(
                    state.Attacker, state.Defender, attackerAlive, defenderAlive)
                    .Any(t => t.heroArmy.Hex.Equals(state.BattleHex))) return default;
            }
            using var mutation = VisionSystem.BeginMutation();
            state.FinalizationApplied = true;
            state.Finalization = BattleEngine.ApplyEncounterResult(state, selection);
            BattleEngine.PublishFinalization(state, state.Finalization);
            return state.Finalization;
        }

        public static bool TryAcknowledge(BattleState state, out BattleEncounterFinalization result,
            HexSelectionController selection = null)
        {
            result = Apply(state, selection);
            if (state == null || !state.FinalizationApplied || state.Acknowledged) return false;
            state.Acknowledged = true;
            return true;
        }

        public static void HandleRetreatFromHexEvent(HexCoord hex, PlayerSetupData retreater)
        {
            var entry = HexEventRegistry.FindAt(hex);
            if (entry == null || entry.Consumed || !entry.Triggered || retreater == null || retreater == entry.GuardOwner) return;
            using var mutation = VisionSystem.BeginMutation();
            if (!string.IsNullOrEmpty(entry.GuardArmyName))
                foreach (var resident in ArmyRegistry.AllAt(hex))
                    if (resident.Owner == entry.GuardOwner && resident.Name == entry.GuardArmyName)
                    { ArmyActions.ClearMembers(resident); ArmyRegistry.Unregister(resident); }
            entry.Triggered = false;
            HexEventRegistry.MarkSkipped(hex, retreater);
        }

        public static bool DismissLibraryGuardAfterFailedExplore(HexCoord hex, ArmyData survivor, ArmyData explorer)
        {
            var entry = HexEventRegistry.FindAt(hex);
            if (entry?.Definition?.grantsRandomCollectionCard != true || !entry.Triggered
                || entry.CollectionRewardPending || explorer?.Owner?.IsHuman != true
                || (explorer.Hex.Equals(hex) && explorer.Members.Count > 0)
                || !HexEventRegistry.IsEventGuardArmy(hex, survivor)) return false;
            HandleRetreatFromHexEvent(hex, explorer.Owner);
            return true;
        }

        // Reveals every hidden member of the REAL participants of this encounter (see
        // StealthSystem.RevealForBattle — one consolidated notification, not one ExitStealth
        // per unit), then builds the context. Never reveals anything else on the hex: other
        // armies of the same owner, neighboring hidden armies, anything FindEnemyAt merely
        // considered, or a future chained target — those are separate encounters and get their
        // own PrepareCommittedEncounter call when (if) they actually happen.
        public static BattleEncounterContext PrepareCommittedEncounter(HexCoord hex, List<ArmyData> participants,
            PlayerSetupData presentationObserver = null)
        {
            // Reveal FIRST, then resolve/classify — matching this file's own documented lifecycle
            // (committed encounter → reveal → classify → presentation) so TargetHeroOnly (and any
            // future classification added here) is always computed from the true, post-reveal
            // roster rather than "accidentally" being safe only because today's classification
            // happens not to depend on stealth.
            StealthSystem.RevealForBattle(participants, hex);

            ArmyData initiator = participants != null && participants.Count > 0 ? participants[0] : null;
            ArmyData target = participants != null && participants.Count > 1 ? participants[1] : null;
            // Strategic arrival and the hunter role are different for a hero-only mover.
            // Normalize once here so direct, delayed and chained encounters all reuse the
            // existing target-only Capture/Kill sequence with the ground army as hunter.
            if (IsHeroOnlyMover(initiator, target))
            {
                var ordered = new List<ArmyData>(participants);
                ordered[0] = target;
                ordered[1] = initiator;
                participants = ordered;
                ArmyData heroArmy = initiator;
                initiator = target;
                target = heroArmy;
            }
            bool targetHeroOnly = IsHeroOnlyTarget(target);

            return new BattleEncounterContext(hex, participants, initiator, target, targetHeroOnly, presentationObserver);
        }

        // The same TargetHeroOnly classification for a caller that only holds the participant
        // list (BattleContactPopupUI), in either order: a hero-only mover is the hunted side too.
        public static bool IsHeroOnlyEncounter(IReadOnlyList<ArmyData> participants)
        {
            ArmyData initiator = participants != null && participants.Count > 0 ? participants[0] : null;
            ArmyData target = participants != null && participants.Count > 1 ? participants[1] : null;
            if (IsHeroOnlyMover(initiator, target))
                target = initiator;
            return IsHeroOnlyTarget(target);
        }

        private static bool IsHeroOnlyTarget(ArmyData target) =>
            target != null && !BattleInitiator.IsCombatCapable(target);

        private static bool IsHeroOnlyMover(ArmyData initiator, ArmyData target) =>
            initiator != null && target != null && !BattleInitiator.IsCombatCapable(initiator)
            && BattleInitiator.IsCombatCapable(target);

        // Best-guess presentation observer for a call site that doesn't already know exactly
        // which human this encounter is about to be shown to — the first participant actually
        // owned by a human, in participant order, or null when no participant is human (nothing
        // for a human-only popup to present to; those callers already skip such UI in that
        // case). Exists mainly for the delayed/queued paths (a retreat-into-contact drained
        // later, a delayed battle drained at the turn boundary) where naively reading
        // participants[0].Owner can silently hand back an AI as "the observer" in a hot-seat
        // game — see BattleContactPopupUI's own side-list filter, which needs the real human.
        public static PlayerSetupData ResolveHumanObserver(List<ArmyData> participants)
        {
            if (participants == null)
                return null;
            // Hotseat: the human holding the screen when they take part (a human-vs-human
            // encounter is presented to that seat), otherwise the first human participant.
            foreach (ArmyData army in participants)
                if (army?.Owner != null && army.Owner.IsHuman && Game.Players.LocalSeat.Is(army.Owner))
                    return army.Owner;
            foreach (ArmyData army in participants)
                if (PlayerControlRules.IsDecidedHere(army?.Owner))
                    return army.Owner;
            return null;
        }

        public static bool HasContinuation(HexCoord hex, ArmyData survivor)
        {
            if (survivor?.Owner == null || DelayedBattleRegistry.IsHexPending(hex))
                return false;
            return BattleInitiator.FindDefenderOnArrival(hex, survivor) != null;
        }

        // Domain continuation after one encounter has fully finalized. Finds and commits the next
        // hostile pairing, if any; UI only decides how to present this already-resolved context.
        public static BattleEncounterContinuation ResolveContinuation(HexCoord hex, ArmyData survivor)
        {
            bool hexPending = DelayedBattleRegistry.IsHexPending(hex);
            if (survivor?.Owner == null)
                return new BattleEncounterContinuation(hexPending, null, false);

            ArmyData nextEnemy = !hexPending
                ? BattleInitiator.FindDefenderOnArrival(hex, survivor)
                : null;
            if (nextEnemy != null)
            {
                var participants = new List<ArmyData> { survivor, nextEnemy };
                BattleEncounterContext context = PrepareCommittedEncounter(
                    hex, participants, survivor.Owner);
                return new BattleEncounterContinuation(hexPending, context, false);
            }

            bool canTriggerEvent = !hexPending && !survivor.Owner.IsNeutral;
            return new BattleEncounterContinuation(hexPending, null, canTriggerEvent);
        }
    }
}
