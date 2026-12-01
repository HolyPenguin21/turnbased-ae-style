using System.Collections.Generic;
using System.Linq;
using Game.Ai;
using Game.Aviation;
using Game.Cards;
using Game.Combat;
using Game.Core;
using Game.Economy;
using Game.HexGrid;
using Game.Players;
using Game.Styles;
using Game.Terrain;
using Game.Turns;
using Game.UI;
using Game.Units;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace Game.Map
{
    // Gameplay spawning/building half of HexSelectionController. The public extraction
    // action is shared by the human resource buttons and InfrastructureActions for AI.
    public partial class HexSelectionController
    {
        public UnitData SpawnUnit(string unitName, PlayerSetupData owner, int moveMax, int activationApCost, bool isHero, int commandRating, Sprite art, IEnumerable<string> grantedAbilities = null, int attack = 0, int range = 1, int hitPoints = 1, int initiative = 1, int fate = 0, int defense = 1, IEnumerable<UnitTypeTag> typeTags = null, Sprite detailArt = null, int apCost = 0, ResourceCost resourceCost = null, bool isAviation = false, int launchEnergyCost = 0, int turnsWithoutRefuel = 0, int antiAirRadius = 1, CardDefinition sourceDefinition = null, CardDefinition catalogDefinition = null)
            => UnitData.Materialize(unitName, owner, moveMax, activationApCost, isHero, commandRating, art, grantedAbilities, attack, range, hitPoints, initiative, fate, defense, typeTags, detailArt, apCost, resourceCost, isAviation, launchEnergyCost, turnsWithoutRefuel, antiAirRadius, sourceDefinition, catalogDefinition);

        public ArmyController CreateArmyMarker(ArmyData army)
        {
            if (map == null || army == null || army.Owner == null)
                return null;
            MapObjectVisual prefab = GetArmyMarkerPrefab(army.Owner, AviationRules.IsAirArmy(army));
            if (prefab == null)
                return null;

            MapObjectVisual marker;
            using (new Game.Core.ProfileScope("Map/Instantiate.ArmyMarker"))
                marker = Instantiate(prefab);
            marker.PersistenceSourcePrefab = prefab;
            ArmyController controller = marker.gameObject.AddComponent<ArmyController>();
            controller.SetData(army);
            army.Controller = controller;
            PlayerRoot root = PlayerRootRegistry.FindFor(army.Owner);
            if (root != null)
                marker.transform.SetParent(root.transform, worldPositionStays: true);
            marker.transform.position = map.HexToWorld(army.Hex);
            marker.SetColor(PlayerColorPalette.Colors[army.Owner.ColorIndex]);
            marker.SetSortingOrder(MapSortingOrder.ArmyCircle, MapSortingOrder.ArmyIcon);
            marker.SetVisible(false);
            ProjectSightingsOfNewMarker(army);
            RestackArmiesOn(army.Hex, null);
            return controller;
        }

        private MapObjectVisual GetArmyMarkerPrefab(PlayerSetupData owner, bool airborne)
        {
            FactionCardCatalog catalog = cardHandUI?.StartingDeckCatalog?.GetCatalog(owner.Faction);
            if (catalog == null || catalog.armyPrefab == null) return null;
            return airborne && catalog.airArmyPrefab != null ? catalog.airArmyPrefab : catalog.armyPrefab;
        }

        // An observation can precede marker creation. Only copy live appearance when the
        // viewer can still see it. For an older sighting use the observed owner and army type.
        private void ProjectSightingsOfNewMarker(ArmyData army)
        {
            if (Game.Setup.MatchRestoreScope.IsRestoring) return;
            HumanVisualMemory.ForEachSightingOfArmy(army.Id, (viewer, sighting) =>
            {
                if (sighting.Hex.Equals(army.Hex) && VisionSystem.IsVisible(viewer, army.Hex)
                    && !StealthSystem.ArmyFullyHiddenFrom(army, viewer))
                {
                    UpdateRememberedArmyVisual(viewer, army);
                    return;
                }
                if (sighting.Observed.Owner == null) return;
                if (_rememberedArmyVisuals.TryGetValue(viewer, out var visuals)
                    && visuals.TryGetValue(army.Id, out var known) && known?.Visual != null) return;
                var observed = sighting.Observed;
                MapObjectVisual prefab = GetArmyMarkerPrefab(observed.Owner, observed.IsAirArmy);
                if (prefab == null) return;
                var remembered = UpdateRememberedArmyVisual(viewer, sighting, prefab);
                remembered.Visual.SetColor(PlayerColorPalette.Colors[observed.Owner.ColorIndex]);
                remembered.Visual.SetSortingOrder(MapSortingOrder.ArmyCircle, MapSortingOrder.ArmyIcon);
                if (!sighting.Hex.Equals(army.Hex))
                    RestackArmiesOn(sighting.Hex, null);
            });
        }

        public void RefreshArmyAirLook(ArmyData army)
        {
            if (army?.Controller?.Visual == null || army.Owner == null)
                return;
            FactionCardCatalog ownerCatalog = cardHandUI != null && cardHandUI.StartingDeckCatalog != null
                ? cardHandUI.StartingDeckCatalog.GetCatalog(army.Owner.Faction)
                : null;
            // Both directions: a shell promoted to an air army, and a landed wing whose aircraft
            // went back into the airfield (an ordinary empty shell again).
            MapObjectVisual prefab = AviationRules.IsAirArmy(army) ? ownerCatalog?.airArmyPrefab : ownerCatalog?.armyPrefab;
            if (prefab != null)
            {
                army.Controller.Visual.ApplyPrefabAppearance(prefab);
                army.Controller.Visual.PersistenceSourcePrefab = prefab;
            }
        }

        private void DeleteReturnedWing(ArmyData wing)
        {
            if (_selectedArmy != null && _selectedArmy.Data == wing) SetSelectedArmy(null);
            DeleteArmyIfEmptied(wing, force: true);
            RestackArmiesOn(wing.Hex, null);
        }

        // End of `owner`'s turn (GameTurnController.AdvanceToNextPlayer), for every player alike: an
        // army left empty during the turn — its last member transferred out, or a created shell
        // never filled — is disbanded only now, so until then its owner can still refill it.
        // DeleteArmyIfEmptied keeps what persists empty: any army on its owner's own Barracks hex,
        // an airfield container, a carrier deck. A Prison is a fixed container, never disbanded.
        public void DisbandEmptyArmiesOf(PlayerSetupData owner)
            => ArmyActions.DisbandEmptyArmiesOf(owner);

        public void DeleteArmyIfEmptied(ArmyData army, bool force = false)
        {
            ArmyController controller = army?.Controller;
            ArmyActions.DeleteArmyIfEmptied(army, force);
            if (controller != null && !ArmyRegistry.IsRegistered(army) && _selectedArmy == controller) SetSelectedArmy(null);
        }

        public BuildingData SpawnBuilding(CardDefinition definition, HexCoord hex, PlayerSetupData owner)
            => InfrastructureActions.SpawnBaseDefinition(definition, hex, owner, map, this, runVisionChecks: true);

        // Presentation adapters never own placement, payment, slots or builder consequences.
        internal void BindBaseVisual(BuildingData building)
        {
            FactionCardCatalog catalog = cardHandUI?.StartingDeckCatalog?.GetCatalog(building.Owner.Faction);
            if (catalog?.basePrefab == null)
                return;
            building.Visual = CreateBuildingMarker(building.Hex, building.Owner, catalog.basePrefab, catalog.citadelIcon);
            if (gameConfig != null)
                building.Visual.SetFoundation(gameConfig.PickGrowthFoundation(MapGrowth.SiteFoundationKey(GameSession.MatchId, building.Hex)));
        }
        internal GameConfig ExtractionConfig => gameConfig;
        private void BindExtractionVisual(BuildingData building)
        {
            FactionCardCatalog catalog = cardHandUI?.StartingDeckCatalog?.GetCatalog(building.Owner.Faction);
            if (gameConfig?.facilityMarkerPrefab == null)
                return;
            Sprite icon = catalog?.facilityIcon;
            int variant = MapGrowth.MainArtVariant(GameSession.MatchId, building.Hex);
            Sprite[] alternatives = gameConfig.growthFacilityAlternatives;
            if (variant > 0 && alternatives != null && variant <= alternatives.Length && alternatives[variant - 1] != null)
                icon = alternatives[variant - 1];
            building.Visual = CreateBuildingMarker(building.Hex, building.Owner, gameConfig.facilityMarkerPrefab, icon);
            building.Visual.SetFoundation(gameConfig.PickGrowthFoundation(MapGrowth.SiteFoundationKey(GameSession.MatchId, building.Hex)));
        }

        private MapObjectVisual CreateBuildingMarker(HexCoord hex, PlayerSetupData owner, MapObjectVisual prefab, Sprite icon = null)
        {
            MapObjectVisual marker;
            using (new Game.Core.ProfileScope("Map/Instantiate.BuildingMarker"))
                marker = Instantiate(prefab);
            marker.PersistenceSourcePrefab = prefab;
            PlayerRoot root = PlayerRootRegistry.FindFor(owner);
            if (root != null)
                marker.transform.SetParent(root.transform, worldPositionStays: true);
            marker.transform.position = map.HexToWorld(hex);
            marker.SetColor(PlayerColorPalette.Colors[owner.ColorIndex]);
            MapFlagAnimator.ApplyFaction(marker, owner.Faction);
            if (icon != null)
                marker.SetIcon(icon);
            marker.SetSortingOrder(MapSortingOrder.BuildingCircle, MapSortingOrder.BuildingIcon);
            return marker;
        }

        private void NotifyBuildBlocked(PlayerSetupData owner, string message)
        {
            if (owner != null && owner.IsHuman)
                turnController?.NotifyPlayer(owner, message);
            else
                AiDebugLog.Write($"[AI] {owner?.Nickname ?? "Neutral"}: extraction build rejected - {message}");
        }

        internal InfrastructureBuildOutcome BuildExtractionSite(CardDefinition definition, HexCoord hex, PlayerSetupData owner)
            => InfrastructureActions.TryBuildExtractionSiteOnMap(Map, ExtractionConfig, definition, hex, owner,
                BindExtractionVisual, () => RestackArmiesOn(hex, null));

        public bool TryBuildExtractionFacility(CardDefinition definition, HexCoord hex, PlayerSetupData owner)
        {
            var result = BuildExtractionSite(definition, hex, owner);
            if (!result.Ok) NotifyBuildBlocked(owner, result.FailReason);
            else RefreshSelectedHexIf(hex);
            return result.Ok;
        }
    }
}
