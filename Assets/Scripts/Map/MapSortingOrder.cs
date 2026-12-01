namespace Game.Map
{
    // Fixed draw order (Renderer.sortingOrder) for everything that sits flat at Y=0 on the
    // strategic map — used to live as tunable GameConfig fields, moved here once the values
    // settled and stopped needing per-project tuning. See also HexHighlightStyle.sortingOrder
    // (hex highlights: 1-2), MoveArrowStyle's own sortingOrder fields (12-16), which stack
    // directly above Sandstorm, and FogOfWarStyle.sortingOrder (17).
    public static class MapSortingOrder
    {
        public const int Map = -1;
        // The terrain and growth cables both use the transparent queue. Keep the opaque part
        // of a foundation above the terrain and below the cables regardless of camera position.
        public const int GrowthFoundation = 0;
        // Must stay below BuildingCircle/ArmyCircle — the event marker is meant to sit visually
        // UNDER whichever army/building marker later shares its hex, per the project owner's own
        // call, not compete with them.
        public const int EventIcon = 1;
        public const int GrowthCable = 1;
        public const int GrowthDecoration = 2;
        public const int BuildingCircle = 3;
        public const int BuildingIcon = 4;
        public const int ArmyCircle = 9;
        public const int ArmyIcon = 10;
        // Weather drifts over armies and buildings but stays under the move arrows (route info
        // must stay readable) and under the fog overlay, which dims it like the terrain.
        public const int Sandstorm = 11;
        // Short local feedback remains legible over the newly placed army/building marker.
        public const int CardPlacement = 18;
    }
}
