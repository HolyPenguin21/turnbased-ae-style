using System;
using System.Linq;
using Game.Core;
using UnityEditor;
using UnityEngine;

internal sealed class MapGrowthArtImporter : AssetPostprocessor
{
    private const string Folder = "Assets/Textures/Game/General/Icons/";
    private const string Primary = Folder + "Icon_Facility.png";
    private const string FoundationPrefix = "Assets/Textures/UI/Icons/Foundation_";
    private const float FoundationPixelsPerUnit = 200f;
    private const string ConfigPath = "Assets/Config/GameConfig.asset";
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
        (path.StartsWith(Folder, StringComparison.Ordinal) || path.StartsWith(FoundationPrefix, StringComparison.Ordinal))
        && Sets.Any(set => Enumerable.Range(set.first, set.count).Any(i => path == PathFor(set.prefix, i)));

    private void OnPreprocessTexture()
    {
        if (!IsVariant(assetPath))
            return;
        float pixelsPerUnit = assetPath.StartsWith(FoundationPrefix, StringComparison.Ordinal)
            ? FoundationPixelsPerUnit
            : assetPath.StartsWith(Folder + "Icon_Facility_", StringComparison.Ordinal) ? 100f * 256f / 900f : 100f;
        ConfigureSprite((TextureImporter)assetImporter, pixelsPerUnit);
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
        // Only apply the sprite settings to the newly named textures.
        var dimensions = new TextureImporterSettings();
        texture.ReadTextureSettings(dimensions);
        dimensions.spriteAlignment = (int)SpriteAlignment.Center;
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
