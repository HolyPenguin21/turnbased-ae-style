#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Units;
using NUnit.Framework;

namespace Game.EditorTests
{
    // The map's live-army decision (HexSelectionController.VisibleForLayout) for the current viewer is the one rule
    // ArmyVisibility.CanSee states for any viewer (S14a): the table below holds the map's decision, and CanSee gives the
    // same answer for the same viewer.
    public sealed class ArmyVisibilityParityTests
    {
        private static readonly MethodInfo Layout = typeof(HexSelectionController).GetMethod("VisibleForLayout",
            BindingFlags.Static | BindingFlags.NonPublic);
        private readonly HexCoord seen = new HexCoord(0, 0), fog = new HexCoord(5, 0);
        private PlayerSetupData viewer, enemy, neutral;
        private bool previousDebugReveal;

        [SetUp] public void SetUp()
        {
            ArmyRegistry.Clear(); BuildingRegistry.Clear(); VisionSystem.Clear(); VisionSystem.Configure(null); StealthSystem.Clear();
            previousDebugReveal = VisionSystem.DebugRevealAll;
            VisionSystem.DebugRevealAll = false;
            viewer = new PlayerSetupData { PlayerId = "v", IsHuman = true };
            enemy = new PlayerSetupData { PlayerId = "e" };
            neutral = new PlayerSetupData { PlayerId = "n", IsNeutral = true };
            Army(viewer, seen);
            VisionSystem.CurrentViewer = viewer;
        }

        [TearDown] public void TearDown()
        {
            ArmyRegistry.Clear(); BuildingRegistry.Clear(); VisionSystem.Clear(); StealthSystem.Clear();
            VisionSystem.DebugRevealAll = previousDebugReveal;
        }

        private static ArmyData Army(PlayerSetupData owner, HexCoord at, params bool[] hiddenMembers)
        {
            var army = new ArmyData { Owner = owner, Hex = at };
            if (hiddenMembers.Length == 0) hiddenMembers = new[] { false };
            foreach (bool hidden in hiddenMembers)
                army.Members.Add(new UnitData { Owner = owner, HitPointsCurrent = 3, MoveCurrent = 2, MoveMax = 2, IsHidden = hidden });
            ArmyRegistry.Register(army);
            return army;
        }

        private static bool MapShows(ArmyData army) =>
            ((List<ArmyData>)Layout.Invoke(null, new object[] { new List<ArmyData> { army }, army.Hex })).Contains(army);

        private static IEnumerable<TestCaseData> Cases()
        {
            yield return new TestCaseData("own", false, new bool[0], true).SetName("OwnArmyInFogIsSeen");
            yield return new TestCaseData("enemy", true, new bool[0], true).SetName("EnemyOnVisibleHexIsSeen");
            yield return new TestCaseData("enemy", false, new bool[0], false).SetName("EnemyInFogIsNotSeen");
            yield return new TestCaseData("enemy", true, new[] { true, true }, false).SetName("FullyHiddenEnemyIsNotSeen");
            yield return new TestCaseData("enemy", true, new[] { true, false }, true).SetName("PartlyHiddenEnemyIsSeen");
            yield return new TestCaseData("neutral", true, new bool[0], true).SetName("NeutralOnVisibleHexIsSeen");
            yield return new TestCaseData("neutral", false, new bool[0], false).SetName("NeutralInFogIsNotSeen");
        }

        [TestCaseSource(nameof(Cases))]
        public void MapDecisionTable(string owner, bool onVisibleHex, bool[] hidden, bool expected)
        {
            PlayerSetupData who = owner == "own" ? viewer : owner == "enemy" ? enemy : neutral;
            Assert.That(VisionSystem.IsVisible(viewer, seen), Is.True);
            Assert.That(VisionSystem.IsVisible(viewer, fog), Is.False);
            ArmyData army = Army(who, onVisibleHex ? seen : fog, hidden);

            Assert.That(MapShows(army), Is.EqualTo(expected), "the map's decision");
            Assert.That(ArmyVisibility.CanSee(viewer, army, army.Hex), Is.EqualTo(expected), "the extracted rule");
            Assert.That(ArmyVisibility.CanSee(who == viewer ? enemy : viewer, army, army.Hex),
                Is.EqualTo(who != viewer && expected), "another viewer has no sight here except of their own army");
        }

        // The presentation-only reveals stay in the map: no current viewer / the finished-match map show every army.
        [Test] public void PresentationRevealsStayInTheMap()
        {
            ArmyData army = Army(enemy, fog, true);
            VisionSystem.ShowFinishedMatch = true;
            Assert.That(MapShows(army), Is.True);
            VisionSystem.ShowFinishedMatch = false;
            VisionSystem.CurrentViewer = null;
            Assert.That(MapShows(army), Is.True);
            Assert.That(ArmyVisibility.CanSee(viewer, army, fog), Is.False);
        }

        // The debug reveal opens every hex of the local map; stealth still applies.
        [Test] public void DebugRevealOpensHexesOfTheLocalMapOnly()
        {
            ArmyData open = Army(enemy, fog);
            ArmyData stealthy = Army(enemy, fog, true);
            VisionSystem.DebugRevealAll = true;
            Assert.That(MapShows(open), Is.True);
            Assert.That(MapShows(stealthy), Is.False);
            Assert.That(ArmyVisibility.CanSee(viewer, open, fog), Is.False, "a viewer's own fog, not the local reveal");
        }
    }
}
#endif
