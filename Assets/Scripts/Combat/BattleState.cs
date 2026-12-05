using System.Collections.Generic;
using Game.HexGrid;
using Game.Map;
using Game.Units;

namespace Game.Combat
{
    // Authoritative mutable state for one tactical ground encounter. UI owns presentation only;
    // BattleEngine owns mutations/round progression against this object.
    public sealed class BattleState
    {
        public HexCoord BattleHex { get; }
        public ArmyData Attacker { get; }
        public ArmyData Defender { get; }
        public BattleGrid Grid { get; }
        public int BattleSeed { get; }
        // One encounter snapshot shared by damage, tactical AI and defence presentation.
        public int DefenderBuildingDefenseBonus { get; }
        // Scarce tactical cards are in play (TacticBattleContext.IsCritical, decided by the caller when
        // the encounter is committed); every challenge of this battle opens with it.
        public bool TacticsCritical { get; }

        internal BattleEngine Engine;
        internal AbilityMagnitudes EncounterMagnitudes = AbilityMagnitudes.Default;
        internal bool FinalizationApplied, Acknowledged;
        internal BattleEncounterFinalization Finalization;
        // Who fought (filled when the tactical battle starts, BattleEngine's constructor); the
        // survivors are credited once, at finalization (BattleEngine.ApplyEncounterResult).
        internal readonly CombatEngagement Combatants = new CombatEngagement();
        public int Round { get; internal set; } = 1;
        private List<UnitData> _turnOrder = new List<UnitData>();
        public IReadOnlyList<UnitData> TurnOrder => _turnOrder.AsReadOnly();
        internal List<UnitData> MutableTurnOrder { get => _turnOrder; set => _turnOrder = value ?? new List<UnitData>(); }
        public int TurnIndex { get; internal set; }
        public ArmyData RetreatingArmy { get; internal set; }

        public BattleState(HexCoord battleHex, ArmyData attacker, ArmyData defender, BattleGrid grid, int battleSeed,
            bool tacticsCritical = false)
        {
            TacticsCritical = tacticsCritical;
            BattleHex = battleHex;
            Attacker = attacker;
            Defender = defender;
            Grid = grid;
            BattleSeed = battleSeed;
            DefenderBuildingDefenseBonus = DisruptionRules.BuildingDefenseAtEncounterStart(
                battleHex, defender, attacker);
            BattleEncounterCoordinator.RegisterEncounter(this);
        }

        public ArmyData OwningArmy(UnitData unit)
        {
            if (unit == null)
                return null;
            if (Attacker != null && Attacker.Members.Contains(unit))
                return Attacker;
            if (Defender != null && Defender.Members.Contains(unit))
                return Defender;
            return null;
        }

        // The encounter's seed: the battle hex and both armies' ids (the same pair on the same hex
        // replays the same battle).
        public static int SeedFor(HexCoord battleHex, ArmyData attacker, ArmyData defender)
        {
            unchecked
            {
                int seed = 17;
                seed = seed * 31 + battleHex.Q;
                seed = seed * 31 + battleHex.R;
                seed = seed * 31 + (attacker?.Id ?? 0);
                seed = seed * 31 + (defender?.Id ?? 0);
                return seed;
            }
        }

        // A member of either side by UnitData.RuntimeId (null: not in this battle any more).
        public UnitData FindUnit(int runtimeId)
        {
            foreach (ArmyData army in new[] { Attacker, Defender })
                if (army != null)
                    foreach (UnitData unit in army.Members)
                        if (unit != null && unit.RuntimeId == runtimeId) return unit;
            return null;
        }

        public ArmyData OpposingArmy(ArmyData army) =>
            army == Attacker ? Defender : army == Defender ? Attacker : null;
    }
}
