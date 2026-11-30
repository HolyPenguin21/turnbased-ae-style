using System.Collections.Generic;
using Game.Core;
using Game.HexGrid;
using Game.Players;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Map
{
    public partial class HexSelectionController
    {
        private const float GrowthFadeSeconds = 0.30f;
        // Shader start times (Assets/Shaders/GrowthCable.shader, uv1.x): a cable not yet
        // growing is hidden, a finished or restored one is fully grown.
        private const float CableNotStarted = 1e6f, CableGrown = -1000f;

        private sealed class GrowthVisual
        {
            internal MapGrowth.Decoration Entry;
            internal SpriteRenderer Sprite, Shadow;
            internal Color Tint;
            internal MeshRenderer Cable;
            internal Mesh CableMesh;
            internal Vector3 Start, Edge, End;
            internal float CableStart = CableGrown;
            internal bool Visible, SourceVisible;
            internal float Elapsed;
        }

        // One visual per decoration record: a record is added once and removed once
        // (MapGrowth.Changed), and the dictionary is the only owner of its scene objects.
        private readonly Dictionary<MapGrowth.Decoration, GrowthVisual> growthVisuals =
            new Dictionary<MapGrowth.Decoration, GrowthVisual>();
        private readonly List<GrowthVisual> growthAnimations = new List<GrowthVisual>();
        private readonly List<Vector3> cableVertices = new List<Vector3>();
        private readonly List<Vector2> cableUv = new List<Vector2>();
        private readonly List<Vector3> cableTiming = new List<Vector3>();
        private readonly List<int> cableTriangles = new List<int>();
        private Sprite[,] growthSprites;
        private MapGrowth observedGrowth;
        private GameObject growthRoot;
        private PlayerSetupData growthViewer;
        private bool growthRevealAll;

        private void BindGrowthPresentation()
        {
            if (map == null || ReferenceEquals(observedGrowth, map.Growth))
                return;
            UnbindGrowthPresentation();
            observedGrowth = map.Growth;
            growthSprites = LoadGrowthSprites();
            observedGrowth.Changed += OnGrowthChanged;
            RefreshGrowthVisibility();
        }

        private void UnbindGrowthPresentation()
        {
            if (observedGrowth != null)
                observedGrowth.Changed -= OnGrowthChanged;
            observedGrowth = null;
            growthSprites = null;
            ClearGrowthPresentation();
        }

        internal void ClearGrowthPresentation()
        {
            // Meshes are assets, not children: destroying the root alone would leak them.
            foreach (var visual in growthVisuals.Values)
                DestroyGrowthMesh(visual);
            growthAnimations.Clear();
            growthVisuals.Clear();
            growthViewer = null;
            growthRevealAll = false;
            if (growthRoot == null)
                return;
            growthRoot.SetActive(false);
            UnityObjectLifetime.Destroy(growthRoot);
            growthRoot = null;
        }

        private void OnGrowthChanged(MapGrowth.Decoration entry, bool added)
        {
            if (added)
            {
                RefreshGrowthDecoration(entry, animate: true);
                return;
            }
            if (!growthVisuals.TryGetValue(entry, out var visual))
                return;
            growthVisuals.Remove(entry);
            growthAnimations.Remove(visual);
            DestroyGrowthMesh(visual);
            visual.Sprite.gameObject.SetActive(false);
            UnityObjectLifetime.Destroy(visual.Sprite.gameObject);
            if (growthVisuals.Count == 0)
                ClearGrowthPresentation();
        }

        private static void DestroyGrowthMesh(GrowthVisual visual)
        {
            if (visual.CableMesh != null)
                UnityObjectLifetime.Destroy(visual.CableMesh);
            visual.CableMesh = null;
        }

        private void OnGrowthTurnStateChanged()
        {
            if (!ReferenceEquals(growthViewer, VisionSystem.CurrentViewer) || growthRevealAll != VisionSystem.DebugRevealAll)
                RefreshGrowthVisibility();
        }

        internal void RefreshGrowthVisibility()
        {
            if (observedGrowth == null || growthSprites == null)
                return;
            if (!ReferenceEquals(growthViewer, VisionSystem.CurrentViewer))
                FinishGrowthAnimations();
            growthViewer = VisionSystem.CurrentViewer;
            growthRevealAll = VisionSystem.DebugRevealAll;
            foreach (var entry in observedGrowth.Decorations)
                RefreshGrowthDecoration(entry, animate: false);
        }

        // The live-content rule of every other map object: no viewer (AI-only observer) sees all.
        internal static bool CanShowGrowth(HexCoord hex) => VisionSystem.IsVisibleToCurrentViewer(hex);

        private void RefreshGrowthDecoration(MapGrowth.Decoration entry, bool animate)
        {
            Sprite sprite = growthSprites?[(int)entry.Kind, entry.Variant];
            if (sprite == null)
                return;

            // One rule for every kind (owner, 2026-11-30): growth is content of the hex it stands
            // on and shows whenever that hex is seen, whether or not its source hex is.
            bool visible = CanShowGrowth(entry.Target);
            bool sourceVisible = visible && CanShowGrowth(entry.Source);
            if (!growthVisuals.TryGetValue(entry, out var visual))
            {
                if (!visible)
                    return;
                visual = CreateGrowthVisual(entry, sprite);
                growthVisuals.Add(entry, visual);
                visual.Elapsed = animate ? 0f : GrowthFadeSeconds;
                visual.CableStart = animate ? CableNotStarted : CableGrown;
                if (animate)
                    growthAnimations.Add(visual);
            }
            if (visible == visual.Visible && (!visible || visual.SourceVisible == sourceVisible))
                return;
            visual.Visible = visible;
            visual.SourceVisible = sourceVisible;
            visual.Sprite.gameObject.SetActive(visible);
            if (!visible)
            {
                // Seen again later, it is simply there.
                growthAnimations.Remove(visual);
                visual.Elapsed = GrowthFadeSeconds;
                visual.CableStart = CableGrown;
                return;
            }
            if (visual.Cable != null)
            {
                SetGrowthCableRoute(visual);
                BuildGrowthCable(visual);
            }
            DrawGrowth(visual);
        }

        private Sprite[,] LoadGrowthSprites()
        {
            if (gameConfig == null)
                return null;
            var sets = new[] { gameConfig.growthHuman, gameConfig.growthEnergy, gameConfig.growthMaterials, gameConfig.growthTech,
                gameConfig.growthCitadelHousing, gameConfig.growthCitadelWarehouses, gameConfig.growthCitadelWorkshops };
            Sprite[,] result = null;
            for (int kind = 0; kind < sets.Length; kind++)
            {
                Sprite[] variants = sets[kind];
                if (variants == null)
                    continue;
                Sprite fallback = null;
                foreach (Sprite sprite in variants)
                    if (sprite != null)
                    {
                        fallback = sprite;
                        break;
                    }
                if (fallback == null)
                    continue;
                result ??= new Sprite[sets.Length, MapGrowth.VariantCount];
                for (int index = 0; index < MapGrowth.VariantCount; index++)
                    result[kind, index] = index < variants.Length && variants[index] != null ? variants[index] : fallback;
            }
            return result;
        }

        private GrowthVisual CreateGrowthVisual(MapGrowth.Decoration entry, Sprite sprite)
        {
            if (growthRoot == null)
            {
                growthRoot = new GameObject("Map Growth");
                growthRoot.transform.SetParent(map.transform, false);
            }
            var prop = new GameObject($"Growth {entry.Kind} ({entry.Source} to {entry.Target})");
            prop.transform.SetParent(growthRoot.transform, false);
            var offset = MapGrowth.Offset(entry.Source, entry.Target, entry.Slot);
            Quaternion rotation = Quaternion.Euler(90f, 0f, 0f);
            prop.transform.localRotation = rotation;

            var renderer = prop.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            renderer.flipX = entry.MirrorX;
            renderer.sortingOrder = MapSortingOrder.GrowthDecoration;
            Bounds bounds = sprite.bounds;
            float diagonal = new Vector2(bounds.size.x, bounds.size.y).magnitude;
            float size = MapGrowth.IsCitadel(entry.Kind) ? gameConfig.growthCitadelScale : gameConfig.growthExtractionScale;
            float scale = 2f * MapGrowth.Radius(entry.Kind) * map.OuterRadius * Mathf.Clamp(size, 0.35f, 1f)
                / Mathf.Max(diagonal, 0.0001f);
            prop.transform.localScale = new Vector3(scale, scale, 1f);
            prop.transform.localPosition = HexGridMath.AxialToWorld(entry.Target.Q, entry.Target.R, map.OuterRadius)
                + new Vector3(offset.x * map.OuterRadius, 0.005f, offset.z * map.OuterRadius)
                - rotation * (new Vector3(renderer.flipX ? -bounds.center.x : bounds.center.x, bounds.center.y, 0f) * scale);

            SpriteRenderer shadow = gameConfig.growthContactShadow != null
                ? MapObjectVisual.CreateGrowthShadow(renderer, gameConfig.growthContactShadow) : null;
            var visual = new GrowthVisual { Entry = entry, Sprite = renderer, Shadow = shadow, Tint = gameConfig.growthDecorationTint };
            // Citadel districts have no cable; without its material a cable is not drawn at all.
            if (MapGrowth.IsCitadel(entry.Kind) || gameConfig.growthCableMaterial == null)
                return visual;

            // A child of the prop, so it lives and dies with it; its mesh is destroyed explicitly.
            var wire = new GameObject("Cable");
            wire.transform.SetParent(prop.transform, false);
            visual.CableMesh = new Mesh { name = "Growth Cable" };
            wire.AddComponent<MeshFilter>().sharedMesh = visual.CableMesh;
            var cable = wire.AddComponent<MeshRenderer>();
            cable.sharedMaterial = gameConfig.growthCableMaterial;
            cable.sortingOrder = MapSortingOrder.GrowthCable;
            cable.shadowCastingMode = ShadowCastingMode.Off;
            cable.receiveShadows = false;
            cable.lightProbeUsage = LightProbeUsage.Off;
            cable.reflectionProbeUsage = ReflectionProbeUsage.Off;
            visual.Cable = cable;
            return visual;
        }

        private void SetGrowthCableRoute(GrowthVisual visual)
        {
            var entry = visual.Entry;
            Vector3 source = map.HexToWorld(entry.Source);
            Vector3 target = map.HexToWorld(entry.Target);
            Vector3 edge = (source + target) * 0.5f;
            Vector3 up = map.transform.up;
            Vector3 lift = up * 0.004f;
            Vector3 art = MapObjectVisual.MapGrowthGroundAnchor(visual.Sprite);
            visual.Start = art - Vector3.Project(art - target, up) + lift;
            // Inset the fogged end enough to keep the cable's full width on the target hex.
            visual.Edge = (visual.SourceVisible ? edge : Vector3.Lerp(edge, target, 0.025f)) + lift;
            visual.End = visual.Edge;
            if (visual.SourceVisible)
            {
                MapObjectVisual marker = BuildingRegistry.FindAt(entry.Source)?.Visual;
                Vector3 anchor = marker != null ? marker.GrowthCableAnchor : source;
                anchor -= Vector3.Project(anchor - source, up);
                visual.End = (map.WorldToHex(anchor).Equals(entry.Source) ? anchor : source) + lift;
            }
        }

        // A flat ribbon along decoration -> shared edge (-> source when seen). Rebuilt only when
        // the route or the start time changes; the growth and the pulse run in the shader.
        private void BuildGrowthCable(GrowthVisual visual)
        {
            Mesh mesh = visual.CableMesh;
            if (mesh == null)
                return;
            cableVertices.Clear(); cableUv.Clear(); cableTiming.Clear(); cableTriangles.Clear();
            int count = visual.SourceVisible ? 3 : 2;
            Vector3 Point(int i) => i == 0 ? visual.Start : i == 1 ? visual.Edge : visual.End;
            float length = Vector3.Distance(visual.Start, visual.Edge) + (count == 3 ? Vector3.Distance(visual.Edge, visual.End) : 0f);
            mesh.Clear();
            visual.Cable.enabled = length > 0.0001f;
            if (!visual.Cable.enabled)
                return;

            Vector3 up = map.transform.up;
            float halfWidth = map.transform.TransformVector(Vector3.right * map.OuterRadius).magnitude * 0.007f;
            var entry = visual.Entry;
            float phase = ((entry.Slot * 37 + entry.Target.Q * 11 + entry.Target.R * 7) & 255) / 256f;
            var timing = new Vector3(visual.CableStart, phase, visual.SourceVisible ? 0f : 1f);
            Transform local = visual.Cable.transform;
            float along = 0f;
            for (int i = 0; i < count; i++)
            {
                Vector3 point = Point(i);
                if (i > 0)
                    along += Vector3.Distance(Point(i - 1), point);
                Vector3 direction = Point(Mathf.Min(i + 1, count - 1)) - Point(Mathf.Max(i - 1, 0));
                Vector3 side = Vector3.Cross(up, direction).normalized * halfWidth;
                float u = along / length;
                cableVertices.Add(local.InverseTransformPoint(point - side));
                cableVertices.Add(local.InverseTransformPoint(point + side));
                cableUv.Add(new Vector2(u, 0f));
                cableUv.Add(new Vector2(u, 1f));
                cableTiming.Add(timing);
                cableTiming.Add(timing);
                if (i == 0)
                    continue;
                int a = 2 * (i - 1);
                cableTriangles.Add(a); cableTriangles.Add(a + 2); cableTriangles.Add(a + 1);
                cableTriangles.Add(a + 1); cableTriangles.Add(a + 2); cableTriangles.Add(a + 3);
            }
            mesh.SetVertices(cableVertices);
            mesh.SetUVs(0, cableUv);
            mesh.SetUVs(1, cableTiming);
            mesh.SetTriangles(cableTriangles, 0);
            mesh.RecalculateBounds();
        }

        private void RefreshGrowthSourcePosition(HexCoord hex)
        {
            if (observedGrowth == null || growthVisuals.Count == 0)
                return;
            foreach (var entry in observedGrowth.AtSource(hex))
                if (growthVisuals.TryGetValue(entry, out var visual) && visual.Visible && visual.SourceVisible && visual.Cable != null)
                {
                    SetGrowthCableRoute(visual);
                    BuildGrowthCable(visual);
                }
        }

        internal void FinishGrowthAnimations()
        {
            foreach (var visual in growthAnimations)
            {
                visual.Elapsed = GrowthFadeSeconds;
                DrawGrowth(visual);
                SetCableStart(visual, CableGrown);
            }
            growthAnimations.Clear();
        }

        // Only the sprite fade-in runs on the CPU; the cable starts once the prop has appeared.
        private void UpdateGrowthAnimations()
        {
            if (growthAnimations.Count == 0 || turnController != null && turnController.IsGrowthAnimationCovered)
                return;
            float dt = Time.unscaledDeltaTime;
            for (int i = growthAnimations.Count - 1; i >= 0; i--)
            {
                var visual = growthAnimations[i];
                visual.Elapsed += dt;
                DrawGrowth(visual);
                if (visual.Elapsed < GrowthFadeSeconds)
                    continue;
                // The shader's _Time.y is Time.timeSinceLevelLoad.
                SetCableStart(visual, Time.timeSinceLevelLoad);
                growthAnimations.RemoveAt(i);
            }
        }

        private void SetCableStart(GrowthVisual visual, float start)
        {
            if (visual.CableStart == start)
                return;
            visual.CableStart = start;
            if (visual.Visible && visual.Cable != null)
                BuildGrowthCable(visual);
        }

        private static void DrawGrowth(GrowthVisual visual)
        {
            float opacity = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(visual.Elapsed / GrowthFadeSeconds));
            Color color = visual.Tint;
            color.a *= opacity;
            visual.Sprite.color = color;
            if (visual.Shadow != null)
                visual.Shadow.color = new Color(1f, 1f, 1f, MapObjectVisual.GrowthShadowOpacity * opacity);
        }
    }
}
