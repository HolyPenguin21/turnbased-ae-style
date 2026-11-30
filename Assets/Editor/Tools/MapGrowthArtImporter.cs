using System;
using System.Linq;
using Game.Core;
using UnityEditor;
using UnityEngine;

internal sealed class MapGrowthArtImporter : AssetPostprocessor
{
    private const string Folder = "Assets/Textures/Game/General/Icons/";
    private const string Primary = Folder + "Icon_Facility.png";
    private const string Shadow = Folder + "Icon_Growth_Shadow.png";
    private const string ConfigPath = "Assets/Config/GameConfig.asset";
    private static readonly (string field, string prefix, int first, int count)[] Sets =
    {
        ("growthFacilityAlternatives", "Icon_Facility_", 2, 2),
        ("growthHuman", "Icon_Growth_Human_", 1, 4),
        ("growthEnergy", "Icon_Growth_Energy_", 1, 4),
        ("growthMaterials", "Icon_Growth_Materials_", 1, 4),
        ("growthTech", "Icon_Growth_Tech_", 1, 4),
        ("growthCitadelHousing", "Icon_Growth_Housing_", 1, 4),
        ("growthCitadelWarehouses", "Icon_Growth_Warehouse_", 1, 4),
        ("growthCitadelWorkshops", "Icon_Growth_Workshop_", 1, 4),
    };

    private static string PathFor(string prefix, int index) => $"{Folder}{prefix}{index:00}.png";

    private static bool IsVariant(string path) => path.StartsWith(Folder, StringComparison.Ordinal)
        && Sets.Any(set => Enumerable.Range(set.first, set.count).Any(i => path == PathFor(set.prefix, i)));

    private void OnPreprocessTexture()
    {
        if (assetPath != Shadow && !IsVariant(assetPath))
            return;
        var texture = (TextureImporter)assetImporter;
        bool alternateFacility = assetPath.StartsWith(Folder + "Icon_Facility_", StringComparison.Ordinal);
        texture.textureType = TextureImporterType.Sprite;
        texture.spriteImportMode = SpriteImportMode.Single;
        texture.spritePixelsPerUnit = alternateFacility ? 100f * 256f / 900f : 100f;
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

    private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
    {
        if (imported.Concat(deleted).Concat(moved).Concat(movedFrom).Any(path => path == Primary || path == Shadow || IsVariant(path)))
        {
            EditorApplication.delayCall -= Bind;
            EditorApplication.delayCall += Bind;
        }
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
        serialized.FindProperty("growthContactShadow").objectReferenceValue = AssetDatabase.LoadAssetAtPath<Sprite>(Shadow);
        foreach (var set in Sets)
        {
            var sprites = Enumerable.Range(set.first, set.count)
                .Select(i => AssetDatabase.LoadAssetAtPath<Sprite>(PathFor(set.prefix, i))).ToArray();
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
