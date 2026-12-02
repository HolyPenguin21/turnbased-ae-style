#if UNITY_INCLUDE_TESTS
using Game.Core;
using Game.Map;
using Game.Saves;
using Game.Terrain;
using NUnit.Framework;
using UnityEditor;

namespace Game.EditorTests
{
    // S09: an online match seeds map generation from the host; one seed must give one map on every machine.
    public sealed class MapGenerationDeterminismTests
    {
        [TearDown] public void TearDown() => MapGenerationRandomSource.UseUnity();

        private static string Layout(GameConfig config, int seed)
        {
            MapGenerationRandomSource.UseSeed(seed);
            HexMapLayout layout = HexMapLayoutPlanner.Create(config.mapGeneration, (int)MapSize.Medium, Biome.Arid,
                MapGenerationRandomSource.Current);
            return MatchSaveJson.Serialize(layout);
        }

        [Test] public void SameSeedSameLayout()
        {
            var config = AssetDatabase.LoadAssetAtPath<GameConfig>("Assets/Config/GameConfig.asset");
            Assert.That(config, Is.Not.Null);
            string first = Layout(config, 7);
            Assert.That(Layout(config, 7), Is.EqualTo(first));
            Assert.That(Layout(config, 8), Is.Not.EqualTo(first));
        }

        [Test] public void ClearMatchReturnsToUnitysStream()
        {
            IMapGenerationRandom unity = MapGenerationRandomSource.Current;
            MapGenerationRandomSource.UseSeed(1);
            Assert.That(MapGenerationRandomSource.Current, Is.Not.SameAs(unity));
            GameSession.ClearMatch();
            Assert.That(MapGenerationRandomSource.Current, Is.SameAs(unity));
        }
    }
}
#endif
