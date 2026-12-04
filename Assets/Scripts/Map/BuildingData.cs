using System.Collections.Generic;
using Game.Cards;
using Game.Economy;
using Game.HexGrid;
using Game.Players;
using UnityEngine;

namespace Game.Map
{
    // Plain data for one building on the map — same data/visual split as ArmyData/ArmyController.
    // Abilities is a small open-ended tag set (see UnitAbilities) rather than a building-type
    // enum, since what a building can do is more naturally a set of tags than a rigid type
    // hierarchy. Doubles as the "Base" runtime record for BaseViewerModalUI (the citadel and any
    // player-built Base are both just a BuildingData with IsBase set) — same role ArmyData plays
    // for armies.
    public class BuildingData
    {
        public static BuildingData FromDefinition(CardDefinition definition, HexCoord hex, PlayerSetupData owner)
        {
            if (definition == null || owner == null) return null;
            var building = new BuildingData
            {
                Name = definition.displayName, Hex = hex, Owner = owner, IsBase = true, CatalogSource = definition,
                Art = definition.art, DetailArt = definition.detailArt != null ? definition.detailArt : definition.art,
                Level = 1, StructurePointsMax = definition.hitPoints, StructurePointsCurrent = definition.hitPoints,
                Defense = definition.defenseRating, LuckCurrent = definition.luck,
                AirfieldCapacity = Mathf.Max(0, definition.airfieldCapacity),
            };
            if (definition.grantedAbilities != null) building.Abilities.UnionWith(definition.grantedAbilities);
            return building;
        }

        public string Name;
        // Authored Base card this building was materialized from; a loaded save re-derives its
        // authored stats from it (see UnitData.CatalogSource). Null for resource sites.
        public CardDefinition CatalogSource;
        public HexCoord Hex;
        public PlayerSetupData Owner;
        public MapObjectVisual Visual;
        // The building's own card art (citadel's "Concord Citadel" art, or a player-built
        // Base's own card art) — shown on cell 0 of BaseViewerModalUI's grid.
        public Sprite Art;
        // Carried over from CardDefinition.detailArt at spawn time (falling back to Art itself
        // when the card never set one — same convention as UnitData.DetailArt) — the image
        // BaseViewerModalUI's detail panel shows, deliberately separate from the compact grid
        // cell's own art above.
        public Sprite DetailArt;
        public readonly HashSet<string> Abilities = new HashSet<string>();

        public bool HasAbility(string ability) => Abilities.Contains(ability);

        // True for the auto-placed starting citadel and any player-built Base (from a
        // CardType.Base card) alike — grants access to BaseViewerModalUI (facility slots,
        // upgrades, repair). False for a hero-built resource site (see
        // HexSelectionController.TryBuildExtractionFacility), identified instead by
        // HasTieredUnlock=false.
        public bool IsBase;

        // Set only by CitadelSetupController — true for the one building whose destruction ends
        // the game for its owner (see GameTurnController's BuildingRegistry.BuildingDestroyed
        // subscription). A later-built "Concord Citadel" card (see HexSelectionController.
        // SpawnBuilding) produces an otherwise-identical building — same IsBase/abilities, same
        // hex resource-bonus stamp — but never carries this flag; only the originally placed one
        // does. That flag is the sole difference between the two.
        public bool IsStartingCitadel;

        // --- Base stats (only meaningful when IsBase is true) --------

        public int Level = 1;
        public int StructurePointsCurrent;
        public int StructurePointsMax;
        public int Defense;
        // Same idea as UnitData.Luck. The manual's own Siege Challenge (a separate tokens roll
        // against the building itself, using this stat) is explicitly NOT implemented, per the
        // user's own call — see BattleScreenUI.Combat.cs's BeginAttack, which instead folds
        // terrain + Defense straight into the same Ground Combat roll. Still not consumed
        // anywhere; kept for whenever a real use for a building's own Luck turns up.
        public int LuckCurrent;

        // Design-time capacity copied from CardDefinition. A positive capacity is the complete
        // data-driven airfield rule; ground Barracks capability remains independent.
        public int AirfieldCapacity;

        // Fixed at construction — index i is locked until UnlockedFacilitySlots > i, empty while
        // FacilitySlots[i] is null, otherwise filled. Never resized; a slot's identity (its
        // index) stays stable across upgrades. Per-instance rather than a shared constant since
        // a hero-built resource site (4 slots, one per resource type) differs from a citadel/
        // card-built Base (5, reached via tiered upgrades) — see HasTieredUnlock.
        public readonly int TotalFacilitySlots;
        public readonly FacilityData[] FacilitySlots;

        // The slot capacity every citadel/card-built Base gets (see SpawnBuilding/
        // CitadelSetupController, both use the BuildingData() default) — also what CardHandUI
        // checks a hero-built resource site's occupied facilities against before allowing a
        // dragged Base card to merge with/absorb it (see TryBuildBase).
        public const int DefaultTotalFacilitySlots = 5;

        // True for a citadel/card-built Base — UnlockedFacilitySlots grows via Level (see
        // GameConfig.baseUpgradeTiers), starting at 2 and reaching TotalFacilitySlots. False for
        // a hero-built resource site, whose slots are all open immediately with no Level
        // progression of its own.
        public bool HasTieredUnlock = true;

        public BuildingData(int totalFacilitySlots = DefaultTotalFacilitySlots)
        {
            TotalFacilitySlots = totalFacilitySlots;
            FacilitySlots = new FacilityData[totalFacilitySlots];
        }

        // A fresh Base already starts with 2 unlocked slots; each of the 3 upgrade tiers (see
        // GameConfig.baseUpgradeTiers) unlocks one more, so all 5 cells are reachable by Level 4.
        public int UnlockedFacilitySlots => HasTieredUnlock ? Mathf.Clamp(Level + 1, 0, TotalFacilitySlots) : TotalFacilitySlots;

        // Shared by every place a Facility card/definition gets placed here (modal drop, hex
        // drop, hero-built extraction) so they can't drift on what "the next open slot" means.
        public int FindFirstAvailableFacilitySlot()
        {
            for (int i = 0; i < UnlockedFacilitySlots; i++)
                if (FacilitySlots[i] == null)
                    return i;
            return -1;
        }

        // Used to block building a duplicate extraction Facility for a resource type this
        // building already collects (see HexSelectionController.TryBuildExtractionFacility) and
        // to decide which of the 4 possible resource-action buttons a hex still needs.
        public bool HasFacilityWithAbility(string ability)
        {
            foreach (FacilityData facility in FacilitySlots)
                if (facility != null && facility.HasAbility(ability))
                    return true;
            return false;
        }

        // How much of `type` this building can collect per turn. Same rule for a Base and a
        // hero-built extraction site alike: 1 for the building's own baked-in Collect ability
        // (see UnitAbilities.CollectHuman/Energy/Materials/Tech — whatever a Base card's own
        // grantedAbilities actually authored at SpawnBuilding, not every type automatically),
        // plus 1 + UpgradeLevel per placed Facility with that same ability. Capped against the
        // real hex amount by every caller (see GameTurnController.CollectResourceIncome /
        // IncomeProjection), same as before. Shared by actual income, projections, memory and UI
        // so they cannot disagree.
        public int CollectedAmount(ResourceType type)
        {
            string ability = UnitAbilities.CollectAbilityFor(type);
            int amount = HasAbility(ability) ? 1 : 0;
            foreach (FacilityData facility in FacilitySlots)
                if (facility != null && facility.HasAbility(ability))
                    amount += 1 + facility.UpgradeLevel;
            return amount;
        }
    }
}
