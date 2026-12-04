#if UNITY_INCLUDE_TESTS
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Units;

namespace Game.EditorTests
{
    // A map world of registries without a scene, for visibility/observation tests: vision radius 0 (VisionSystem.Configure
    // with no rules), so a player sees exactly the hexes its armies stand on.
    internal static class ArmyTestKit
    {
        public static void ResetWorld()
        {
            ArmyRegistry.Clear(); BuildingRegistry.Clear(); VisionSystem.Clear(); VisionSystem.Configure(null); StealthSystem.Clear();
        }

        // A registered army of one unit per entry of `hiddenMembers` (true: in stealth); one visible unit when none given.
        public static ArmyData Army(PlayerSetupData owner, HexCoord at, params bool[] hiddenMembers)
        {
            var army = new ArmyData { Owner = owner, Hex = at };
            if (hiddenMembers.Length == 0) hiddenMembers = new[] { false };
            foreach (bool hidden in hiddenMembers)
                army.Members.Add(new UnitData { Name = "before", Owner = owner, MoveCurrent = 4, MoveMax = 5, HitPointsCurrent = 3, IsHidden = hidden });
            ArmyRegistry.Register(army);
            return army;
        }
    }
}
#endif
