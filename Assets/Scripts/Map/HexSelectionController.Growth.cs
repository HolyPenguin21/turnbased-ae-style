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
        private const float GrowthFadeSeconds = 0.30f, GrowthCableSeconds = 0.35f;
        private const float CompletedGrowth = GrowthFadeSeconds + GrowthCableSeconds;

        private sealed class GrowthVisual
        {
            internal MapGrowth.Decoration Entry;
            internal SpriteRenderer Sprite, Shadow;
            internal Color Tint;
            internal LineRenderer Cable;
            internal Vector3 Start, Edge, End;
            internal bool Visible, SourceVisible;
            internal float Elapsed;
        }

        private readonly Dictionary<MapGrowth.Decoration, GrowthVisual> growthVisuals =
            new Dictionary<MapGrowth.Decoration, GrowthVisual>();
        private readonly List<GrowthVisual> growthAnimations = new List<GrowthVisual>();
        private Sprite[,] growthSprites;
        private MapGrowth observedGrowth;
        private GameObject growthRoot;
        private PlayerSetupData growthViewer;
        private bool growthRevealAll;
        private Gradient fullCable, fogCable;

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
            visual.Sprite.gameObject.SetActive(false);
            UnityObjectLifetime.Destroy(visual.Sprite.gameObject);
            if (growthVisuals.Count == 0)
                ClearGrowthPresentation();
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
                visual.Elapsed = animate ? 0f : CompletedGrowth;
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
                growthAnimations.Remove(visual);
                visual.Elapsed = CompletedGrowth;
                return;
            }
            if (visual.Cable != null)
            {
                visual.Cable.colorGradient = sourceVisible ? fullCable : fogCable;
                SetGrowthCableRoute(visual);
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
            var offset = MapGrowth.Offset(entry.Slot);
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
            if (MapGrowth.IsCitadel(entry.Kind))
                return visual;

            var wire = new GameObject("Cable");
            wire.transform.SetParent(prop.transform, false);
            var line = wire.AddComponent<LineRenderer>();
            line.sharedMaterial = gameConfig.growthCableMaterial != null ? gameConfig.growthCableMaterial : renderer.sharedMaterial;
            line.sortingOrder = MapSortingOrder.GrowthCable;
            line.alignment = LineAlignment.TransformZ;
            line.useWorldSpace = true;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.widthMultiplier = map.transform.TransformVector(Vector3.right * map.OuterRadius).magnitude * 0.014f;
            line.enabled = false;
            visual.Cable = line;
            if (fullCable == null)
            {
                fullCable = GrowthCableGradient(0.92f);
                fogCable = GrowthCableGradient(0f);
            }
            return visual;
        }

        private static Gradient GrowthCableGradient(float endAlpha)
        {
            var color = new Color(0.27f, 0.21f, 0.16f);
            var gradient = new Gradient();
            // Property setters: SetKeys also has ReadOnlySpan overloads, which the net472
            // verification build (Tools/ai-verify) cannot resolve.
            gradient.colorKeys = new[] { new GradientColorKey(color, 0f), new GradientColorKey(color, 1f) };
            gradient.alphaKeys = new[] { new GradientAlphaKey(0.92f, 0f), new GradientAlphaKey(0.92f, 0.87f), new GradientAlphaKey(endAlpha, 1f) };
            return gradient;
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

        private void RefreshGrowthSourcePosition(HexCoord hex)
        {
            if (observedGrowth == null || growthVisuals.Count == 0)
                return;
            foreach (var entry in observedGrowth.AtSource(hex))
                if (growthVisuals.TryGetValue(entry, out var visual) && visual.Visible && visual.SourceVisible && visual.Cable != null)
                {
                    SetGrowthCableRoute(visual);
                    DrawGrowthCable(visual);
                }
        }

        internal void FinishGrowthAnimations()
        {
            foreach (var visual in growthAnimations)
            {
                visual.Elapsed = CompletedGrowth;
                DrawGrowth(visual);
            }
            growthAnimations.Clear();
        }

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
                if (visual.Elapsed >= (visual.Cable == null ? GrowthFadeSeconds : CompletedGrowth))
                    growthAnimations.RemoveAt(i);
            }
        }

        private static void DrawGrowth(GrowthVisual visual)
        {
            float opacity = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(visual.Elapsed / GrowthFadeSeconds));
            Color color = visual.Tint;
            color.a *= opacity;
            visual.Sprite.color = color;
            if (visual.Shadow != null)
                visual.Shadow.color = new Color(1f, 1f, 1f, MapObjectVisual.GrowthShadowOpacity * opacity);
            if (visual.Cable != null)
                DrawGrowthCable(visual);
        }

        private static void DrawGrowthCable(GrowthVisual visual)
        {
            LineRenderer cable = visual.Cable;
            float progress = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((visual.Elapsed - GrowthFadeSeconds) / GrowthCableSeconds));
            cable.enabled = progress > 0f;
            if (!cable.enabled)
                return;
            float first = Vector3.Distance(visual.Start, visual.Edge);
            float second = Vector3.Distance(visual.Edge, visual.End);
            float distance = (first + second) * progress;
            bool entersSource = visual.SourceVisible && second > 0f && distance > first;
            cable.positionCount = entersSource ? 3 : 2;
            cable.SetPosition(0, visual.Start);
            cable.SetPosition(1, entersSource ? visual.Edge : Vector3.Lerp(visual.Start, visual.Edge, first > 0f ? distance / first : 1f));
            if (entersSource)
                cable.SetPosition(2, Vector3.Lerp(visual.Edge, visual.End, (distance - first) / second));
        }
    }
}
