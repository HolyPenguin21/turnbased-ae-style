using Game.HexGrid;
using Game.Players;

namespace Game.Map
{
    // The one rule by which a viewer sees a live army on the map: their own army always; anyone else's only on a hex
    // the viewer sees and with at least one member not hidden from them (StealthSystem). The map applies it to its
    // current viewer (HexSelectionController.VisibleForLayout); the online turn feed (S14a) applies it to each remote
    // viewer. Presentation-wide reveals (no viewer yet, the finished-match map, the debug reveal) stay with the map.
    public static class ArmyVisibility
    {
        // An army with a marker of its own on the map: not empty, not a container shown through another army
        // (a base's airfield, a carrier's deck) and not a prison (ArmyData.IsPrison).
        public static bool HasMarker(ArmyData army) =>
            army.Members.Count > 0 && !army.IsPrison && !army.IsAirfield && !army.IsCarrierContainer;

        public static bool CanSee(PlayerSetupData viewer, ArmyData army, HexCoord hex) =>
            CanSee(viewer, army, VisionSystem.IsVisible(viewer, hex));

        // hexVisible: whether the viewer sees the army's hex — the map passes its own presentation answer for it.
        internal static bool CanSee(PlayerSetupData viewer, ArmyData army, bool hexVisible) =>
            army.Owner == viewer || (hexVisible && !StealthSystem.ArmyFullyHiddenFrom(army, viewer));
    }
}
