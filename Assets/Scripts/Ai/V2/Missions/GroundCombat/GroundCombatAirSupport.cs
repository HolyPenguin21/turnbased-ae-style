using System;
using System.Collections.Generic;
using System.Linq;
using Game.Aviation;
using Game.Ai;
using Game.Combat;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Units;

namespace Game.Ai.V2
{
    // One way an already-fielded free wing can support an existing ground-combat task (Attack,
    // Raid, ActiveDefence): fly to the task's target, strike it over one or more of its own turns,
    // fly home. It is a technical assignment serving that task, never a strategic goal of its own.
    internal readonly struct AirSupportOption
    {
        internal readonly int WingArmyId;
        internal readonly HexCoord LandingHex;
        internal readonly int EtaTurns;
        internal readonly int FirstStrikeEta;
        // Strike turns the series can deliver before it must land (AviationRange.StrikeTurns).
        internal readonly int StrikeTurns;
        // Expected damage of the whole series against the KNOWN roster; 0 when the roster is
        // unknown (RosterKnown false) — never a fictitious fight against an empty roster.
        internal readonly float ExpectedDamage;
        internal readonly bool RosterKnown;
        // The lane's own win read after the expected series (== current when the roster is unknown).
        internal readonly float WinAfter;
        // The sortie launch now (0 / 0 when the wing already flies a paid sortie).
        internal readonly float Ap;
        // Always 0: continuing a paid sortie costs nothing on later turns.
        internal readonly float RecurringAp;
        internal readonly ResourceVector Resources;
        // WingArmyId names an own airfield: its stored aircraft (StoredSupportGroup) launch for
        // this sortie, and the wing is formed when the leg executes.
        internal readonly bool FromStorage;
        internal readonly TaskScore? ServiceScore;
        // 2026-11-02 — the ground package after the expected series (the input WinAfter reads);
        // null when the roster is unknown. AttackSupportProjection prices a march against it.
        internal readonly IReadOnlyList<WorthIt.DefendingArmy> OppositionAfter;
        // 2026-11-13 — the observed air-target rosters after the expected series (survivors with
        // their wounds and Luck): what the next wing of a series strikes (Series). Null when the
        // roster is unknown or the snapshot carries no air sightings.
        internal readonly IReadOnlyList<AiMapMemory.KnownAirSighting> TargetsAfter;

        internal AirSupportOption(int wingArmyId, HexCoord landingHex, int etaTurns,
            int firstStrikeEta, int strikeTurns, float expectedDamage, bool rosterKnown,
            float winAfter, float ap, ResourceVector resources, bool fromStorage = false, TaskScore? serviceScore = null,
            IReadOnlyList<WorthIt.DefendingArmy> oppositionAfter = null,
            IReadOnlyList<AiMapMemory.KnownAirSighting> targetsAfter = null)
        {
            OppositionAfter = oppositionAfter;
            TargetsAfter = targetsAfter;
            ServiceScore = serviceScore;
            FromStorage = fromStorage;
            WingArmyId = wingArmyId;
            LandingHex = landingHex;
            EtaTurns = etaTurns;
            FirstStrikeEta = firstStrikeEta;
            StrikeTurns = strikeTurns;
            ExpectedDamage = expectedDamage;
            RosterKnown = rosterKnown;
            WinAfter = winAfter;
            Ap = ap;
            RecurringAp = 0f;
            Resources = resources;
        }
    }

    // A resolved wing and its current sortie state, for the provisioning half below. `Wing` is an
    // own airfield when the sortie launches stored aircraft (IsStored).
    internal readonly struct AirSupportWing
    {
        internal readonly ArmyData Wing;
        internal bool IsStored => AviationRules.IsAirfield(Wing);
        internal readonly AirSortie Active;
        // An existing strike sortie this lane already flies (outbound or holding over the target).
        internal readonly bool Continuing;

        internal AirSupportWing(ArmyData wing, AirSortie active, bool continuing)
        {
            Wing = wing;
            Active = active;
            Continuing = continuing;
        }
    }

    // ===========================================================================================
    //  THE ONE AIR SUPPORT OF A GROUND-COMBAT TASK — shared by Raid (a recovery option of its
    //  AirSupport phase), Attack (a side leg beside the assault) and ActiveDefence (a separate
    //  AirSupport intent of the same threat). Each lane keeps its own target identity, win read and
    //  strike policy; wing choice, the strike-series calendar and estimate, landing base, leg
    //  requirements, sortie provisioning and the flight cycle exist once.
    //
    //  Admission is the existing task plus a free wing, a recoverable route and the launch cost
    //  fitting the free bank — no arrival window, no intel age, no minimum win gain. A known roster
    //  only ranks the options (and rejects a wing that physically cannot damage it).
    // ===========================================================================================
    internal static partial class GroundCombatAirSupport
    {
        internal static IReadOnlyList<AviationCombatEstimator.ExplosionCollateral> ExplosionCollateral(
            WorldSnapshot snap, HexCoord hex, int? wingId, AirStrikePolicy policy)
        {
            var result = new List<AviationCombatEstimator.ExplosionCollateral>();
            foreach (var own in snap?.Self?.Armies ?? Array.Empty<ArmySnapshot>())
                if (own.ArmyId != wingId && own.Hex.Equals(hex))
                    foreach (var unit in own.MembersWithHeroes?.Count > 0 ? own.MembersWithHeroes
                        : own.Members ?? Array.Empty<WorthIt.DefenderProfile>())
                        result.Add(new AviationCombatEstimator.ExplosionCollateral(unit, true, armyId: own.ArmyId));
            foreach (var building in snap?.Known?.Buildings ?? Array.Empty<AiMapMemory.KnownBuilding>())
                if (building.Hex.Equals(hex))
                {
                    int index = 0;
                    foreach (var structure in building.ExplosionStructures ?? Array.Empty<WorthIt.DefenderProfile>())
                        result.Add(new AviationCombatEstimator.ExplosionCollateral(structure, building.Owner == snap.Observer,
                            index++ == 0 && building.IsStartingCitadel && building.Owner == snap.Observer));
                }
            // Exact mission targeting selects the hex, never shields its other occupants from a bomb.
            foreach (var other in KnownAirTargets(snap, hex, AirStrikePolicy.Standard))
                if (policy.ExactTargetArmyId.HasValue && other.ArmyId != policy.ExactTargetArmyId.Value)
                    foreach (var unit in other.Roster.Units)
                        result.Add(new AviationCombatEstimator.ExplosionCollateral(unit, false, armyId: other.ArmyId));
            return result;
        }
        internal static bool WingLanded(PlayerSetupData player, int? armyId) =>
            armyId.HasValue && OwnWorld.Of(player).Army(armyId.Value)?.AirWingLanded == true;

        // Absence is evidence only after a fresh observation reconciled the aviation target pool.
        // Fogged or stale empty collections never suppress a blind support sortie.
        internal static bool TargetKnownEmpty(WorldSnapshot snap, HexCoord hex, AirStrikePolicy policy) =>
            snap?.Known?.AirSightings != null
            && ReconIntelSnapshotRegistry.TryGetLastObservedTurn(snap, hex, out int observed)
            && observed == snap.TurnNumber
            && !HasHostileStructure(snap, hex)
            && KnownAirTargets(snap, hex, policy).Sum(s => s.Roster.Units.Count) <= policy.MinimumSurvivors;

        internal static bool HasHostileStructure(WorldSnapshot snap, HexCoord hex) =>
            (snap?.Known?.Buildings ?? Array.Empty<AiMapMemory.KnownBuilding>()).Any(b =>
                b.Hex.Equals(hex) && b.Owner != snap.Observer
                && b.ExplosionStructures?.Any(p => p.HitPoints > 0) == true);

        private static List<AiMapMemory.KnownAirSighting> AirTargets(
            IEnumerable<AiMapMemory.KnownAirSighting> sightings, PlayerSetupData observer,
            HexCoord hex, AirStrikePolicy policy) =>
            (sightings ?? Array.Empty<AiMapMemory.KnownAirSighting>())
                .Where(s => s.Hex.Equals(hex) && s.Owner != observer
                    && (!policy.ExactTargetArmyId.HasValue || s.ArmyId == policy.ExactTargetArmyId.Value))
                .OrderBy(s => s.ArmyId).ToList();

        internal static List<AiMapMemory.KnownAirSighting> KnownAirTargets(WorldSnapshot snap,
            HexCoord hex, AirStrikePolicy policy) => AirTargets(snap?.Known?.AirSightings, snap?.Observer, hex, policy);

        internal static int KnownTargetCount(WorldSnapshot snap, HexCoord hex, AirStrikePolicy policy,
            IReadOnlyList<WorthIt.DefendingArmy> legacyOpposition) =>
            snap?.Known?.AirSightings != null
                ? KnownAirTargets(snap, hex, policy).Sum(s => s.Roster.Units.Count)
                : WorthIt.UnitsOf(legacyOpposition).Count;

        internal static bool TargetKnownEmpty(PlayerSetupData player, int turn, HexCoord hex, AirStrikePolicy policy) =>
            AiReconIntelMemory.TryGetLastObservedTurn(player, hex, out int observed)
            && observed == turn
            && !AiMapMemory.AllKnownBuildings(player).Any(b => b.Hex.Equals(hex) && b.Owner != player
                && b.ExplosionStructures?.Any(p => p.HitPoints > 0) == true)
            && AirTargets(AiMapMemory.AllKnownAirSightings(player), player, hex, policy)
                .Sum(s => s.Roster.Units.Count) <= policy.MinimumSurvivors;

        // Apply only the struck armies to the ground package. Event guards and other targets of
        // the later ground battle retain their own roster/commander/terrain facts.
        internal static IReadOnlyList<WorthIt.DefendingArmy> AfterAirStrike(
            IReadOnlyList<WorthIt.DefendingArmy> opposition,
            IReadOnlyList<AiMapMemory.KnownAirSighting> targets,
            AviationCombatEstimator.AirStrikeEstimate estimate)
        {
            var projected = new Dictionary<int, (List<WorthIt.DefenderProfile> Bodies, WorthIt.SideCommander Commander)>();
            var survivors = new Dictionary<int, WorthIt.DefenderProfile>();
            var survivorLuckByMember = new Dictionary<int, int>();
            for (int i = 0; i < estimate.ExpectedDefendersAfter.Count; i++)
            {
                int source = estimate.SurvivorSourceIndices != null ? estimate.SurvivorSourceIndices[i] : i;
                survivors[source] = estimate.ExpectedDefendersAfter[i];
                if (estimate.ExpectedCurrentLuckAfter != null && i < estimate.ExpectedCurrentLuckAfter.Count)
                    survivorLuckByMember[source] = estimate.ExpectedCurrentLuckAfter[i];
            }
            int offset = 0;
            foreach (var target in targets)
            {
                var bodies = new List<WorthIt.DefenderProfile>();
                var healers = new List<WorthIt.DefenderProfile>();
                WorthIt.SideCommander CommanderAt(int index, WorthIt.DefenderProfile hero) =>
                    new WorthIt.SideCommander(hero.Initiative,
                        survivorLuckByMember.TryGetValue(offset + index, out int remaining)
                            ? remaining : target.Roster.CurrentLuckByMember[index]);
                WorthIt.SideCommander commander = default;
                for (int i = 0; i < target.Roster.Units.Count; i++)
                    if (survivors.TryGetValue(offset + i, out var unit))
                    {
                        if (unit.IsHero && unit.HitPoints > 0 && unit.Abilities.Contains(Game.Cards.UnitAbilities.Heal))
                            healers.Add(unit);
                        if (unit.IsGroundCombatant) bodies.Add(unit);
                        if (unit.IsHero && !commander.Present && target.Roster.CommanderIndex >= 0)
                            commander = CommanderAt(i, unit);
                    }
                if (target.Roster.CommanderIndex >= 0
                    && survivors.TryGetValue(offset + target.Roster.CommanderIndex, out var survivingCommander))
                    commander = CommanderAt(target.Roster.CommanderIndex, survivingCommander);
                if (commander.Present && healers.Count > 0)
                    commander = new WorthIt.SideCommander(commander.Initiative, commander.LuckCurrent, healers);
                projected[target.ArmyId] = (bodies, commander);
                offset += target.Roster.Units.Count;
            }
            var result = new List<WorthIt.DefendingArmy>();
            foreach (WorthIt.DefendingArmy army in opposition ?? Array.Empty<WorthIt.DefendingArmy>())
                if (army.ArmyId.HasValue && projected.TryGetValue(army.ArmyId.Value, out var after))
                {
                    if (after.Bodies.Count > 0 || after.Commander.Present)
                        result.Add(army.With(after.Bodies,
                            targets.First(t => t.ArmyId == army.ArmyId.Value).Roster.CommanderIndex < 0
                                ? army.Commander : after.Commander,
                            army.DefenseBonusOverride, army.BuildingDefenseBonus));
                }
                else result.Add(army);
            return result;
        }

        internal static List<AirSupportOption> Options(WorldSnapshot snap,
            IReadOnlyList<WorthIt.DefendingArmy> opposition, HexCoord targetHex,
            AirStrikePolicy policy, Func<IReadOnlyList<WorthIt.DefendingArmy>, float> winAgainst,
            float currentWin, ISet<int> unavailableArmyIds, int? fixedWingArmyId = null,
            CombatAirSupportRequest? supportRequest = null,
            IReadOnlyList<AiMapMemory.KnownAirSighting> struckTargets = null)
        {
            var result = new List<AirSupportOption>();
            if (snap?.Self?.Armies == null || TargetKnownEmpty(snap, targetHex, policy)
                || (supportRequest?.IsStockPreparation == true && ReferenceEquals(snap.Map, null)))
                return result;
            HexCoord? landing = LandingBase(snap, targetHex);
            if (ReferenceEquals(snap.Map, null) && !landing.HasValue)
                return result;
            opposition = opposition ?? Array.Empty<WorthIt.DefendingArmy>();
            // BuildKnown always supplies this collection. Null retains the legacy contract for
            // synthetic/older snapshots; production must never build air targets from ground guards.
            bool observedAir = snap?.Known?.AirSightings != null;
            // `struckTargets` — the rosters an earlier wing of the same series leaves (Series).
            IReadOnlyList<AiMapMemory.KnownAirSighting> airTargets = struckTargets
                ?? KnownAirTargets(snap, targetHex, policy);
            List<WorthIt.DefenderProfile> defenders = observedAir
                ? airTargets.SelectMany(s => s.Roster.Units).ToList() : WorthIt.UnitsOf(opposition);
            bool rosterKnown = defenders.Count > 0;
            int defenderLuck = opposition.Where(o => o.Commander.Present)
                .Select(o => o.Commander.LuckCurrent).DefaultIfEmpty(0).Max();

            foreach (ArmySnapshot wing in snap.Self.Armies
                .Where(x => x != null && x.IsAir && !x.IsAirfield && !x.IsPrison
                    && x.MemberCount > 0 && x.CurrentMovement > 0
                    && (!fixedWingArmyId.HasValue || x.ArmyId == fixedWingArmyId.Value)
                    && (unavailableArmyIds == null || !unavailableArmyIds.Contains(x.ArmyId)))
                .OrderBy(x => x.ArmyId))
            {
                if (!ReferenceEquals(snap.Map, null) && observedAir)
                {
                    ArmyData live = OwnWorld.Of(snap.Observer).Army(wing.ArmyId);
                    if (live == null) continue;
                    AirSortie active = AirSortieRegistry.ForArmy(snap.Observer, live);
                    bool reconHandoff = active?.Kind == AirSortieKind.Recon
                        && policy.Kind == AirStrikePolicyKind.DefenceSupport
                        && HasImmediateDefenceService(snap, live, policy.ExactTargetArmyId);
                    if (active != null && !reconHandoff
                        && (!fixedWingArmyId.HasValue || active.Kind != AirSortieKind.Strike))
                        continue;
                    var projection = ProjectService(snap, snap.Observer, snap.Map, live.Members,
                        live.Hex, supportRequest ?? new CombatAirSupportRequest(default, targetHex, policy, default), live,
                        firstStrikeThisTurnOnly: reconHandoff, struckTargets: struckTargets);
                    if (!projection.HasValue) continue;
                    CombatAirService service = projection.Value;
                    IReadOnlyList<WorthIt.DefendingArmy> serviceAfter = service.RosterKnown
                        ? AfterAirStrike(opposition, airTargets, service.Estimate) : null;
                    float projectedWin = serviceAfter != null && winAgainst != null ? winAgainst(serviceAfter) : currentWin;
                    result.Add(new AirSupportOption(wing.ArmyId, service.Landing, service.FirstStrikeEta,
                        service.FirstStrikeEta, service.StrikeTurns,
                        service.RosterKnown ? service.Estimate.NetExpectedDamage : 0f,
                        service.RosterKnown, projectedWin, service.Ap,
                        new ResourceVector(0f, 0f, service.Energy, 0f, 0f), serviceScore: service.Score,
                        oppositionAfter: serviceAfter,
                        targetsAfter: service.RosterKnown ? AfterStrikeTargets(airTargets, service.Estimate) : null));
                    continue;
                }
                List<WorthIt.DefenderProfile> attackers = (wing.RecoveryMembers
                        ?? Array.Empty<RaidRecoveryMemberSnapshot>())
                    .Where(x => x.IsAviation)
                    .OrderBy(x => x.UnitIndex)
                    .Select(x => x.CurrentProfile).ToList();
                if (attackers.Count == 0)
                    continue;

                int strikeTurns = StrikeTurns(snap, wing, targetHex, landing.Value);
                if (strikeTurns <= 0)
                    continue;
                int eta = SortieEta(snap, wing, targetHex);
                ArmyData liveWing = eta <= 1 ? OwnWorld.Of(snap.Observer).Army(wing.ArmyId) : null;
                bool[] firstPassSpent = liveWing == null ? null :
                    (wing.RecoveryMembers ?? Array.Empty<RaidRecoveryMemberSnapshot>())
                        .Where(x => x.IsAviation).OrderBy(x => x.UnitIndex)
                        .Select(x => x.UnitIndex >= 0 && x.UnitIndex < liveWing.Members.Count
                            && liveWing.Members[x.UnitIndex].HasAirAttackedThisTurn).ToArray();

                float damage = 0f;
                float winAfter = currentWin;
                IReadOnlyList<WorthIt.DefendingArmy> after = null;
                IReadOnlyList<AiMapMemory.KnownAirSighting> targetsAfter = null;
                if (rosterKnown)
                {
                    AviationCombatEstimator.AirStrikeEstimate estimate =
                        observedAir
                            ? AviationCombatEstimator.EstimateAirStrikeAgainstArmies(attackers,
                                airTargets.Select(t => t.Roster).ToList(), policy, strikeTurns, firstPassSpent,
                                ExplosionCollateral(snap, targetHex, wing.ArmyId, policy))
                            : AviationCombatEstimator.EstimateAirStrike(attackers, defenders, policy,
                                strikeTurns, defenderLuck, ExplosionCollateral(snap, targetHex, wing.ArmyId, policy));
                    // A wing that physically cannot hurt the known roster serves nothing; the
                    // RaidSupport survivor floor stays the raid's own policy.
                    if (estimate.NetExpectedDamage <= AiConfigV2.allocatorSliceEpsilon
                        || estimate.ExpectedDefendersAfter.Count < policy.MinimumSurvivors)
                        continue;
                    damage = estimate.NetExpectedDamage;
                    after = observedAir ? AfterAirStrike(opposition, airTargets, estimate)
                        : AfterStrike(opposition, estimate.ExpectedDefendersAfter,
                            SourceIndices(estimate, defenders.Count));
                    if (observedAir)
                        targetsAfter = AfterStrikeTargets(airTargets, estimate);
                    if (winAgainst != null)
                        winAfter = winAgainst(after);
                }

                result.Add(new AirSupportOption(wing.ArmyId, landing.Value, eta, eta, strikeTurns,
                    damage, rosterKnown, winAfter, wing.PendingActivationApCost,
                    new ResourceVector(0f, 0f, wing.PendingActivationEnergyCost, 0f, 0f),
                    oppositionAfter: after, targetsAfter: targetsAfter));
            }

            // Stored aircraft are the same support (playtest 2026-10-22, Kryll T17-T21: Rusty
            // Vulture stayed in its airfield while Ysolde's assault marched three turns, because
            // only formed wings were candidates). The airfield stands for the launch; the wing is
            // formed when the leg executes (GroundCombatLegStep.MaterializeSupportWing).
            if (ReferenceEquals(snap.Map, null) || !observedAir)
                return result;
            foreach (ArmySnapshot field in snap.Self.Armies
                .Where(x => x != null && x.IsAirfield && !x.IsPrison && x.MemberCount > 0
                    && (!fixedWingArmyId.HasValue || x.ArmyId == fixedWingArmyId.Value)
                    && (unavailableArmyIds == null || !unavailableArmyIds.Contains(x.ArmyId)))
                .OrderBy(x => x.ArmyId))
            {
                ArmyData live = OwnWorld.Of(snap.Observer).Army(field.ArmyId);
                if (StoredSupportGroup(snap, live, targetHex, policy, out CombatAirService service, supportRequest,
                        struckTargets).Count == 0)
                    continue;
                IReadOnlyList<WorthIt.DefendingArmy> storedAfter = service.RosterKnown
                    ? AfterAirStrike(opposition, airTargets, service.Estimate) : null;
                float projectedWin = storedAfter != null && winAgainst != null ? winAgainst(storedAfter) : currentWin;
                result.Add(new AirSupportOption(field.ArmyId, service.Landing, service.FirstStrikeEta,
                    service.FirstStrikeEta, service.StrikeTurns,
                    service.RosterKnown ? service.Estimate.NetExpectedDamage : 0f,
                    service.RosterKnown, projectedWin, service.Ap,
                    new ResourceVector(0f, 0f, service.Energy, 0f, 0f), fromStorage: true, serviceScore: service.Score,
                    oppositionAfter: storedAfter,
                    targetsAfter: service.RosterKnown ? AfterStrikeTargets(airTargets, service.Estimate) : null));
            }
            return result;
        }

        // THE stored aircraft one support launch takes from `airfield` against this strike: the
        // single aircraft with the best projected service (more damage, then cheaper launch, then
        // runtime id). The option, the provisioning and the execution all read this one choice,
        // so they always name the same aircraft. Empty when no stored aircraft can serve.
        internal static List<UnitData> StoredSupportGroup(WorldSnapshot snap, ArmyData airfield,
            HexCoord targetHex, AirStrikePolicy policy, out CombatAirService service,
            CombatAirSupportRequest? supportRequest = null,
            IReadOnlyList<AiMapMemory.KnownAirSighting> struckTargets = null)
        {
            service = default;
            var best = new List<UnitData>();
            if (snap?.Observer == null || ReferenceEquals(snap.Map, null) || airfield == null
                || !AviationRules.IsAirfield(airfield) || airfield.Owner != snap.Observer)
                return best;
            var request = supportRequest ?? new CombatAirSupportRequest(default, targetHex, policy, default);
            foreach (UnitData aircraft in airfield.Members
                .Where(u => u != null && AviationRules.IsAviation(u) && AviationRules.EffectiveMoveCurrent(u) > 0)
                .OrderBy(u => u.RuntimeId))
            {
                CombatAirService? s = ProjectService(snap, snap.Observer, snap.Map, new[] { aircraft },
                    airfield.Hex, request, struckTargets: struckTargets);
                if (!s.HasValue)
                    continue;
                float damage = s.Value.RosterKnown ? s.Value.Estimate.NetExpectedDamage : 0f;
                float bestDamage = best.Count == 0 ? -1f
                    : service.RosterKnown ? service.Estimate.NetExpectedDamage : 0f;
                float price = s.Value.Ap + s.Value.Energy * AiConfigV2.actionPriceResourceAp;
                float bestPrice = service.Ap + service.Energy * AiConfigV2.actionPriceResourceAp;
                if (best.Count == 0 || damage > bestDamage + AiConfigV2.allocatorSliceEpsilon
                    || (System.Math.Abs(damage - bestDamage) <= AiConfigV2.allocatorSliceEpsilon && price < bestPrice))
                {
                    best.Clear();
                    best.Add(aircraft);
                    service = s.Value;
                }
            }
            return best;
        }

        // THE support source of a lane's bound id: a formed wing, or an own airfield whose stored
        // aircraft launch for the sortie. Null when the id is neither any more.
        internal static ArmySnapshot SupportSource(WorldSnapshot snap, int armyId) =>
            snap?.Self?.Armies?.FirstOrDefault(a => a != null && a.ArmyId == armyId && !a.IsPrison
                && (a.IsAirfield || a.IsAir));

        // A support leg from its source: the ETA of the first strike and the leg requirements
        // (a stored launch is priced on the aircraft StoredSupportGroup names). False when a stored
        // source has nothing left to launch against this target.
        internal static bool SourceLeg(WorldSnapshot snap, ArmySnapshot source, HexCoord targetHex,
            AirStrikePolicy policy, out int eta, out MissionRequirements requirements)
        {
            eta = 0;
            requirements = default;
            if (source == null)
                return false;
            if (!source.IsAirfield)
            {
                eta = SortieEta(snap, source, targetHex);
                if (eta == int.MaxValue) return false;
                requirements = LegRequirements(source, targetHex, eta);
                return true;
            }
            ArmyData field = OwnWorld.Of(snap.Observer).Army(source.ArmyId);
            if (StoredSupportGroup(snap, field, targetHex, policy, out CombatAirService service).Count == 0)
                return false;
            eta = service.FirstStrikeEta;
            requirements = LegRequirements(source, targetHex, eta, service.Ap, service.Energy);
            return true;
        }

        // The launch AP of exactly the stored aircraft a support leg names.
        internal static int StoredLaunchApCost(ArmyData airfield, IReadOnlyList<int> aircraftRuntimeIds) =>
            airfield == null || aircraftRuntimeIds == null ? 0
                : airfield.Members.Where(u => u != null && aircraftRuntimeIds.Contains(u.RuntimeId))
                    .Sum(u => Math.Max(0, u.ActivationApCost));

        // Is this execution-time mover a stored launch still able to form its wing?
        internal static bool IsStoredSource(PlayerSetupData player, ArmyData mover,
            IReadOnlyList<int> aircraftRuntimeIds) =>
            mover != null && AviationRules.IsAirfield(mover) && mover.Owner == player
            && aircraftRuntimeIds != null && aircraftRuntimeIds.Count > 0
            && aircraftRuntimeIds.All(id => mover.Members.Any(u => u != null && u.RuntimeId == id
                && AviationRules.IsAviation(u) && AviationRules.EffectiveMoveCurrent(u) > 0));

        // The ONE ranking of support options: more expected damage of the series, a better lane
        // win, then sooner, cheaper, lower id.
        internal static List<AirSupportOption> Ranked(IEnumerable<AirSupportOption> options) =>
            (options ?? Enumerable.Empty<AirSupportOption>())
                .OrderByDescending(o => o.ExpectedDamage)
                .ThenByDescending(o => o.WinAfter)
                .ThenBy(o => o.EtaTurns)
                .ThenBy(o => o.Ap)
                .ThenBy(o => o.Resources.Energy)
                .ThenBy(o => o.WingArmyId)
                .ToList();

        // 2026-11-13 (owner, match Sable vs Korrin) — THE strike series of several wings on one
        // site. The wings already `bound` come first, in their order; then free options, best
        // first (Ranked: more expected damage — a missile or a bomb carrier before a light frame),
        // until `maxWings`. Each wing is priced on what the wings before it leave (its estimate
        // runs on their survivors: TargetsAfter, or the ground package where the snapshot has no
        // air sightings), so a later wing adds only its own damage and one with nothing left to
        // hurt is not flown. `counts(option, bound)` — the reader's own timing rule; a wing it
        // skips leaves the package unchanged. Only the first wing may serve an unknown roster.
        internal static List<AirSupportOption> Series(WorldSnapshot snap,
            IReadOnlyList<WorthIt.DefendingArmy> opposition, HexCoord targetHex, AirStrikePolicy policy,
            Func<IReadOnlyList<WorthIt.DefendingArmy>, float> winAgainst, float currentWin,
            IReadOnlyList<int> bound, ISet<int> unavailableArmyIds, int maxWings,
            Func<AirSupportOption, bool, bool> counts = null)
        {
            var series = new List<AirSupportOption>();
            var taken = new HashSet<int>(unavailableArmyIds ?? (IEnumerable<int>)Array.Empty<int>());
            foreach (int id in bound ?? Array.Empty<int>())
                taken.Add(id);
            IReadOnlyList<WorthIt.DefendingArmy> package = opposition;
            IReadOnlyList<AiMapMemory.KnownAirSighting> struck = null;
            float win = currentWin;
            // A blind sortie only as the operation's first wing: none bound, none in the series.
            bool first = (bound?.Count ?? 0) == 0;
            bool Admits(AirSupportOption o, bool isBound) =>
                (first && series.Count == 0 || o.RosterKnown && o.ExpectedDamage > AiConfigV2.allocatorSliceEpsilon)
                && (counts == null || counts(o, isBound));
            void Add(AirSupportOption o)
            {
                series.Add(o);
                if (o.OppositionAfter != null) package = o.OppositionAfter;
                if (o.TargetsAfter != null) struck = o.TargetsAfter;
                win = o.WinAfter;
            }
            foreach (int id in bound ?? Array.Empty<int>())
            {
                if (series.Count >= maxWings)
                    break;
                List<AirSupportOption> own = Options(snap, package, targetHex, policy, winAgainst, win,
                    null, fixedWingArmyId: id, struckTargets: struck);
                if (own.Count > 0 && Admits(own[0], true))
                    Add(own[0]);
            }
            int left = int.MaxValue;
            while (series.Count < maxWings && left > 0)
            {
                List<AirSupportOption> free = Ranked(Options(snap, package, targetHex, policy, winAgainst,
                    win, taken, struckTargets: struck));
                int pick = free.FindIndex(o => Admits(o, false));
                if (pick < 0)
                    break;
                Add(free[pick]);
                taken.Add(free[pick].WingArmyId);
                // Every option is a distinct source: with none beside this one, no further call.
                left = free.Count - 1;
            }
            return series;
        }

        // The air-target rosters after a strike: each sighting keeps its identity and its
        // survivors (wounds carried) with their current Luck, in roster order; a wiped army stays
        // with no units, so AfterAirStrike drops it from the ground package. The commander keeps
        // its seat while it survives, else the first surviving hero leads (as in AfterAirStrike).
        internal static List<AiMapMemory.KnownAirSighting> AfterStrikeTargets(
            IReadOnlyList<AiMapMemory.KnownAirSighting> targets,
            AviationCombatEstimator.AirStrikeEstimate estimate)
        {
            var survivors = new Dictionary<int, (WorthIt.DefenderProfile Unit, int Luck)>();
            IReadOnlyList<WorthIt.DefenderProfile> after = estimate.ExpectedDefendersAfter
                ?? Array.Empty<WorthIt.DefenderProfile>();
            for (int i = 0; i < after.Count; i++)
            {
                int source = estimate.SurvivorSourceIndices != null ? estimate.SurvivorSourceIndices[i] : i;
                int luck = estimate.ExpectedCurrentLuckAfter != null && i < estimate.ExpectedCurrentLuckAfter.Count
                    ? estimate.ExpectedCurrentLuckAfter[i] : 0;
                survivors[source] = (after[i], luck);
            }
            var result = new List<AiMapMemory.KnownAirSighting>();
            int offset = 0;
            foreach (AiMapMemory.KnownAirSighting t in targets ?? Array.Empty<AiMapMemory.KnownAirSighting>())
            {
                var units = new List<WorthIt.DefenderProfile>();
                var luckByMember = new List<int>();
                int? commander = t.Roster.CommanderIndex < 0 ? -1 : (int?)null;
                for (int i = 0; i < t.Roster.Units.Count; i++)
                    if (survivors.TryGetValue(offset + i, out var s))
                    {
                        if (i == t.Roster.CommanderIndex) commander = units.Count;
                        units.Add(s.Unit);
                        luckByMember.Add(s.Luck);
                    }
                result.Add(new AiMapMemory.KnownAirSighting(t.Hex, t.Owner, t.SeenTurn, t.IsGroundArmy,
                    new AviationCombatEstimator.DefendingAirArmy(t.ArmyId, units, luckByMember, commander)));
                offset += t.Roster.Units.Count;
            }
            return result;
        }

        // Strike turns this wing can deliver at `target` and still land at `landing`, over the
        // real air routes' transitions (the shared calendar). Provisioning and execution still
        // re-prove the live route.
        internal static int StrikeTurns(WorldSnapshot snap, ArmySnapshot wing, HexCoord target, HexCoord landing)
        {
            if (wing == null) return 0;
            List<int> outbound = AirLegCosts(snap, wing.Hex, target);
            List<int> home = AirLegCosts(snap, target, landing);
            return outbound == null || home == null ? 0 : AviationRange.StrikeTurns(wing.CurrentMovement,
                Math.Max(1, wing.MaxMovement), wing.SafeUnlandedEndsRemaining, outbound, home);
        }

        // The transitions of the air route from -> to, priced by MovementRules (Air profile,
        // current weather). Null when no air route exists. Only a map-less synthetic snapshot
        // stands in a straight line of one point per hex, the same convention as
        // AiV2Util.TravelRoute; a real map never falls back to geometry.
        private static List<int> AirLegCosts(WorldSnapshot snap, HexCoord from, HexCoord to)
        {
            if (ReferenceEquals(snap?.Map, null))
                return Enumerable.Repeat(1, HexGridMath.Distance(from, to)).ToList();
            return AviationRange.StepCostsOrNull(snap.Map, HexPathfinder.FindPath(snap.Map, from, to, airborne: true));
        }

        // The opposition after a strike: each survivor goes back to the army it came from (by its
        // index in UnitsOf(opposition)); an army with no survivor leaves the fight.
        internal static IReadOnlyList<WorthIt.DefendingArmy> AfterStrike(
            IReadOnlyList<WorthIt.DefendingArmy> opposition,
            IReadOnlyList<WorthIt.DefenderProfile> survivors, IReadOnlyList<int> sourceIndices)
        {
            opposition = opposition ?? Array.Empty<WorthIt.DefendingArmy>();
            survivors = survivors ?? Array.Empty<WorthIt.DefenderProfile>();
            var perArmy = new List<WorthIt.DefenderProfile>[opposition.Count];
            var armyOf = new List<int>();
            for (int a = 0; a < opposition.Count; a++)
            {
                perArmy[a] = new List<WorthIt.DefenderProfile>();
                int n = opposition[a].Units?.Count ?? 0;
                for (int k = 0; k < n; k++)
                    armyOf.Add(a);
            }
            for (int s = 0; s < survivors.Count; s++)
            {
                int source = sourceIndices != null && s < sourceIndices.Count ? sourceIndices[s] : s;
                if (source >= 0 && source < armyOf.Count)
                    perArmy[armyOf[source]].Add(survivors[s]);
            }
            var result = new List<WorthIt.DefendingArmy>();
            for (int a = 0; a < opposition.Count; a++)
                if (perArmy[a].Count > 0)
                    result.Add(opposition[a].With(perArmy[a], opposition[a].Commander,
                        opposition[a].DefenseBonusOverride, opposition[a].BuildingDefenseBonus));
            return result;
        }

        private static IReadOnlyList<int> SourceIndices(
            AviationCombatEstimator.AirStrikeEstimate estimate, int defenderCount) =>
            estimate.SurvivorSourceIndices
            ?? Enumerable.Range(0, Math.Min(defenderCount, estimate.ExpectedDefendersAfter.Count)).ToList();

        // The own base the wing lands at: nearest to the target, then by coordinates.
        internal static HexCoord? LandingBase(WorldSnapshot snap, HexCoord targetHex)
        {
            List<HexCoord> bases = (snap?.Self?.AirfieldHexes ?? snap?.Self?.BaseHexes ?? Array.Empty<HexCoord>())
                .Distinct().ToList();
            if (bases.Count == 0)
                return null;
            return bases.OrderBy(x => HexGridMath.Distance(x, targetHex))
                .ThenBy(x => x.Q).ThenBy(x => x.R).First();
        }

        // Own turns the wing needs to reach `target`: whole transitions of the real air route out
        // of this turn's remaining movement first, then a full turn's each. int.MaxValue when the
        // route cannot be flown.
        internal static int SortieEta(WorldSnapshot snap, ArmySnapshot wing, HexCoord target)
        {
            List<int> costs = AirLegCosts(snap, wing.Hex, target);
            return costs == null ? int.MaxValue
                : AviationRange.TurnsToFly(costs, Math.Max(0, wing.CurrentMovement), Math.Max(1, wing.MaxMovement));
        }

        // The requirements of a support sortie leg: the sortie launch (0 / 0 on a paid sortie, on
        // every turn of it), its distance and ETA.
        internal static MissionRequirements LegRequirements(ArmySnapshot wing, HexCoord destination,
            int etaTurns, float? launchAp = null, float? launchEnergy = null)
        {
            float activation = launchAp ?? wing?.PendingActivationApCost ?? 0f;
            float energy = launchEnergy ?? wing?.PendingActivationEnergyCost ?? 0f;
            return new MissionRequirements
            {
                RequiresArmy = true, RequiresHero = false, MoverKnown = wing != null,
                ApMinimum = activation, ApDesired = activation, ApMaximum = activation,
                EnergyMinimum = energy, EnergyDesired = energy, EnergyMaximum = energy,
                EstimatedDistance = wing == null ? 0 : HexGridMath.Distance(wing.Hex, destination),
                EtaTurns = Math.Max(1, etaTurns),
            };
        }

        // Is this wing still a valid air army flying a support (Strike) sortie right now?
        internal static bool SortieLive(PlayerSetupData player, int? wingArmyId, out bool wingValid)
        {
            ArmyData wing = wingArmyId.HasValue ? OwnWorld.Of(player).Army(wingArmyId.Value) : null;
            // A bound stored launch (an own airfield) is a valid source that has not taken off.
            wingValid = wing != null && (AviationRules.IsValidAirArmy(wing)
                || AviationRules.IsAirfield(wing) && wing.Owner == player);
            AirSortie sortie = wingValid ? AirSortieRegistry.ForArmy(player, wing) : null;
            // The task owns the wing only while it flies the strike series. Once execution turns
            // the sortie into Rebase (series over), generic aviation obligations own the return.
            return sortie != null && sortie.Kind == AirSortieKind.Strike;
        }

        // The wing already ended this turn over its target to strike again next turn (the
        // executor's HOLD): its support leg is not proposed again this turn.
        internal static bool HoldingThisTurn(PlayerSetupData player, int wingArmyId, int turn)
        {
            ArmyData wing = OwnWorld.Of(player).Army(wingArmyId);
            AirSortie sortie = wing != null ? AirSortieRegistry.ForArmy(player, wing) : null;
            return sortie != null && sortie.Kind == AirSortieKind.Strike && sortie.HeldTurn == turn;
        }

        // An airborne strike sortie is a physical landing obligation. When no task holds its wing
        // any more (GroundCombatLegs.HeldAirSupportArmyIds — the task retired, released the wing,
        // or its target ended), the same sortie is turned homebound to its landing base and
        // continued by AviationRebasePlanner.FindMandatoryContinuations (settled before card play).
        internal static void ReleaseOrphanStrikes(PlayerSetupData player, IEnumerable<MissionIntent> intents)
        {
            if (player == null)
                return;
            PurgeLanded(player);
            var held = new HashSet<int>((intents ?? Enumerable.Empty<MissionIntent>())
                .SelectMany(GroundCombatLegs.HeldAirSupportArmyIds));
            foreach (AirSortie sortie in AirSortieRegistry.For(player).ToList())
            {
                if (sortie == null || sortie.Kind != AirSortieKind.Strike || sortie.Army == null
                    || held.Contains(sortie.Army.Id))
                    continue;
                SendHome(player, sortie, "no longer held by a task");
            }
        }

        // A completed landing (AviationActions.LandInSlotOrder) puts the aircraft back into the
        // airfield and leaves an ordinary empty shell under the same army id. Every per-wing AI
        // flight record of such an army is closed here, so a later reuse of that shell starts a
        // fresh sortie instead of inheriting a finished one.
        internal static void PurgeLanded(PlayerSetupData player)
        {
            foreach (AirSortie sortie in AirSortieRegistry.For(player).ToList())
                if (sortie?.Army == null || !AviationRules.IsValidAirArmy(sortie.Army))
                    AirSortieRegistry.Remove(player, sortie);
            foreach (ArmyData army in OwnWorld.Of(player).Armies.ToList())
            {
                if (army == null || AviationRules.IsValidAirArmy(army)
                    || !ReconAirSortieRegistry.TryGet(player, army.Id, out _))
                    continue;
                ReconAirSortieRegistry.Retire(player, army.Id);
                ReconPatrolStateRegistry.Retire(player, army.Id, "air wing landed");
            }
        }

        // End-of-turn safety net: a support wing still over its target that could not safely end
        // another turn there (its strike leg was not run this turn, or ran out of options) is
        // turned home now. Returns the wings that still have movement to fly home this turn.
        internal static List<ArmyData> RecallUnsafeStrikes(PlayerSetupData player, HexMap map)
        {
            var recalled = new List<ArmyData>();
            if (player == null || map == null)
                return recalled;
            foreach (AirSortie sortie in AirSortieRegistry.For(player).ToList())
            {
                ArmyData wing = sortie?.Army;
                if (sortie == null || sortie.Kind != AirSortieKind.Strike || wing == null
                    || !AviationRules.IsValidAirArmy(wing)
                    || AviationRules.IsOwnedAirfieldAt(wing.Hex, player)
                    || AiAirSortiePlanner.CanEndTurnHereAndRecover(wing, map, player)
                    || (sortie.Outbound && !wing.Hex.Equals(sortie.TargetHex)
                        && AiAirSortiePlanner.CanEndTurnHereAndReachStrike(wing, sortie.TargetHex, map, player)))
                    continue;
                SendHome(player, sortie, "cannot safely end another turn over the target");
                if (wing.CurrentMovement > 0)
                    recalled.Add(wing);
            }
            return recalled;
        }

        internal static void SendHome(PlayerSetupData player, AirSortie sortie, string why)
        {
            sortie.Kind = AirSortieKind.Rebase;
            sortie.Outbound = false;
            sortie.TargetHex = sortie.LandingHex;
            // Keep StrikePolicy: recovery may strike before leaving, but must never replace
            // an exact Raid/Defence target or its survivor floor with Standard targeting.
            AiDebugLog.Write($"[AI][V2][AirSupport] wing #{sortie.Army?.Id} {why} - flies home to "
                + $"({sortie.LandingHex.Q},{sortie.LandingHex.R})");
        }

        // ---- provisioning -------------------------------------------------------------------

        // The wing itself: alive, ours, not claimed this pass, and either free of any sortie or
        // already flying this lane's strike series (its target may have moved — ActiveDefence).
        internal static bool TryResolveWing(PlayerSetupData player, ProvisioningSession session,
            int wingArmyId, string lane, out AirSupportWing resolved, out ProvisionFailure failure,
            int? defenceHandoffEnemyId = null)
        {
            resolved = default;
            failure = default;
            ArmyData wing = OwnWorld.Of(player).Army(wingArmyId);
            if (wing == null || !(AviationRules.IsValidAirArmy(wing) || AviationRules.IsAirfield(wing))
                || wing.Owner != player || wing.Members.Count == 0 || session.ClaimedArmyIds.Contains(wing.Id))
            {
                failure = ProvisionFailure.MoverContended($"{lane} support wing #{wingArmyId} unavailable");
                return false;
            }
            // A stored launch: the airfield stands for the wing until the leg forms it.
            if (AviationRules.IsAirfield(wing))
            {
                resolved = new AirSupportWing(wing, null, false);
                return true;
            }
            AirSortie active = AirSortieRegistry.ForArmy(player, wing);
            bool continuing = active != null && active.Kind == AirSortieKind.Strike;
            bool reconHandoff = active?.Kind == AirSortieKind.Recon && defenceHandoffEnemyId.HasValue
                && HasImmediateDefenceService(session.Snapshot, wing, defenceHandoffEnemyId);
            if (active != null && !continuing && !reconHandoff)
            {
                failure = ProvisionFailure.MoverContended($"wing #{wing.Id} is reserved by another sortie");
                return false;
            }
            resolved = new AirSupportWing(wing, active, continuing);
            return true;
        }

        // The rest of the sortie: a live recoverable route (start or keep striking at the target
        // and still land in endurance) and the launch AP/Energy fitting the funded envelope, the
        // turn's AP and the free Energy after reservations and earlier claims this pass. A paid
        // sortie costs 0 / 0. No future activation is reserved and no win gain is re-proved.
        internal static bool TryFinishWing(PlayerSetupData player, PlayerRoot root, AiTurnContext ctx,
            ProvisioningSession session, FundedEntry funded, AirSupportWing w, HexCoord targetHex,
            string lane, float eps, out HexCoord landing, out float ap, out float energy,
            out ProvisionFailure failure, out IReadOnlyList<int> storedAircraftIds)
        {
            ArmyData wing = w.Wing;
            failure = default;
            landing = default;
            ap = 0f;
            energy = 0f;
            storedAircraftIds = null;

            AirStrikePolicy targetPolicy = funded.Mission.Target is RaidMissionTarget raid
                ? AirStrikePolicy.RaidSupport(raid.Target.ArmyId)
                : funded.Mission.Target is ActiveDefenceMissionTarget defence
                    ? AirSupportPolicy(defence) : AirStrikePolicy.Standard;
            CombatAirSupportRequest? supportRequest = funded.Mission.Target is ActiveDefenceMissionTarget airTarget
                ? AirSupportRequest(airTarget, funded.Mission.Score.GetValueOrDefault(), targetHex) : (CombatAirSupportRequest?)null;
            if (w.Active?.Kind == AirSortieKind.Recon
                && (targetPolicy.Kind != AirStrikePolicyKind.DefenceSupport
                    || !HasImmediateDefenceService(session.Snapshot, wing, targetPolicy.ExactTargetArmyId)))
            {
                failure = ProvisionFailure.NoExecutableStep("Recon wing has no useful current-turn defence strike");
                return false;
            }
            if (TargetKnownEmpty(session.Snapshot, targetHex, targetPolicy))
            {
                failure = ProvisionFailure.TargetInvalidated("air support has no observed strike target");
                return false;
            }
            if (w.IsStored)
            {
                // The same aircraft the option was priced on; its launch is the claimed cost.
                List<UnitData> group = StoredSupportGroup(session.Snapshot, wing, targetHex, targetPolicy,
                    out CombatAirService service, supportRequest);
                if (group.Count == 0)
                {
                    failure = ProvisionFailure.NoExecutableStep(
                        $"airfield #{wing.Id} has no stored aircraft with a recoverable {lane} strike");
                    return false;
                }
                storedAircraftIds = group.Select(u => u.RuntimeId).ToList();
                landing = service.Landing;
                ap = service.Ap;
                energy = service.Energy;
                return FitsLaunchBudget(player, root, ctx, session, funded, wing, lane, eps, ap, energy,
                    out failure);
            }
            if (supportRequest?.IsStockPreparation == true
                && !ProjectService(session.Snapshot, player, ctx.Map, wing.Members, wing.Hex,
                    supportRequest.Value, wing).HasValue)
            {
                failure = ProvisionFailure.TargetInvalidated("preparation strike no longer has a useful missile service");
                return false;
            }
            Sortie? sameTurn = AiAirSortiePlanner.TryPlanSortie(wing, targetHex, ctx.Map, player, singleUseStrike: true);
            MultiTurnSortie? multi = sameTurn.HasValue ? null
                : AiAirSortiePlanner.TryPlanMultiTurnSortie(wing, targetHex, ctx.Map, player, singleUseStrike: true);
            if (!sameTurn.HasValue && !multi.HasValue)
            {
                failure = ProvisionFailure.NoExecutableStep(
                    $"wing #{wing.Id} has no recoverable route to the {lane} target");
                return false;
            }
            landing = sameTurn?.LandingHex ?? multi.Value.LandingHex;

            ap = wing.PendingActivationApCost;
            energy = wing.PendingActivationEnergyCost;
            return FitsLaunchBudget(player, root, ctx, session, funded, wing, lane, eps, ap, energy,
                out failure);
        }

        // The launch AP/Energy against the funded envelope, the turn's AP and the free Energy after
        // reservations and earlier claims this pass — one gate for a live wing and a stored launch.
        private static bool FitsLaunchBudget(PlayerSetupData player, PlayerRoot root, AiTurnContext ctx,
            ProvisioningSession session, FundedEntry funded, ArmyData wing, string lane, float eps,
            float ap, float energy, out ProvisionFailure failure)
        {
            failure = default;
            ResourceVector debit = TradeFunding.PricedVector(player, root, ctx,
                new ResourceVector(0f, 0f, energy, 0f, 0f));
            if (ap > funded.Tentative.Ap + eps || !funded.PhysicalDraw.CoversPhysical(debit, eps))
            {
                failure = ProvisionFailure.EnvelopeTooSmall(
                    new ProvisionRequirement(ap, new ResourceVector(0f, 0f, energy, 0f, 0f)),
                    $"{lane} support wing #{wing.Id} exceeds AP/Energy envelope");
                return false;
            }
            float turnApLeft = StrategicSpendability.SpendableAp(player, root, ctx) - session.ApClaimed;
            if (ap > turnApLeft + eps)
            {
                failure = ProvisionFailure.MoverContended(
                    $"turn AP exhausted: {lane} support wing #{wing.Id} needs {ap:0.##}, {turnApLeft:0.##} left");
                return false;
            }
            float energyLeft = ProvisioningManager.AirSpendableEnergyLeft(player, root, ctx, session, energy);
            if (energy > energyLeft + eps)
            {
                failure = ProvisionFailure.MoverContended(
                    $"spendable Energy exhausted: {lane} support wing #{wing.Id} needs {energy:0.##}, "
                    + $"{energyLeft:0.##} left after reservations and earlier claims this pass");
                return false;
            }
            return true;
        }
    }
}

