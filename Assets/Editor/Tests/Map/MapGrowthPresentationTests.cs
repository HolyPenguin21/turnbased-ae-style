#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Cards;
using Game.Core;
using Game.Economy;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Terrain;
using NUnit.Framework;
using UnityEngine;

namespace Game.EditorTests
{
    public sealed class MapGrowthPresentationTests
    {
        [Test]
        public void FogReusesThePropAndRazingRemovesItsCableFromTheHierarchy()
        {
            VisionSystem.Clear();
            BuildingRegistry.Clear();
            VisionSystem.DebugRevealAll = false;
            var root = new GameObject("growth test");
            var config = ScriptableObject.CreateInstance<GameConfig>();
            var texture = new Texture2D(4, 4);
            Sprite sprite = Sprite.Create(texture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
            var cableMaterial = new Material(Shader.Find("Rustmarch/GrowthCable"));
            root.SetActive(false);
            var map = root.AddComponent<HexMap>();
            BuildingRegistry.GrowthSiteChanged += map.Growth.SiteChanged;
            try
            {
                var source = new HexCoord(0, 0);
                var target = new HexCoord(1, 0);
                var terrain = new TerrainTypeEntry { resourceYields = new ResourceYields { energy = 1 } };
                map.SetData(1, 1f, new Dictionary<HexCoord, TerrainTypeEntry> { { source, terrain }, { target, terrain } });
                config.growthEnergy = new[] { sprite };
                config.growthContactShadow = sprite;
                config.growthCableMaterial = cableMaterial;
                var selection = root.AddComponent<HexSelectionController>();
                Set(selection, "map", map);
                Set(selection, "gameConfig", config);
                root.SetActive(true);
                // Edit mode never calls OnEnable on a plain MonoBehaviour; bind as OnEnable does.
                Invoke(selection, "BindGrowthPresentation");

                var viewer = new PlayerSetupData { PlayerId = "growth-viewer" };
                SetVision(selection, viewer);
                var building = new BuildingData { Hex = source, HasTieredUnlock = false };
                building.Abilities.Add(UnitAbilities.CollectEnergy);
                BuildingRegistry.Register(source, building);
                map.Growth.EnsureStarted("growth-visual", 1);
                map.Growth.AdvanceRound(3);
                Assert.That(root.GetComponentsInChildren<SpriteRenderer>(true), Is.Empty);

                // AI-only observer: no viewer sees the whole map, as for every other map object.
                VisionSystem.Clear();
                selection.RefreshGrowthVisibility();
                Assert.That(root.GetComponentsInChildren<SpriteRenderer>(false), Has.Length.EqualTo(2));

                SetVision(selection, viewer, target);
                var renderers = root.GetComponentsInChildren<SpriteRenderer>(true);
                Assert.That(renderers, Has.Length.EqualTo(2));
                var prop = renderers.Single(r => r.transform.name != "Contact Shadow");
                var shadow = renderers.Single(r => r.transform.name == "Contact Shadow");
                Assert.That(shadow.transform.parent, Is.SameAs(prop.transform));
                Assert.That(shadow.sortingOrder, Is.LessThan(prop.sortingOrder));
                Assert.That(prop.color.a, Is.EqualTo(config.growthDecorationTint.a).Within(0.001f));
                Assert.That(prop.flipX, Is.EqualTo(map.Growth.Decorations.Single().MirrorX));
                var cable = prop.GetComponentInChildren<MeshFilter>();
                Mesh mesh = cable.sharedMesh;
                Assert.That(cable.GetComponent<MeshRenderer>().enabled, Is.True);
                // Fogged source: from the middle of the decoration's art to the shared edge,
                // winding (more than one straight segment) and ending on the target hex.
                Assert.That(mesh.vertexCount, Is.GreaterThan(4));
                Vector3 art = MapObjectVisual.ArtCentre(prop);
                Vector3 first = RibbonPoint(cable, 0);
                Assert.That(new Vector2(first.x - art.x, first.z - art.z).magnitude, Is.LessThan(0.001f));
                Assert.That(map.WorldToHex(RibbonPoint(cable, LastPoint(cable))), Is.EqualTo(target));
                Assert.That(IsWinding(cable), Is.True);
                Assert.That(CableStart(mesh), Is.LessThan(0f));
                Assert.That(prop.GetComponentInChildren<Collider>(), Is.Null);

                SetVision(selection, viewer, source, target);
                Assert.That(map.WorldToHex(RibbonPoint(cable, LastPoint(cable))), Is.EqualTo(source));
                SetVision(selection, new PlayerSetupData { PlayerId = "other-seat" }, source);
                Assert.That(prop.gameObject.activeInHierarchy, Is.False);
                SetVision(selection, viewer, target);
                selection.RefreshGrowthVisibility();
                // Fog, seat changes and repeated refreshes reuse the one prop, cable and mesh.
                Assert.That(root.GetComponentsInChildren<SpriteRenderer>(true), Is.EquivalentTo(new[] { prop, shadow }));
                Assert.That(GrowthOnly<MeshFilter>(root), Is.EquivalentTo(new[] { cable }));
                Assert.That(cable.sharedMesh, Is.SameAs(mesh));

                BuildingRegistry.Unregister(source);
                Assert.That(map.Growth.Decorations, Is.Empty);
                Assert.That(root.GetComponentsInChildren<SpriteRenderer>(true), Is.Empty);
                Assert.That(GrowthOnly<MeshRenderer>(root), Is.Empty);
                Assert.That((bool)mesh, Is.False, "razing must destroy the cable mesh asset too");
                Assert.That(root.transform.Find("Map Growth"), Is.Null);

                // A new site grows animated: the cable waits for the prop, then starts in the shader.
                var rebuilt = new BuildingData { Hex = source, HasTieredUnlock = false };
                rebuilt.Abilities.Add(UnitAbilities.CollectEnergy);
                BuildingRegistry.Register(source, rebuilt);
                map.Growth.AdvanceRound(5);
                var grown = GrowthOnly<MeshFilter>(root);
                Assert.That(grown, Has.Length.EqualTo(1));
                Assert.That(CableStart(grown[0].sharedMesh), Is.GreaterThan(1000f));
                selection.FinishGrowthAnimations();
                Assert.That(CableStart(grown[0].sharedMesh), Is.LessThan(0f));
                mesh = grown[0].sharedMesh;
                // Map reuse (SetData/exit) clears records and every scene object and mesh.
                map.ClearGrowth();
                Assert.That(GrowthOnly<MeshFilter>(root), Is.Empty);
                Assert.That((bool)mesh, Is.False);
                Assert.That(root.transform.Find("Map Growth"), Is.Null);
            }
            finally
            {
                BuildingRegistry.GrowthSiteChanged -= map.Growth.SiteChanged;
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(sprite);
                Object.DestroyImmediate(texture);
                Object.DestroyImmediate(config);
                Object.DestroyImmediate(cableMaterial);
                BuildingRegistry.Clear();
                VisionSystem.Clear();
            }
        }

        // The map itself carries a MeshFilter/MeshRenderer; count only growth objects.
        private static T[] GrowthOnly<T>(GameObject root) where T : Component =>
            root.transform.Find("Map Growth")?.GetComponentsInChildren<T>(true) ?? new T[0];

        private static Vector3 RibbonPoint(MeshFilter cable, int point)
        {
            var vertices = cable.sharedMesh.vertices;
            return cable.transform.TransformPoint((vertices[2 * point] + vertices[2 * point + 1]) * 0.5f);
        }

        private static int LastPoint(MeshFilter cable) => cable.sharedMesh.vertexCount / 2 - 1;

        // Some middle point lies off the straight line between the cable's ends.
        private static bool IsWinding(MeshFilter cable)
        {
            Vector3 a = RibbonPoint(cable, 0), b = RibbonPoint(cable, LastPoint(cable));
            Vector3 line = (b - a).normalized;
            for (int i = 1; i < LastPoint(cable); i++)
            {
                Vector3 p = RibbonPoint(cable, i) - a;
                if ((p - Vector3.Dot(p, line) * line).magnitude > 0.005f)
                    return true;
            }
            return false;
        }

        private static float CableStart(Mesh mesh)
        {
            var timing = new List<Vector3>();
            mesh.GetUVs(1, timing);
            return timing[0].x;
        }

        // Every growth kind is content of its own hex: a citadel district shows on a seen hex
        // while the citadel itself is out of sight, exactly like an extraction prop.
        [Test]
        public void CitadelDistrictShowsWhenOnlyItsOwnHexIsSeen()
        {
            VisionSystem.Clear();
            BuildingRegistry.Clear();
            VisionSystem.DebugRevealAll = false;
            var root = new GameObject("citadel growth test");
            var config = ScriptableObject.CreateInstance<GameConfig>();
            var texture = new Texture2D(4, 4);
            Sprite sprite = Sprite.Create(texture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
            root.SetActive(false);
            var map = root.AddComponent<HexMap>();
            BuildingRegistry.GrowthSiteChanged += map.Growth.SiteChanged;
            try
            {
                var source = new HexCoord(0, 0);
                var target = new HexCoord(1, 0);
                var terrain = new TerrainTypeEntry();
                map.SetData(1, 1f, new Dictionary<HexCoord, TerrainTypeEntry> { { source, terrain }, { target, terrain } });
                config.growthCitadelHousing = config.growthCitadelWarehouses = config.growthCitadelWorkshops = new[] { sprite };
                var selection = root.AddComponent<HexSelectionController>();
                Set(selection, "map", map);
                Set(selection, "gameConfig", config);
                root.SetActive(true);
                Invoke(selection, "BindGrowthPresentation");

                var viewer = new PlayerSetupData { PlayerId = "growth-viewer" };
                SetVision(selection, viewer);
                BuildingRegistry.Register(source, new BuildingData { Hex = source, IsBase = true, IsStartingCitadel = true });
                map.Growth.EnsureStarted("citadel-growth", 1);
                map.Growth.AdvanceRound(3);
                Assert.That(map.Growth.Decorations, Is.Empty, "a citadel grows every third round");
                map.Growth.AdvanceRound(4);
                // A wave adds 1-2 districts of different kinds to one neighbour.
                var districts = map.Growth.Decorations.ToArray();
                Assert.That(districts.Length, Is.InRange(1, 2));
                Assert.That(districts.All(d => d.Target.Equals(target)), Is.True);
                Assert.That(districts.Select(d => d.Kind).Distinct().Count(), Is.EqualTo(districts.Length));
                Assert.That(root.GetComponentsInChildren<SpriteRenderer>(false), Is.Empty);

                SetVision(selection, viewer, target);
                Assert.That(root.GetComponentsInChildren<SpriteRenderer>(false), Has.Length.EqualTo(districts.Length));
            }
            finally
            {
                BuildingRegistry.GrowthSiteChanged -= map.Growth.SiteChanged;
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(sprite);
                Object.DestroyImmediate(texture);
                Object.DestroyImmediate(config);
                BuildingRegistry.Clear();
                VisionSystem.Clear();
            }
        }

        private static void SetVision(HexSelectionController selection, PlayerSetupData viewer, params HexCoord[] visible)
        {
            VisionSystem.RestoreState(new VisionState
            {
                CurrentViewerId = viewer.PlayerId,
                Players = new List<PlayerVisionState>
                {
                    new PlayerVisionState { PlayerId = viewer.PlayerId, Visible = visible.ToList(),
                        EverSeen = visible.ToList(), Visited = visible.ToList() }
                }
            }, _ => viewer);
            selection.RefreshGrowthVisibility();
        }

        private static void Invoke(object target, string method) =>
            target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, null);

        private static void Set(object target, string field, object value) =>
            target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
    }
}
#endif
