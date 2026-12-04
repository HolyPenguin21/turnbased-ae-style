using Game.Map;
using Game.Saves;
using Game.Units;

namespace Game.UI
{
    // What the anti-air decision popup shows (AaChoicePopupUI), read from the world once: names and sprite keys of the
    // match content manifest (MatchSaveAssets), so the same view can be sent to the AA owner's machine (S13b).
    public sealed class AaChoiceView
    {
        public string AaUnitName, AirArmyName;
        public string AaUnitArtKey;        // MatchSaveAssets.SpriteKey(DetailArt ?? Art) of the AA unit
        public string AirPortraitArtKey;   // the first air army member the AA owner can see; null: none visible

        // Null when either side is missing (the popup then shows nothing).
        public static AaChoiceView From(UnitData aaUnit, ArmyData airArmy)
        {
            if (aaUnit == null || airArmy == null) return null;
            return new AaChoiceView
            {
                AaUnitName = aaUnit.Name,
                AirArmyName = airArmy.Name,
                AaUnitArtKey = ArtKey(aaUnit),
                AirPortraitArtKey = ArtKey(AirPortraitSource(aaUnit, airArmy)),
            };
        }

        // Never the portrait of an aircraft the AA owner cannot see (stealth).
        internal static UnitData AirPortraitSource(UnitData aaUnit, ArmyData airArmy)
        {
            foreach (UnitData member in StealthSystem.TargetableMembersFor(airArmy, aaUnit.Owner))
                return member;
            return null;
        }

        private static string ArtKey(UnitData unit)
            => unit == null ? null : MatchSaveAssets.SpriteKey(unit.DetailArt != null ? unit.DetailArt : unit.Art);
    }
}
