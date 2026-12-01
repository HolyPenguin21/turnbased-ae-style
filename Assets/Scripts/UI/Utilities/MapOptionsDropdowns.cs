using System;
using System.Collections.Generic;
using Game.Terrain;
using TMPro;

namespace Game.UI
{
    // Fills the map size and biome dropdowns of a setup screen (match setup, lobby creation).
    // Options come straight from the MapSize/Biome enum names (Small/Medium/Large/Huge, Arid/Desert)
    // rather than a hand-authored label list, so they cannot drift out of sync with the enums.
    public static class MapOptionsDropdowns
    {
        // MapSize's own int values are ring radii (5/6/7/8, see MapSize), not 0-based dropdown
        // indices — so the dropdown is indexed by position in this values array, never by
        // casting the enum value itself, unlike Biome (which has no meaningful underlying value
        // and can just cast straight to/from its ordinal).
        private static readonly MapSize[] MapSizeValues = (MapSize[])Enum.GetValues(typeof(MapSize));

        // Either dropdown may be null (left unassigned in the scene). Replaces the dropdowns' listeners.
        public static void Populate(TMP_Dropdown size, TMP_Dropdown biome,
            MapSize currentSize, Biome currentBiome,
            Action<MapSize> onSize, Action<Biome> onBiome)
        {
            if (size != null)
            {
                size.ClearOptions();
                size.AddOptions(new List<string>(Enum.GetNames(typeof(MapSize))));
                size.SetValueWithoutNotify(Array.IndexOf(MapSizeValues, currentSize));
                size.onValueChanged.RemoveAllListeners();
                size.onValueChanged.AddListener(value => onSize?.Invoke(MapSizeValues[value]));
            }

            if (biome != null)
            {
                biome.ClearOptions();
                biome.AddOptions(new List<string>(Enum.GetNames(typeof(Biome))));
                biome.SetValueWithoutNotify((int)currentBiome);
                biome.onValueChanged.RemoveAllListeners();
                biome.onValueChanged.AddListener(value => onBiome?.Invoke((Biome)value));
            }
        }
    }
}
