using System;
using System.Collections.Generic;
using System.Linq;
using Game.Combat;
using Game.Cards;
using Game.Map;
using Game.Units;
using UnityEngine;

namespace Game.Ai.V2
{
    // ===========================================================================================
    //  HERO OPERATIONAL-ROLE EVALUATOR  (Strategy V2 — spec §8)
    // ===========================================================================================
    //  ONE place that answers "is this hero better used commanding a field force, or kept for
    //  base / research / production support?". Reads ONLY canonical data already on the unit —
    //  CommandRating, Attack/Defense/HitPoints/Initiative, Luck, MoveMax, and the granted
    //  Researcher / Assembler / ApBonus support abilities. Never a card or display name.
    //
    //  The result is a PREFERENCE, not a prohibition: RaidAssembly / Housekeeping fall back to a
    //  SupportOperator rather than deadlock when it is the only usable hero.
    // ===========================================================================================
    // 2026-11-25 (owner) — the former CombatLeader tier is removed: heroes carry no combat power and
    // move at most 3, so (CR + 0.6 x power) x move/5 never reached its floor (the best authored
    // hero scores 4.8 against 7). Among the field heroes the commander evaluation's leadership
    // score (CR and pace) decides.
    public enum HeroOperationalRole
    {
        Flexible,         // a field hero: acceptable for either use
        SupportOperator,  // production/research/base utility clearly outweighs combat leadership
    }

    public static class HeroRoleEvaluator
    {
        // Combat-leadership merit from canonical hero data: CommandRating (leadership capacity)
        // plus the hero's own AiPower contribution (HitPoints / Initiative / Luck —
        // heroes carry no Attack/Defense). Higher = better field commander.
        public static float CombatLeadershipScore(UnitData hero) =>
            hero == null || !hero.IsHero ? 0f
                : LeadershipScore(AiPower.ToPowerUnit(hero).BasePower, hero.CommandRating, hero.MoveMax);

        // The same merit for a hero that is still a card (hand / deck).
        public static float CombatLeadershipScore(CardDefinition hero) =>
            !IsHeroCard(hero) ? 0f
                : LeadershipScore(AiPower.ToPowerUnit(hero).BasePower, hero.commandRating, hero.moveMax);

        private static float LeadershipScore(float ownContribution, int commandRating, int moveMax)
        {
            float staticLeadership = commandRating * AiConfigV2.heroRoleCommandWeight
                 + ownContribution * AiConfigV2.heroRoleCombatContributionWeight;
            // A commander only contributes this leadership to a field force it can keep pace with.
            // Reuse the canonical MobileCombat movement line instead of inventing another cutoff:
            // MoveMax 2 is materially worse than 5, while faster heroes receive no extra inflation.
            float mobility = Mathf.Clamp01(
                (float)Mathf.Max(0, moveMax) / Mathf.Max(1, AiConfigV2.mobileCombatMoveMax));
            return staticLeadership * mobility;
        }

        // A "home" hero: either a canonical production/research vocation granted by the hero's own
        // abilities, an AP-generating vocation (ApBonus — a hero built to boost the owner's turn,
        // not to travel), or simply too slow to keep pace with a field force at all
        // (homeHeroMoveMaxThreshold). The MoveMax floor applies regardless of ability tags — a
        // slow hero with no support abilities is still a home hero by design.
        public static bool HasSupportVocation(UnitData hero) =>
            hero != null && hero.IsHero && SupportVocation(hero.HasAbility, hero.MoveMax);

        public static bool HasSupportVocation(CardDefinition hero) =>
            IsHeroCard(hero) && SupportVocation(
                a => hero.grantedAbilities != null && hero.grantedAbilities.Contains(a), hero.moveMax);

        // 2026-11-20 (owner, match Halden vs Orlan P6) — THE "home hero": a Support type-tagged hero
        // (AiArmyRoles.IsGarrisonHero) or one with a support vocation. It stays at its Base /
        // facility and never commands a strike fist or a combat formation (owner 2026-11-19, fist
        // muster: "Support heroes never fist commanders"). One answer for the muster
        // (FistMusterObjectiveEvaluator), the preparation's commander pick
        // (GroundCombatDonorPolicy.PickAttachableHero, LoneHeroHostAt), the combat-body match
        // (MaterializationChainMatching) and the Development walk (AiArmyRoles.IsDetachedFieldDelivery).
        public static bool IsHomeHero(UnitData hero) =>
            hero != null && hero.IsHero && (AiArmyRoles.IsGarrisonHero(hero) || HasSupportVocation(hero));

        public static bool IsHomeHero(CardDefinition hero) =>
            IsHeroCard(hero) && (hero.unitTypeTags?.Contains(UnitTypeTag.Support) == true
                || HasSupportVocation(hero));

        internal static bool SupportVocation(Func<string, bool> hasAbility, int moveMax) =>
            hasAbility(UnitAbilities.Researcher) || hasAbility(UnitAbilities.Assembler)
            || hasAbility(UnitAbilities.ApBonus)
            || moveMax <= AiConfigV2.homeHeroMoveMaxThreshold;

        public static HeroOperationalRole Classify(UnitData hero) =>
            hero == null || !hero.IsHero ? HeroOperationalRole.Flexible
                : ClassifyCore(HasSupportVocation(hero), CombatLeadershipScore(hero));

        public static HeroOperationalRole Classify(CardDefinition hero) =>
            !IsHeroCard(hero) ? HeroOperationalRole.Flexible
                : ClassifyCore(HasSupportVocation(hero), CombatLeadershipScore(hero));

        private static HeroOperationalRole ClassifyCore(bool support, float combat)
        {
            if (support)
                return combat < AiConfigV2.heroRoleFlexibleCombatFloor
                    ? HeroOperationalRole.SupportOperator
                    : HeroOperationalRole.Flexible;

            return HeroOperationalRole.Flexible;
        }

        // Preference rank for leading a FIELD force: Flexible (1) > SupportOperator (0).
        public static int FieldCommandPreference(UnitData hero)
        {
            return RolePreference(Classify(hero));
        }

        private static bool IsHeroCard(CardDefinition def) =>
            def != null && def.cardType == CardType.Hero;

        // ---- THE commander evaluation (strike force step 2) -------------------------------------
        //
        // "Which hero should lead THIS formation" has one answer for every caller — same-hex
        // assembly (GroundCombatDonorPolicy), Housekeeping's commander reorder and bench pick, the
        // strike-force planner. A hero never fights; it decides how many bodies fit (CommandRating)
        // and adds its initiative and Luck to every battle (WorthIt.SideCommander). So the hero is
        // judged by the fight its formation would have:
        //   1. win chance of the best bodies that fit under it against the opposition
        //      (differences within one Monte-Carlo trial are a tie);
        //   2. body slots — capacity is the lasting value when the fight does not separate them
        //      (no known opposition, or a win either way);
        //   3. the static field-command signals: role, combat leadership, CommandRating, Luck;
        //   4. a caller-supplied stable key.

        // What one hero would make of a formation.
        public readonly struct CommandProjection
        {
            public readonly float WinChance;
            public readonly int BodySlots;
            // The bodies that fill those slots — the roster the win chance was judged on.
            public readonly IReadOnlyList<WorthIt.DefenderProfile> Roster;
            public readonly WorthIt.SideCommander Commander;

            public CommandProjection(float winChance, int bodySlots,
                IReadOnlyList<WorthIt.DefenderProfile> roster, WorthIt.SideCommander commander = default)
            {
                Commander = commander;
                WinChance = winChance;
                BodySlots = bodySlots;
                Roster = roster ?? Array.Empty<WorthIt.DefenderProfile>();
            }
        }

        // `bodies` — the fighting bodies the formation can field (the best ones fill the slots);
        // `otherHeroes` — heroes besides the commander that also sit in the army and take slots;
        // `opposition` — the fight to judge against (empty: no known fight, win 1).
        public static CommandProjection ProjectCommand(int commandRating, int otherHeroes,
            WorthIt.SideCommander commander, IEnumerable<WorthIt.DefenderProfile> bodies,
            IReadOnlyList<WorthIt.DefendingArmy> opposition, float defenderHexDefenseBonus)
        {
            int slots = Math.Max(0, commandRating - 1 - Math.Max(0, otherHeroes));
            List<WorthIt.DefenderProfile> roster = (bodies ?? Array.Empty<WorthIt.DefenderProfile>())
                .Where(p => p.IsGroundCombatant)
                .OrderByDescending(p => AiPower.SkilledCombatValue(p))
                .Take(slots)
                .ToList();
            float win = opposition == null || opposition.Count == 0
                ? 1f
                : WorthIt.EstimateHexControl(roster, commander, opposition, defenderHexDefenseBonus).WinChance;
            return new CommandProjection(win, slots, roster, commander);
        }

        // The best LEGAL commander among a live army's heroes for a known fight (null: no hero).
        // Legal = the army's whole roster still fits under that hero's Command, exactly the
        // rule Housekeeping's reorder keeps; on a full tie of every CompareCandidates key the
        // current commander stays (stable key 0). `prospectiveBodies` — bodies the formation is
        // about to receive (a gather's pool): each hero is judged on the best that fit under it.
        // Used by the cross-hex gather projection and by the assault transaction, which promotes
        // it (ArmyData.TryReorderCommander, zero AP) before the march.
        public static UnitData BestCommanderFor(IReadOnlyList<UnitData> members, bool isGarrison,
            IReadOnlyList<WorthIt.DefendingArmy> opposition, float defenderHexDefenseBonus,
            IEnumerable<WorthIt.DefenderProfile> prospectiveBodies = null, bool preferRapid = false)
        {
            if (members == null)
                return null;
            List<UnitData> heroes = members.Where(u => u != null && u.IsHero && !u.IsPrisoner).ToList();
            if (heroes.Count == 0)
                return null;
            UnitData current = ArmyData.CommanderOf(members);
            List<WorthIt.DefenderProfile> bodies = members
                .Where(u => u != null && AiArmyRoles.IsGroundBattleBody(u))
                .Select(WorthIt.FromLiveUnit)
                .Concat(prospectiveBodies ?? Enumerable.Empty<WorthIt.DefenderProfile>())
                .ToList();
            List<UnitData> legal = heroes
                .Where(h => ArmyData.ComputeCapacity(
                    new[] { h }.Concat(members.Where(u => u != h)), isGarrison) >= members.Count)
                .ToList();
            if (legal.Count == 0)
                return current;
            // Each candidate leads the whole roster: the other heroes stay and their Heal/Drill act
            // under any commander, so they are part of every candidate's fight, not only their own.
            return legal
                .Select(h => (hero: h, candidate: Candidate(h, ProjectCommand(h.CommandRating,
                    heroes.Count - 1, WorthIt.SideCommander.Of(new[] { h }.Concat(members.Where(u => u != h))),
                    bodies, opposition,
                    defenderHexDefenseBonus), h == current ? 0 : 1 + legal.IndexOf(h), preferRapid)))
                .OrderBy(x => x.candidate, Comparer<CommandCandidate>.Create(CompareCandidates))
                .First().hero;
        }

        // The fight a commander is judged against when no concrete target is in hand: the
        // strongest enemy field army (none known: no fight, and capacity / role decide).
        // Housekeeping (per group benchmarks) and Phase B's hero-card value both read this.
        public static bool IsCommandBenchmark(ArmySnapshot enemy) =>
            enemy != null && enemy.Owner != null && !enemy.Owner.IsNeutral
            && !enemy.IsGarrison && !enemy.IsPrison && !enemy.IsAir
            && enemy.Members != null && enemy.Members.Count > 0;

        public static IReadOnlyList<WorthIt.DefendingArmy> CommandContext(
            IEnumerable<(int ArmyId, IReadOnlyList<WorthIt.DefenderProfile> Members, WorthIt.SideCommander Commander)> threats)
        {
            var strongest = (threats ?? Enumerable.Empty<(int, IReadOnlyList<WorthIt.DefenderProfile>, WorthIt.SideCommander)>())
                .Where(t => t.Members != null && t.Members.Count > 0)
                .OrderByDescending(t => AiPower.EffectiveArmyPowerFromProfiles(t.Members))
                .ThenBy(t => t.ArmyId)
                .FirstOrDefault();
            return strongest.Members == null
                ? Array.Empty<WorthIt.DefendingArmy>()
                : new[] { new WorthIt.DefendingArmy(strongest.Members, strongest.Commander) };
        }

        public static IReadOnlyList<WorthIt.DefendingArmy> CommandContext(WorldSnapshot snap) =>
            CommandContext((snap?.TrueWorld?.EnemyArmies ?? (IReadOnlyList<ArmySnapshot>)Array.Empty<ArmySnapshot>())
                .Where(IsCommandBenchmark)
                .Select(a => (a.ArmyId, a.Members, a.Commander)));

        // The static, fight-independent side of one commander option, whatever form the hero is
        // in — on the map or still a card. Built once (WorldAnalysis.BuildSelf) and projected
        // against each fight by the caller.
        public readonly struct HeroProfile
        {
            public readonly int CommandRating;
            public readonly WorthIt.SideCommander Commander;
            public readonly int RolePreference;
            public readonly float Leadership;
            public readonly int StableKey;

            public HeroProfile(int commandRating, WorthIt.SideCommander commander, int rolePreference,
                float leadership, int stableKey)
            {
                CommandRating = commandRating;
                Commander = commander;
                RolePreference = rolePreference;
                Leadership = leadership;
                StableKey = stableKey;
            }
        }

        public static HeroProfile Profile(UnitData hero, int stableKey) =>
            new HeroProfile(hero?.CommandRating ?? 0, WorthIt.SideCommander.Of(hero),
                FieldCommandPreference(hero), CombatLeadershipScore(hero), stableKey);

        public static HeroProfile Profile(CardDefinition hero, int stableKey) =>
            new HeroProfile(hero?.commandRating ?? 0, WorthIt.SideCommander.Of(hero),
                RolePreference(Classify(hero)), CombatLeadershipScore(hero), stableKey);

        // One commander candidate, whatever form the caller holds the hero in.
        public readonly struct CommandCandidate
        {
            public readonly CommandProjection Projection;
            public readonly int RolePreference;
            public readonly float Leadership;
            public readonly int CommandRating;
            public readonly int Luck;
            public readonly int StableKey;
            // 1 for a Rapid Reaction hero that is not a support operator, when the caller asked for
            // it (Raid / Active Defence: a Rapid commander costs no activation AP every turn).
            public readonly int RapidPreference;

            public CommandCandidate(CommandProjection projection, int rolePreference, float leadership,
                int commandRating, int luck, int stableKey, int rapidPreference = 0)
            {
                Projection = projection;
                RolePreference = rolePreference;
                Leadership = leadership;
                CommandRating = commandRating;
                Luck = luck;
                StableKey = stableKey;
                RapidPreference = rapidPreference;
            }
        }

        public static CommandCandidate Candidate(UnitData hero, CommandProjection projection, int stableKey,
            bool preferRapid = false)
        {
            CommandCandidate c = Candidate(Profile(hero, stableKey), projection);
            int rapid = preferRapid && hero != null && hero.HasAbility(UnitAbilities.RapidReaction)
                && Classify(hero) != HeroOperationalRole.SupportOperator ? 1 : 0;
            return rapid == 0 ? c : new CommandCandidate(c.Projection, c.RolePreference, c.Leadership,
                c.CommandRating, c.Luck, c.StableKey, rapid);
        }

        public static CommandCandidate Candidate(HeroProfile hero, CommandProjection projection) =>
            new CommandCandidate(projection, hero.RolePreference, hero.Leadership,
                hero.CommandRating, hero.Commander.LuckCurrent, hero.StableKey);

        public static int RolePreference(HeroOperationalRole role) =>
            role == HeroOperationalRole.Flexible ? 1 : 0;

        // Differences smaller than one Monte-Carlo trial (1/25) are noise, not a better commander.
        private const float CommandWinEpsilon = 0.05f;

        // Best commander first.
        public static int CompareCandidates(CommandCandidate a, CommandCandidate b)
        {
            float dw = b.Projection.WinChance - a.Projection.WinChance;
            if (Math.Abs(dw) >= CommandWinEpsilon) return dw > 0f ? 1 : -1;
            int c = b.Projection.BodySlots.CompareTo(a.Projection.BodySlots);
            if (c != 0) return c;
            // Project owner, 2026-10-02 (Raid / Active Defence): Rapid > ordinary > Support. After
            // the fight and the capacity, a Rapid commander (free activation) outranks the rest.
            c = b.RapidPreference.CompareTo(a.RapidPreference);
            if (c != 0) return c;
            c = b.RolePreference.CompareTo(a.RolePreference);
            if (c != 0) return c;
            c = b.Leadership.CompareTo(a.Leadership);
            if (c != 0) return c;
            c = b.CommandRating.CompareTo(a.CommandRating);
            if (c != 0) return c;
            c = b.Luck.CompareTo(a.Luck);
            if (c != 0) return c;
            return a.StableKey.CompareTo(b.StableKey);
        }

        // 2026-11-25 (owner, housekeeping stand A23: "if the army does not gather 7 fighters, the
        // hero with the active skill is the better commander") — the same order, but command
        // capacity counts only up to the bodies the formation actually has to seat
        // (`neededBodySlots`): beyond that a bigger Command seats nobody, and the commander's own
        // battle stats — Luck, then initiative — decide before leadership and raw CommandRating.
        public static int CompareCandidates(CommandCandidate a, CommandCandidate b, int neededBodySlots)
        {
            float dw = b.Projection.WinChance - a.Projection.WinChance;
            if (Math.Abs(dw) >= CommandWinEpsilon) return dw > 0f ? 1 : -1;
            int need = Math.Max(0, neededBodySlots);
            int c = Math.Min(b.Projection.BodySlots, need).CompareTo(Math.Min(a.Projection.BodySlots, need));
            if (c != 0) return c;
            c = b.RapidPreference.CompareTo(a.RapidPreference);
            if (c != 0) return c;
            c = b.RolePreference.CompareTo(a.RolePreference);
            if (c != 0) return c;
            c = b.Luck.CompareTo(a.Luck);
            if (c != 0) return c;
            c = b.Projection.Commander.Initiative.CompareTo(a.Projection.Commander.Initiative);
            if (c != 0) return c;
            return CompareCandidates(a, b);
        }
    }
}
