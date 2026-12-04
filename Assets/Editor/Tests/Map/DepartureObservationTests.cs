#if UNITY_INCLUDE_TESTS
using System.Linq;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Units;
using NUnit.Framework;

namespace Game.EditorTests
{
    // Who remembers an army that steps out of their sight (MapObservationSystem.CaptureDeparture), and what: the
    // witnesses before the step and the remembered endpoint after it. S14a moved the list into DepartureObservation.Compute: it
    // gives the same viewers and payloads.
    public sealed class DepartureObservationTests
    {
        private readonly HexCoord from = new HexCoord(0, 0), to = new HexCoord(1, 0), far = new HexCoord(6, 0);
        private PlayerSetupData human, otherHuman, ai, enemy;

        [SetUp] public void SetUp()
        {
            ArmyRegistry.Clear(); BuildingRegistry.Clear(); VisionSystem.Clear(); VisionSystem.Configure(null); StealthSystem.Clear();
            human = new PlayerSetupData { PlayerId = "h", IsHuman = true };
            otherHuman = new PlayerSetupData { PlayerId = "h2", IsHuman = true };
            ai = new PlayerSetupData { PlayerId = "ai" };
            enemy = new PlayerSetupData { PlayerId = "e" };
        }

        [TearDown] public void TearDown()
        {
            ArmyRegistry.Clear(); BuildingRegistry.Clear(); VisionSystem.Clear(); StealthSystem.Clear();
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

        // The step through the registry, with the extracted list computed first (it reads the army before the step).
        private System.Collections.Generic.List<DepartureSighting> Move(ArmyData mover, HexCoord destination)
        {
            var sightings = DepartureObservation.Compute(mover, mover.Hex, destination);
            ArmyRegistry.MoveArmy(mover, destination);
            return sightings;
        }

        private static string[] Viewers(System.Collections.Generic.List<DepartureSighting> sightings) =>
            sightings.Select(s => s.Viewer.PlayerId).ToArray();

        private static string[] Witnesses(ArmyData army, HexCoord at, params PlayerSetupData[] viewers) => viewers
            .Where(v => HumanVisualMemory.TryGetArmySighting(v, army.Id, out var s) && s.Hex.Equals(at))
            .Select(v => v.PlayerId).ToArray();

        [Test] public void EveryTrackedWitnessRemembersTheEndpoint()
        {
            Army(human, from); Army(otherHuman, from); Army(ai, from);
            ArmyData mover = Army(enemy, from);

            var sightings = Move(mover, to);

            Assert.That(Witnesses(mover, to, human, otherHuman, ai), Is.EquivalentTo(new[] { "h", "h2" }), "the AI is not tracked");
            Assert.That(Viewers(sightings), Is.EquivalentTo(new[] { "h", "h2" }));
            Assert.That(sightings.All(s => s.Payload.Hex.Equals(to) && s.Payload.Owner == enemy), Is.True);
            Assert.That(HumanVisualMemory.TryGetArmySighting(human, mover.Id, out var seen), Is.True);
            Assert.That(seen.Observed.Owner, Is.SameAs(enemy));
            Assert.That(seen.Observed.Members.Count, Is.EqualTo(1));
        }

        [Test] public void AWitnessThatSeesTheDestinationIsNotADeparture()
        {
            Army(human, from); Army(human, to);
            ArmyData mover = Army(enemy, from);

            var sightings = Move(mover, to);

            Assert.That(HumanVisualMemory.TryGetArmySighting(human, mover.Id, out var seen), Is.True);
            Assert.That(seen.Hex, Is.EqualTo(to), "observed live at the destination");
            Assert.That(sightings, Is.Empty);
        }

        [Test] public void AFullyHiddenMoverLeavesNoSighting()
        {
            Army(human, from);
            ArmyData mover = Army(enemy, from, true);

            var sightings = Move(mover, to);

            Assert.That(HumanVisualMemory.TryGetArmySighting(human, mover.Id, out _), Is.False);
            Assert.That(sightings, Is.Empty);
        }

        [Test] public void APartlyHiddenMoverIsRememberedWithItsVisibleMembersOnly()
        {
            Army(human, from);
            ArmyData mover = Army(enemy, from, true, false);

            var sightings = Move(mover, to);

            Assert.That(HumanVisualMemory.TryGetArmySighting(human, mover.Id, out var seen), Is.True);
            Assert.That(seen.Hex, Is.EqualTo(to));
            Assert.That(seen.Observed.Members.Count, Is.EqualTo(1));
            Assert.That(Viewers(sightings), Is.EqualTo(new[] { "h" }));
            Assert.That(sightings[0].Payload.Members.Count, Is.EqualTo(1));
        }

        [Test] public void NoWitnessesNoSighting()
        {
            Army(human, far);
            ArmyData mover = Army(enemy, from);

            var sightings = Move(mover, to);

            Assert.That(HumanVisualMemory.TryGetArmySighting(human, mover.Id, out _), Is.False);
            Assert.That(sightings, Is.Empty);
        }

        [Test] public void OwnArmyIsNeverItsOwnersDeparture()
        {
            Army(otherHuman, from);
            ArmyData mover = Army(human, from);

            var sightings = Move(mover, to);

            Assert.That(HumanVisualMemory.TryGetArmySighting(human, mover.Id, out _), Is.False);
            Assert.That(Witnesses(mover, to, otherHuman), Is.EqualTo(new[] { "h2" }));
            Assert.That(Viewers(sightings), Is.EqualTo(new[] { "h2" }));
        }
    }
}
#endif
