using System.Linq;
using Game.Aviation;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Units;

namespace Game.Combat
{
    // Strategic ground-contact eligibility and opponent selection. Tactical battle and
    // hero-only Capture/Kill share this entry; stealth and aviation filter both paths.
    public static class BattleInitiator
    {
        // "Not Combat Capable": a hero-only army (or an empty one) can't fight a Ground Combat
        // round — heroes never act in BattleTurnOrder's own acting queue, even though a hero
        // standing on the tactical grid remains a legal passive attack target. At least one
        // non-hero ground combatant is required. Still used for exactly that narrower question (can this
        // army take part in the Tactical Battle Module / does it still have a real fighting
        // force) — see BattleEngine.EvaluateBattleEnd, and the hunter-needs-units rule in
        // BattleScreenUI.Combat.cs.
        public static bool IsCombatCapable(ArmyData army)
        {
            if (army == null || AviationRules.IsAirArmy(army) || AviationRules.IsAirfield(army))
                return false;
            foreach (UnitData member in army.Members)
                if (member.IsGroundCombatant)
                    return true;
            return false;
        }

        // Whether `army` is a valid CONTACT target at all — merely non-empty, hero-only
        // included. Broader than IsCombatCapable on purpose: this used to just BE
        // IsCombatCapable, which made a hero-only army completely untouchable — that was only
        // ever a stand-in for not having built the Capture Kill Challenge yet (see the user's
        // own note), not a permanent rule. A hero-only army found this way never enters the
        // Tactical Battle Module (see HexSelectionController.Movement.cs's own branch) — it goes
        // straight to BattleScreenUI.BeginCaptureKillEncounter instead, since there's nothing
        // for a normal battle round to actually do against it.
        // An air army/airfield is likewise never a CONTACT target here — a ground army arriving
        // on a hex that only holds one of those must not open the ordinary battle screen against
        // aircraft; aviation has its own separate AA/air-strike resolution instead. An airfield
        // specifically is only ever emptied by capturing the Base building underneath it (see
        // BuildingRegistry.CaptureOrDestroyIfUndefended -> AviationActions.ReturnAircraftToDeck),
        // never fought directly.
        public static bool IsEngageable(ArmyData army) => army != null && army.Members.Count > 0
            && !AviationRules.IsAirArmy(army) && !AviationRules.IsAirfield(army);

        // Individual stealth (see Game.Map.StealthSystem): the observer-aware forms every
        // ground-contact/target query MUST use instead of the bare ones above. A member
        // hidden from `observer` is not on the hex as far as they're concerned — a mixed
        // army is engageable through its visible members only, and an army every one of
        // whose members is hidden from `observer` is not engageable / not combat-capable
        // to them at all (never an auto-reveal — the contact simply doesn't happen).
        public static bool IsEngageable(ArmyData army, PlayerSetupData observer)
            => army != null && !AviationRules.IsAirArmy(army) && !AviationRules.IsAirfield(army)
               && Game.Map.StealthSystem.HasAnyTargetableMember(army, observer);

        public static bool IsCombatCapable(ArmyData army, PlayerSetupData observer)
            => army != null && !AviationRules.IsAirArmy(army) && !AviationRules.IsAirfield(army)
               && Game.Map.StealthSystem.HasTargetableCombatMember(army, observer);

        // 2026-10-18 (project owner's decision) — a Base's own garrison defends its building even
        // while its members are in stealth: an enemy arriving on the hex meets it, and its hidden
        // members reveal when the battle is joined (BattleEncounterCoordinator.
        // PrepareCommittedEncounter), so the battle screen shows them. Only an ordinary
        // (non-garrison) army that is hidden from the arriving player stays out of the defence.
        // Playtest 2026-10-18: Thane walked into Brynn's Base (-2,1) whose only garrison body was a
        // hidden Hooded, took it without a fight and left Brynn's garrison inside.
        public static bool IsBuildingGarrison(ArmyData army)
        {
            if (army == null || !army.IsGarrison || army.Members.Count == 0 || army.Owner == null
                || AviationRules.IsAirArmy(army) || AviationRules.IsAirfield(army))
                return false;
            BuildingData building = BuildingRegistry.FindAt(army.Hex);
            return building != null && building.Owner == army.Owner;
        }

        // THE one answer to "does `resident` still hold its owner's building against `attacker`":
        // a resident `attacker` can engage, or the building's own garrison (hidden or not).
        public static bool DefendsBuildingAgainst(ArmyData resident, PlayerSetupData attacker) =>
            resident != null && resident.Owner != attacker
            && (IsEngageable(resident, attacker) || IsBuildingGarrison(resident));

        // The opponent `mover` meets on the hex it has come to stand on (a finished move, a
        // retreat landing, the next fight after a victory, the round-end sweep): the defender
        // FindEnemyAt picks among those `mover` can see, else the building's own hidden garrison.
        // Never used for route planning or previews: a hidden garrison stays unknown until the
        // army actually arrives.
        public static ArmyData FindDefenderOnArrival(HexCoord hex, ArmyData mover)
        {
            ArmyData enemy = FindEnemyAt(hex, mover);
            if (enemy != null || mover?.Owner == null)
                return enemy;
            bool heroOnlyMover = !IsCombatCapable(mover);
            return ArmyRegistry.AllAt(hex)
                .Where(a => a.Owner != mover.Owner && IsBuildingGarrison(a)
                    && (!heroOnlyMover || IsCombatCapable(a)))
                .OrderBy(a => a.Id)
                .FirstOrDefault();
        }

        // A visible combatant starts ground contact. A visible hero-only army also triggers
        // contact, but is the hunted side of a Capture/Kill encounter, not a tactical attacker.
        // A visible hero also brings a mixed army into contact when its other members hide.
        public static bool CanInitiateContact(ArmyData mover)
        {
            if (mover == null || AviationRules.IsAirArmy(mover) || AviationRules.IsAirfield(mover))
                return false;
            foreach (UnitData member in mover.Members)
                if (member.IsGroundCombatant && !member.IsHidden)
                    return true;
            return mover.Members.Any(member => member.IsHero && !member.IsHidden);
        }

        // An unresolved contact on `mover`'s own hex that holds it there until it is resolved
        // (battle or Capture/Kill). Same pairing rule as the round-end sweep (GameTurnController.
        // TryFindNextContestedBattle): an ordinary army fully in stealth never holds anyone, even
        // when `mover`'s owner has detected it — it walked in hidden and did nothing, and the
        // detecting player attacks it only by an explicit order. A building's own garrison still
        // holds (it defends hidden or not).
        public static bool IsHeldByContact(ArmyData mover)
        {
            if (mover == null || !CanInitiateContact(mover))
                return false;
            PlayerSetupData observer = mover.Owner;
            bool heroOnlyMover = !IsCombatCapable(mover);
            foreach (ArmyData army in ArmyRegistry.AllAt(mover.Hex))
            {
                if (army.Owner == observer || !IsEngageable(army, observer))
                    continue;
                if (heroOnlyMover && !IsCombatCapable(army, observer))
                    continue;
                if (Game.Map.StealthSystem.IsArmyFullyHidden(army) && !IsBuildingGarrison(army))
                    continue;
                return true;
            }
            return false;
        }

        // 2026-11-09 (project owner's decision, match P4) — an enemy army `owner` has detected
        // (at least one member targetable by `owner`, StealthSystem.HasAnyTargetableMember) that
        // stands on the hex of `owner`'s own building is fought at the start of `owner`'s turn,
        // when `owner` has a combat-capable ground army on that hex (garrison or not). The
        // strongest of those armies against that enemy initiates (StrongestInitiatorAgainst).
        // Match 2026-11-09: Ysolde's fully hidden Grit Wolves sat on Brynn's Citadel T10-T14
        // beside a 4-8 unit garrison that could not attack its own hex. Elsewhere a detected
        // fully hidden army still holds nobody (IsHeldByContact) and is attacked only by an
        // explicit order. `skip` excludes pairings (initiator id, enemy id) already fought.
        public static bool TryFindOwnBuildingContact(PlayerSetupData owner,
            System.Collections.Generic.ICollection<(int Initiator, int Enemy)> skip,
            out HexCoord hex, out System.Collections.Generic.List<ArmyData> participants)
        {
            hex = default;
            participants = null;
            if (owner == null)
                return false;
            foreach (BuildingData building in BuildingRegistry.AllBuildings()
                .Where(b => b != null && b.Owner == owner)
                .OrderBy(b => b.Hex.Q).ThenBy(b => b.Hex.R))
            {
                foreach (ArmyData enemy in ArmyRegistry.AllAt(building.Hex)
                    .Where(a => a.Owner != owner && IsEngageable(a, owner))
                    .OrderBy(a => a.Id))
                {
                    ArmyData initiator = StrongestInitiatorAgainst(building.Hex, owner, enemy);
                    if (initiator == null || skip != null && skip.Contains((initiator.Id, enemy.Id)))
                        continue;
                    hex = building.Hex;
                    participants = new System.Collections.Generic.List<ArmyData> { initiator, enemy };
                    return true;
                }
            }
            return false;
        }

        // `owner`'s combat-capable ground army on `hex` that beats `enemy`'s members visible to
        // `owner` most easily — the attacker-side read of the canonical comparator
        // (CompareDefenderHardness: higher WinChance, then surviving HP, then lower critical
        // chance, then lower army id).
        internal static ArmyData StrongestInitiatorAgainst(HexCoord hex, PlayerSetupData owner, ArmyData enemy)
        {
            if (owner == null || enemy == null)
                return null;
            var visibleMembers = Game.Map.StealthSystem.TargetableMembersFor(enemy, owner)
                .Where(member => member != null)
                .ToList();
            var visibleRoster = visibleMembers.Select(WorthIt.FromLiveUnit).ToList();
            UnitData commander = enemy.Commander;
            WorthIt.SideCommander enemyCommander = commander != null && visibleMembers.Contains(commander)
                ? WorthIt.SideCommander.Of(commander) : default;
            ArmyData best = null;
            WorthIt.BattleEstimate bestEstimate = default;
            foreach (ArmyData army in ArmyRegistry.AllAt(hex))
            {
                if (army.Owner != owner || !IsCombatCapable(army))
                    continue;
                WorthIt.BattleEstimate estimate = WorthIt.Estimate(army, visibleRoster, 0f, enemyCommander,
                    environment: BattleEnvironment.At(hex));
                // Arguments crossed on purpose: `bestEstimate` "harder" than `estimate` means this
                // army wins more easily; on a full tie the lower army id is kept.
                if (best == null || CompareDefenderHardness(bestEstimate, army.Id, estimate, best.Id) < 0)
                {
                    best = army;
                    bestEstimate = estimate;
                }
            }
            return best;
        }

        // Contact selection has two forms because many callers only ask the occupancy question
        // ("does any enemy stand here?"), while a committed encounter also knows the concrete
        // mover. Only the latter can answer "which defender is hardest for THIS attacker" without
        // inventing a context-free power scalar.
        public static ArmyData FindEnemyAt(HexCoord hex, PlayerSetupData observer) =>
            FindEnemyAt(hex, observer, null);

        public static ArmyData FindEnemyAt(HexCoord hex, ArmyData mover) =>
            FindEnemyAt(hex, mover?.Owner, mover);

        private static ArmyData FindEnemyAt(HexCoord hex, PlayerSetupData observer, ArmyData mover)
        {
            ArmyData best = null;
            WorthIt.BattleEstimate bestEstimate = default;
            bool heroOnlyMover = mover != null && !IsCombatCapable(mover);

            foreach (ArmyData army in ArmyRegistry.AllAt(hex))
            {
                if (army.Owner == observer || !IsEngageable(army, observer))
                    continue;
                // Heroes cannot hunt each other. A moving solo hero needs a real, visible
                // ground force on the other side; its empty tactical roster has no battle odds
                // with which to rank hunters, so use the occupancy query's stable ordering.
                if (heroOnlyMover && !IsCombatCapable(army, observer))
                    continue;

                // An occupancy-only caller never consumes combat ranking. Keep its result stable
                // without paying for a Monte Carlo estimate or reviving Attack+Defense.
                if (mover == null || heroOnlyMover)
                {
                    if (best == null || army.Id < best.Id)
                        best = army;
                    continue;
                }

                // Whole visible roster — WorthIt keeps only ground combatants itself. The defending
                // army's commander counts when the mover can see it (its initiative and Luck are part
                // of how hard that army is to beat).
                var visibleMembers = Game.Map.StealthSystem.TargetableMembersFor(army, observer)
                    .Where(member => member != null)
                    .ToList();
                var visibleRoster = visibleMembers.Select(WorthIt.FromLiveUnit).ToList();
                UnitData commander = army.Commander;
                WorthIt.BattleEstimate estimate = WorthIt.Estimate(mover, visibleRoster, 0f,
                    commander != null && visibleMembers.Contains(commander)
                        ? WorthIt.SideCommander.Of(commander) : default, environment: BattleEnvironment.At(hex));

                if (best == null || IsHarderDefender(estimate, army.Id, bestEstimate, best.Id))
                {
                    best = army;
                    bestEstimate = estimate;
                }
            }
            return best;
        }

        private static bool IsHarderDefender(in WorthIt.BattleEstimate candidate, int candidateId,
            in WorthIt.BattleEstimate incumbent, int incumbentId) =>
            CompareDefenderHardness(candidate, candidateId, incumbent, incumbentId) < 0;

        // Canonical attacker-specific defender tie-break, exposed so no second copy of this
        // comparison exists anywhere in the assembly (2026-09-14, Housekeeping contact-selection
        // sync — see project owner's own report). Negative = `a` is the harder defender (lower
        // attacker WinChance, then lower surviving-HP ratio on win, then higher critical-after-win
        // chance, then lower stable army id).
        internal static int CompareDefenderHardness(in WorthIt.BattleEstimate a, int aId,
            in WorthIt.BattleEstimate b, int bId)
        {
            const float eps = 0.0001f;
            if (a.WinChance < b.WinChance - eps) return -1;
            if (a.WinChance > b.WinChance + eps) return 1;
            if (a.ExpectedSurvivingHpRatioOnWin < b.ExpectedSurvivingHpRatioOnWin - eps) return -1;
            if (a.ExpectedSurvivingHpRatioOnWin > b.ExpectedSurvivingHpRatioOnWin + eps) return 1;
            if (a.CriticalAfterBattleChance > b.CriticalAfterBattleChance + eps) return -1;
            if (a.CriticalAfterBattleChance < b.CriticalAfterBattleChance - eps) return 1;
            return aId.CompareTo(bId);
        }
    }
}
