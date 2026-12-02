#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.HexGrid;
using Game.Map;
using Game.Setup;
using Game.Terrain;
using NUnit.Framework;
using UnityEngine;

namespace Game.EditorTests
{
    // MP-D12 (S09): the Library event (grantsRandomCollectionCard) is never placed online; offline plans are unchanged.
    public sealed class OnlineEventPlanTests
    {
        private GameObject _object;
        private HexMap _map;
        private EventCatalog _events;

        [SetUp] public void SetUp()
        {
            _object = new GameObject("OnlineEventPlanTests");
            _map = _object.AddComponent<HexMap>();
            var data = HexGridMath.HexesInRange(new HexCoord(0, 0), 5)
                .ToDictionary(h => h, h => new TerrainTypeEntry { moveCost = 1 });
            _map.SetData(5, 1f, data);
            _map.SetTerrainAt(new HexCoord(1, 1), new TerrainTypeEntry { terrainName = HexMap.CityRuinsTerrainName });
            _events = ScriptableObject.CreateInstance<EventCatalog>();
            _events.events.Add(new EventDefinition { authoredKey = "library", grantsRandomCollectionCard = true });
            for (int i = 0; i < 8; i++) _events.events.Add(new EventDefinition { authoredKey = "event" + i });
            _events.events.Add(null);   // an empty catalog row: the offline pool always carried it
            _events.events.Add(new EventDefinition { authoredKey = "post", grantsBase = true });
        }

        [TearDown] public void TearDown()
        {
            Object.DestroyImmediate(_events);
            Object.DestroyImmediate(_object);
        }

        private static readonly HexCoord[] Citadels = { new HexCoord(-5, 0), new HexCoord(5, 0) };
        private static readonly HexCoord[] Armies = { new HexCoord(0, -3), new HexCoord(-2, 3) };

        private List<string> Plan(int seed, bool includeCollectionRewardEvents = true)
        {
            var plan = MatchMapContentPlanner.PlanEvents(_map, Citadels, new[] { new HexCoord(1, 1) }, _events, null,
                h => Armies.Contains(h), h => h.Equals(new HexCoord(0, 0)), new TestRandom(seed),
                includeCollectionRewardEvents);
            return plan.Select(e => e.Definition.authoredKey + "@" + e.Hex.Q + "," + e.Hex.R).ToList();
        }

        // Recorded in Unity on the code before the change (S09 step 4, base 1eeb2c62): the offline plan stays exactly this.
        [Test] public void OfflinePlanUnchanged()
        {
            Assert.That(string.Join(" ", Plan(1)), Is.EqualTo("library@0,-3 event7@-2,3 event5@1,1 event3@-2,-3 "
                + "event2@2,-3 post@2,3 event0@3,-2 event6@5,-3 event1@-5,5 event4@-4,2"));
            Assert.That(string.Join(" ", Plan(2)), Is.EqualTo("library@0,-3 post@1,1 event0@-2,-3 event3@2,3 "
                + "event7@-3,2 event4@3,-2 event2@-5,5 event1@-4,-1 event5@-1,1 event6@-1,3"));
            Assert.That(string.Join(" ", Plan(3)), Is.EqualTo("library@1,1 event1@-2,3 event6@4,-1 event2@-4,2 "
                + "event3@3,1 post@2,-2 event4@-1,4 event5@-3,0 event7@0,5 event0@0,-4"));
        }

        [Test] public void NoLibraryOnline()
        {
            for (int seed = 1; seed <= 20; seed++)
            {
                var online = MatchMapContentPlanner.PlanEvents(_map, Citadels, new[] { new HexCoord(1, 1) }, _events, null,
                    h => Armies.Contains(h), h => h.Equals(new HexCoord(0, 0)), new TestRandom(seed),
                    includeCollectionRewardEvents: false);
                Assert.That(online, Is.Not.Empty, "seed " + seed);
                Assert.That(online.Any(e => e.Definition.grantsRandomCollectionCard), Is.False, "seed " + seed);
                Assert.That(Plan(seed).Any(entry => entry.StartsWith("library@")), Is.True, "offline keeps it, seed " + seed);
            }
        }

        // The same stream as SeededMapGenerationRandom, kept local so the recorded plan does not depend on it.
        private sealed class TestRandom : IMapGenerationRandom
        {
            private readonly System.Random random;
            internal TestRandom(int seed) => random = new System.Random(seed);
            public int Range(int minimum, int maximum) => maximum <= minimum ? minimum : random.Next(minimum, maximum);
            public float Range(float minimum, float maximum) => minimum + (float)random.NextDouble() * (maximum - minimum);
            public float Value => (float)random.NextDouble();
        }
    }
}
#endif
