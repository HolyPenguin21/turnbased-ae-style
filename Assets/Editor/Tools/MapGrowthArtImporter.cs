using System;
using System.Linq;
using Game.Core;
using UnityEditor;
using UnityEngine;

internal sealed class MapGrowthArtImporter : AssetPostprocessor
{
    private const string Folder = "Assets/Textures/Game/General/Icons/";
    private const string Primary = Folder + "Icon_Facility.png";
    private const string FoundationPrefix = Folder + "Foundation_";
    private const float FoundationPixelsPerUnit = 200f;
    private const string ConfigPath = "Assets/Config/GameConfig.asset";
    private const string FacilityAlternativePrefix = Folder + "Icon_Facility_";
    // The art is pseudo-isometric: a building stands on an ellipse whose centre lies this share
    // of its opaque width above its lowest opaque row. The pivot goes there, so a decoration's
    // slot, its foundation and its footprint circle share one point (MapGrowthPresenter). A
    // foundation's pivot is the middle of its concrete.
    private const float GroundDepth = 0.22f;
    private const byte OpaqueAlpha = 40;
    private static readonly (string field, string prefix, int first, int count)[] Sets =
    {
        ("growthFacilityAlternatives", Folder + "Icon_Facility_", 2, 2),
        ("growthHuman", Folder + "Icon_Growth_Human_", 1, 4),
        ("growthEnergy", Folder + "Icon_Growth_Energy_", 1, 4),
        ("growthMaterials", Folder + "Icon_Growth_Materials_", 1, 4),
        ("growthTech", Folder + "Icon_Growth_Tech_", 1, 4),
        ("growthCitadelHousing", Folder + "Icon_Growth_Housing_", 1, 4),
        ("growthCitadelWarehouses", Folder + "Icon_Growth_Warehouse_", 1, 4),
        ("growthCitadelWorkshops", Folder + "Icon_Growth_Workshop_", 1, 4),
        ("growthFoundations", FoundationPrefix, 1, 3),
    };

    private static string PathFor(string prefix, int index) => $"{prefix}{index:00}.png";

    private static bool IsVariant(string path) =>
        path.StartsWith(Folder, StringComparison.Ordinal)
        && Sets.Any(set => Enumerable.Range(set.first, set.count).Any(i => path == PathFor(set.prefix, i)));

    private void OnPreprocessTexture()
    {
        if (!IsVariant(assetPath))
            return;
        float pixelsPerUnit = assetPath.StartsWith(FoundationPrefix, StringComparison.Ordinal)
            ? FoundationPixelsPerUnit
            : assetPath.StartsWith(FacilityAlternativePrefix, StringComparison.Ordinal) ? 100f * 256f / 900f : 100f;
        ConfigureSprite((TextureImporter)assetImporter, pixelsPerUnit);
    }

    // Pivots are measured on the imported textures after import (Bind) and written back only
    // when they differ, so a replaced PNG gets its pivot on the next import of the folder.
    private static void UpdatePivots()
    {
        // -nographics batch runs cannot blit; the pivots in the .meta files stay as they are.
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            return;
        Vector2? primary = GroundPoint(Primary);
        foreach (var set in Sets)
            for (int i = set.first; i < set.first + set.count; i++)
            {
                string path = PathFor(set.prefix, i);
                if (!(AssetImporter.GetAtPath(path) is TextureImporter importer))
                    continue;
                Vector2? pivot = set.prefix == FoundationPrefix ? OpaqueCentre(path) : GroundPoint(path);
                // An alternative stands where the primary does: MapObject_Facility.prefab places one
                // foundation for every variant, and the primary keeps its centre pivot (card art uses it).
                if (set.prefix == FacilityAlternativePrefix)
                    pivot = pivot != null && primary != null ? pivot.Value - primary.Value + new Vector2(0.5f, 0.5f) : (Vector2?)null;
                if (pivot == null)
                    continue;
                var settings = new TextureImporterSettings();
                importer.ReadTextureSettings(settings);
                if (settings.spriteAlignment == (int)SpriteAlignment.Custom && (settings.spritePivot - pivot.Value).sqrMagnitude < 1e-8f)
                    continue;
                settings.spriteAlignment = (int)SpriteAlignment.Custom;
                settings.spritePivot = pivot.Value;
                importer.SetTextureSettings(settings);
                importer.SaveAndReimport();
            }
    }

    private static Vector2? GroundPoint(string path)
    {
        if (!TryOpaqueBounds(path, out RectInt bounds, out int width, out int height))
            return null;
        return new Vector2(bounds.center.x / width, (bounds.yMin + GroundDepth * bounds.width) / height);
    }

    private static Vector2? OpaqueCentre(string path)
    {
        if (!TryOpaqueBounds(path, out RectInt bounds, out int width, out int height))
            return null;
        return new Vector2(bounds.center.x / width, bounds.center.y / height);
    }

    // The imported textures are not readable: copy one through a render texture. Rows count
    // from the bottom, as a sprite pivot does.
    private static bool TryOpaqueBounds(string path, out RectInt bounds, out int width, out int height)
    {
        bounds = default;
        width = height = 0;
        var source = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (source == null)
            return false;
        width = source.width;
        height = source.height;
        var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var copy = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
        RenderTexture active = RenderTexture.active;
        try
        {
            Graphics.Blit(source, target);
            RenderTexture.active = target;
            copy.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            Color32[] pixels = copy.GetPixels32();
            int xMin = width, yMin = height, xMax = -1, yMax = -1;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    if (pixels[y * width + x].a > OpaqueAlpha)
                    {
                        xMin = Math.Min(xMin, x); xMax = Math.Max(xMax, x);
                        yMin = Math.Min(yMin, y); yMax = Math.Max(yMax, y);
                    }
            if (xMax < 0)
                return false;
            bounds = new RectInt(xMin, yMin, xMax - xMin + 1, yMax - yMin + 1);
            return true;
        }
        finally
        {
            RenderTexture.active = active;
            RenderTexture.ReleaseTemporary(target);
            UnityEngine.Object.DestroyImmediate(copy);
        }
    }

    private static void ConfigureSprite(TextureImporter texture, float pixelsPerUnit)
    {
        texture.textureType = TextureImporterType.Sprite;
        texture.spriteImportMode = SpriteImportMode.Single;
        texture.spritePixelsPerUnit = pixelsPerUnit;
        texture.alphaIsTransparency = true;
        texture.mipmapEnabled = false;
        texture.filterMode = FilterMode.Bilinear;
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.textureCompression = TextureImporterCompression.Uncompressed;
        texture.npotScale = TextureImporterNPOTScale.None;
        // Only apply the sprite settings to the newly named textures. The pivot is UpdatePivots'.
        var dimensions = new TextureImporterSettings();
        texture.ReadTextureSettings(dimensions);
        dimensions.spriteMeshType = SpriteMeshType.FullRect;
        texture.SetTextureSettings(dimensions);
    }

    private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom, bool didDomainReload)
    {
        if (didDomainReload || imported.Concat(deleted).Concat(moved).Concat(movedFrom).Any(path => path == Primary || IsVariant(path)))
        {
            EditorApplication.delayCall -= Bind;
            EditorApplication.delayCall += Bind;
        }
    }

    private static Sprite LoadVariant(string prefix, int index)
    {
        string path = PathFor(prefix, index);
        // The PNGs may have been imported before the project had the foundation importer.
        if (prefix == FoundationPrefix && AssetImporter.GetAtPath(path) is TextureImporter texture
            && (texture.textureType != TextureImporterType.Sprite || texture.spriteImportMode != SpriteImportMode.Single
                || !Mathf.Approximately(texture.spritePixelsPerUnit, FoundationPixelsPerUnit) || !texture.alphaIsTransparency))
        {
            ConfigureSprite(texture, FoundationPixelsPerUnit);
            texture.SaveAndReimport();
        }
        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }

    [MenuItem("Tools/Map/Bind growth sprites")]
    private static void Bind()
    {
        // Source dimensions are available once import has finished. Reimport only on a real
        // change and keep the existing asset GUID, sprite fileID and prefab transforms.
        if (AssetImporter.GetAtPath(Primary) is TextureImporter primary)
        {
            primary.GetSourceTextureWidthAndHeight(out int width, out int height);
            float target = 100f * 256f / 900f;
            float current = primary.spritePixelsPerUnit;
            if (width == 256 && height == 256 && !Mathf.Approximately(current, target))
            {
                primary.spritePixelsPerUnit = target;
                primary.SaveAndReimport();
            }
            else if (width == 900 && height == 900 && Mathf.Approximately(current, target))
            {
                primary.spritePixelsPerUnit = 100f;
                primary.SaveAndReimport();
            }
        }

        UpdatePivots();
        var config = AssetDatabase.LoadAssetAtPath<GameConfig>(ConfigPath);
        if (config == null)
            return;
        var serialized = new SerializedObject(config);
        foreach (var set in Sets)
        {
            var sprites = Enumerable.Range(set.first, set.count).Select(i => LoadVariant(set.prefix, i)).ToArray();
            var property = serialized.FindProperty(set.field);
            if (sprites.All(sprite => sprite == null) && property.arraySize == 0)
                continue;
            property.arraySize = sprites.Length;
            for (int i = 0; i < sprites.Length; i++)
                property.GetArrayElementAtIndex(i).objectReferenceValue = sprites[i];
        }
        if (serialized.ApplyModifiedPropertiesWithoutUndo())
            AssetDatabase.SaveAssetIfDirty(config);
    }
}
