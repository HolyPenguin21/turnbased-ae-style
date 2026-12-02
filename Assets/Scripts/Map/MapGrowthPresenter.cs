using System;
using System.Collections.Generic;
using Game.Core;
using Game.HexGrid;
using Game.Players;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Map
{
    // Draws MapGrowth for the current viewer: decoration sprites, foundations and shader
    // cables. It owns every scene object and mesh it creates and never changes the model;
    // HexSelectionController only forwards its lifecycle and visibility events here.
    internal sealed class MapGrowthPresenter
    {
        private const float GrowthFadeSeconds = 0.30f;
        // Shader start times (Assets/Shaders/GrowthCable.shader, uv1.x): a cable not yet
        // growing is hidden, a finished or restored one is fully grown.
        private const float CableNotStarted = 1e6f, CableGrown = -1000f;
        // The cable winds: amplitude and wavelength in units of the hex outer radius. The
        // wave fades to nothing at both ends, so they stay on the two artworks.
        private const float CableWaveAmplitude = 0.035f, CableWaveLength = 0.30f, CableSegmentLength = 0.04f;
        // One foundation rule for decorations, citadels and extraction sites: the concrete is
        // MapGrowth.FoundationSpread times as wide as the building's art and centred on its
        // ground point (the sprite pivot, MapGrowthArtImporter). The prefabs' Foundation
        // transforms follow the same rule. The sprites are FullRect, so their opaque widths are
        // measured shares of the canvas: decorations 110 of 128 px, foundations at most 214 of
        // 256 px (the widest of the three, so the layout's reach is never exceeded).
        private const float DecorationArtShare = 110f / 128f, FoundationShare = 214f / 256f;

        private sealed class GrowthVisual
        {
            internal MapGrowth.Decoration Entry;
            internal SpriteRenderer Sprite, Foundation;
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
        private readonly List<Vector3> cablePath = new List<Vector3>();
        private Sprite[,] growthSprites;
        private MapGrowth observedGrowth;
        private GameObject growthRoot;
        private PlayerSetupData growthViewer;
        private bool growthRevealAll;
        private HexMap map;
        private GameConfig gameConfig;
        private readonly Func<bool> animationCovered;

        internal MapGrowthPresenter(Func<bool> animationCovered) => this.animationCovered = animationCovered;

        // Binding to the same map's growth again is a no-op, so it never creates duplicates.
        internal void Bind(HexMap map, GameConfig config)
        {
            if (map == null || ReferenceEquals(observedGrowth, map.Growth))
                return;
            Unbind();
            this.map = map;
            gameConfig = config;
            observedGrowth = map.Growth;
            growthSprites = LoadGrowthSprites();
            observedGrowth.Changed += OnGrowthChanged;
            RefreshVisibility();
        }

        internal void Unbind()
        {
            if (observedGrowth != null)
                observedGrowth.Changed -= OnGrowthChanged;
            observedGrowth = null;
            growthSprites = null;
            Clear();
        }

        internal void Clear()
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
            if (visual.Cable != null)
            {
                visual.Cable.gameObject.SetActive(false);
                UnityObjectLifetime.Destroy(visual.Cable.gameObject);
            }
            if (growthVisuals.Count == 0)
                Clear();
        }

        private static void DestroyGrowthMesh(GrowthVisual visual)
        {
            if (visual.CableMesh != null)
                UnityObjectLifetime.Destroy(visual.CableMesh);
            visual.CableMesh = null;
        }

        internal void OnTurnStateChanged()
        {
            if (!ReferenceEquals(growthViewer, VisionSystem.CurrentViewer) || growthRevealAll != VisionSystem.RevealAllForPresentation)
                RefreshVisibility();
        }

        internal void RefreshVisibility()
        {
            if (observedGrowth == null || growthSprites == null)
                return;
            if (!ReferenceEquals(growthViewer, VisionSystem.CurrentViewer))
                FinishAnimations();
            growthViewer = VisionSystem.CurrentViewer;
            growthRevealAll = VisionSystem.RevealAllForPresentation;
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
            // on and shows whenever that hex is seen, whether or not its source hex is. The
            // cable's half on the source hex is content of that hex (owner, 2026-12-01): a seen
            // site shows its cables leaving toward unseen decorations.
            bool visible = CanShowGrowth(entry.Target);
            bool sourceVisible = CanShowGrowth(entry.Source);
            bool cabled = HasCable(entry);
            if (!growthVisuals.TryGetValue(entry, out var visual))
            {
                if (!visible && !(sourceVisible && cabled))
                    return;
                visual = CreateGrowthVisual(entry, sprite);
                growthVisuals.Add(entry, visual);
                visual.Elapsed = animate ? 0f : GrowthFadeSeconds;
                visual.CableStart = animate ? CableNotStarted : CableGrown;
                if (animate)
                    growthAnimations.Add(visual);
            }
            if (visible == visual.Visible && sourceVisible == visual.SourceVisible)
                return;
            visual.Visible = visible;
            visual.SourceVisible = sourceVisible;
            visual.Sprite.gameObject.SetActive(visible);
            if (visual.Cable != null)
                visual.Cable.gameObject.SetActive(visible || sourceVisible);
            if (!visible && !sourceVisible)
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
            // At most the art width the layout planned for (MapGrowth.ArtWidth), so the building
            // and its foundation stay where CanFit put them. The pivot is the ground point, so it
            // stands on the slot itself.
            float share = MapGrowth.IsCitadel(entry.Kind) ? gameConfig.growthCitadelScale : gameConfig.growthExtractionScale;
            float width = MapGrowth.ArtWidth(entry.Kind) * map.OuterRadius * Mathf.Clamp(share, 0.35f, 1f);
            float scale = width / Mathf.Max(ArtWidth(sprite), 0.0001f);
            prop.transform.localScale = new Vector3(scale, scale, 1f);
            prop.transform.localPosition = HexGridMath.AxialToWorld(entry.Target.Q, entry.Target.R, map.OuterRadius)
                + new Vector3(offset.x * map.OuterRadius, 0.005f, offset.z * map.OuterRadius);

            // A district in the citadel's own hex stands on the citadel's foundation.
            Sprite foundationSprite = MapGrowth.IsOwnHex(entry) ? null : gameConfig.PickGrowthFoundation(observedGrowth.DecorationFoundationKey(entry));
            SpriteRenderer foundation = foundationSprite != null ? CreateFoundation(renderer, foundationSprite) : null;
            var visual = new GrowthVisual { Entry = entry, Sprite = renderer, Foundation = foundation, Tint = gameConfig.growthDecorationTint };
            if (!HasCable(entry))
                return visual;

            // Beside the prop, not under it: a seen source shows its half while the decoration's
            // hex is unseen. Destroyed with the prop; its mesh is destroyed explicitly.
            var wire = new GameObject($"Growth Cable ({entry.Source} to {entry.Target})");
            wire.transform.SetParent(growthRoot.transform, false);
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

        // Citadel districts have no cable; without its material a cable is not drawn at all.
        private bool HasCable(MapGrowth.Decoration entry) => !MapGrowth.IsCitadel(entry.Kind) && gameConfig.growthCableMaterial != null;

        // Both hexes seen: decoration -> shared edge -> source. Only the decoration's hex: up to
        // the edge, inset onto that hex. Only the source's: from the edge, inset onto the source
        // hex, to the site.
        private void SetGrowthCableRoute(GrowthVisual visual)
        {
            var entry = visual.Entry;
            Vector3 source = map.HexToWorld(entry.Source);
            Vector3 target = map.HexToWorld(entry.Target);
            Vector3 edge = (source + target) * 0.5f;
            Vector3 up = map.transform.up;
            Vector3 lift = up * 0.004f;
            // Inset a fogged end enough to keep the cable's full width on the seen hex.
            visual.Edge = (!visual.SourceVisible ? Vector3.Lerp(edge, target, 0.025f)
                : !visual.Visible ? Vector3.Lerp(edge, source, 0.025f) : edge) + lift;
            // From the middle of the decoration's artwork; the cable is drawn beneath it.
            Vector3 art = MapObjectVisual.ArtCentre(visual.Sprite);
            visual.Start = visual.Visible ? art - Vector3.Project(art - target, up) + lift : visual.Edge;
            visual.End = visual.Edge;
            if (visual.SourceVisible)
            {
                MapObjectVisual marker = BuildingRegistry.FindAt(entry.Source)?.Visual;
                Vector3 anchor = marker != null ? marker.GrowthCableAnchor : source;
                anchor -= Vector3.Project(anchor - source, up);
                visual.End = (map.WorldToHex(anchor).Equals(entry.Source) ? anchor : source) + lift;
            }
        }

        // A flat winding ribbon along decoration -> shared edge (-> source when seen). Rebuilt
        // only when the route or the start time changes; growth and pulse run in the shader.
        private void BuildGrowthCable(GrowthVisual visual)
        {
            Mesh mesh = visual.CableMesh;
            if (mesh == null)
                return;
            mesh.Clear();
            BuildGrowthCablePath(visual);
            visual.Cable.enabled = cablePath.Count > 1;
            if (!visual.Cable.enabled)
                return;
            cableVertices.Clear(); cableUv.Clear(); cableTiming.Clear(); cableTriangles.Clear();
            float length = 0f;
            for (int i = 1; i < cablePath.Count; i++)
                length += Vector3.Distance(cablePath[i - 1], cablePath[i]);

            Vector3 up = map.transform.up;
            float halfWidth = map.transform.TransformVector(Vector3.right * map.OuterRadius).magnitude * 0.007f;
            // uv1.z: 1 fades the edge end of a cable whose source is unseen, -1 the edge start of
            // one whose decoration is unseen (Assets/Shaders/GrowthCable.shader).
            float fogged = !visual.SourceVisible ? 1f : !visual.Visible ? -1f : 0f;
            var timing = new Vector3(visual.CableStart, CablePhase(visual.Entry), fogged);
            Transform local = visual.Cable.transform;
            float along = 0f;
            for (int i = 0; i < cablePath.Count; i++)
            {
                Vector3 point = cablePath[i];
                if (i > 0)
                    along += Vector3.Distance(cablePath[i - 1], point);
                Vector3 direction = cablePath[Mathf.Min(i + 1, cablePath.Count - 1)] - cablePath[Mathf.Max(i - 1, 0)];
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

        private static float CablePhase(MapGrowth.Decoration entry) =>
            ((entry.Slot * 37 + entry.Target.Q * 11 + entry.Target.R * 7) & 255) / 256f;

        // Resample decoration -> edge (-> source) evenly and bend it sideways by a sine wave
        // whose envelope sin(pi s) is zero at both ends. Deterministic per decoration.
        private void BuildGrowthCablePath(GrowthVisual visual)
        {
            cablePath.Clear();
            Vector3 start = visual.Start, edge = visual.Edge, end = visual.SourceVisible ? visual.End : visual.Edge;
            float first = Vector3.Distance(start, edge), second = Vector3.Distance(edge, end), length = first + second;
            float radius = map.transform.TransformVector(Vector3.right * map.OuterRadius).magnitude;
            if (length <= radius * 0.001f)
                return;
            Vector3 up = map.transform.up;
            int segments = Mathf.Clamp(Mathf.RoundToInt(length / (radius * CableSegmentLength)), 6, 48);
            float phase = CablePhase(visual.Entry) * 2f * Mathf.PI;
            // Mirrored decorations bend the other way first, so neighbouring cables differ.
            float sign = visual.Entry.MirrorX ? -1f : 1f;
            for (int k = 0; k <= segments; k++)
            {
                float distance = length * k / segments;
                bool onFirst = distance <= first || second <= 0f;
                Vector3 from = onFirst ? start : edge, to = onFirst ? edge : end;
                float part = onFirst ? (first > 0f ? distance / first : 1f) : (distance - first) / second;
                Vector3 point = Vector3.Lerp(from, to, part);
                Vector3 side = Vector3.Cross(up, to - from).normalized;
                float s = (float)k / segments;
                float wave = Mathf.Sin(2f * Mathf.PI * distance / (radius * CableWaveLength) + phase) * Mathf.Sin(Mathf.PI * s);
                cablePath.Add(point + side * (sign * wave * CableWaveAmplitude * radius));
            }
        }

        internal void RefreshSourcePosition(HexCoord hex)
        {
            if (observedGrowth == null || growthVisuals.Count == 0)
                return;
            foreach (var entry in observedGrowth.AtSource(hex))
                if (growthVisuals.TryGetValue(entry, out var visual) && visual.SourceVisible && visual.Cable != null)
                {
                    SetGrowthCableRoute(visual);
                    BuildGrowthCable(visual);
                }
        }

        internal void FinishAnimations()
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
        internal void Update()
        {
            if (growthAnimations.Count == 0 || animationCovered != null && animationCovered())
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
            if ((visual.Visible || visual.SourceVisible) && visual.Cable != null)
                BuildGrowthCable(visual);
        }

        private static float ArtWidth(Sprite sprite) => sprite.bounds.size.x * DecorationArtShare;

        // Pivot on pivot: both mark the ground point, so the concrete sits under the building.
        private static SpriteRenderer CreateFoundation(SpriteRenderer art, Sprite sprite)
        {
            var node = new GameObject("Foundation");
            node.transform.SetParent(art.transform, false);
            float scale = MapGrowth.FoundationSpread * ArtWidth(art.sprite) / Mathf.Max(sprite.bounds.size.x * FoundationShare, 0.0001f);
            node.transform.localScale = new Vector3(scale, scale, 1f);

            var renderer = node.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            renderer.sortingLayerID = art.sortingLayerID;
            renderer.sortingOrder = MapSortingOrder.GrowthFoundation;
            return renderer;
        }

        private static void DrawGrowth(GrowthVisual visual)
        {
            float opacity = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(visual.Elapsed / GrowthFadeSeconds));
            Color color = visual.Tint;
            color.a *= opacity;
            visual.Sprite.color = color;
            if (visual.Foundation != null)
                visual.Foundation.color = new Color(1f, 1f, 1f, opacity);
        }
    }
}
