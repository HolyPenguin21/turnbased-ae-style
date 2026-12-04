using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Economy;
using Game.Map;
using Game.Styles;
using Game.Terrain;
using UnityEngine;

namespace Game.Core
{
    // Single place to configure shared prefabs and gameplay constants instead of scattering
    // them as [SerializeField] across multiple controllers. One asset, referenced wherever
    // needed — works from both scenes (MainMenu/Game) without DontDestroyOnLoad, unlike a
    // scene GameObject would. Camera feel (RtsCameraController) deliberately stays out of
    // this — it's tuning for one specific camera rig, not a shared/gameplay setting.
    [CreateAssetMenu(fileName = "GameConfig", menuName = "Game/Game Config")]
    public class GameConfig : ScriptableObject, IMatchCardContent, IVisionRules, IExtractionSiteRules,
        ICitadelPlacementRules, IProgressionContent, IMoveArrowStyle, IUnitDetailStyle
    {
        [Header("Army radio (presentation only)")]
        public ArmyRadioChatterSettings armyRadioChatter = new ArmyRadioChatterSettings();

        [Header("Screen wear overlay")]
        // Full-screen HUD wear texture drawn by ScreenWearOverlay (edge scratches/grime, clean centre).
        public Texture2D screenWearTexture;

        [Header("Loading screen")]
        // Optional picture over the black curtain while the Game scene loads (SceneLoadCurtain).
        // Legacy single slot, kept so existing assets keep their value; treated as one more candidate.
        [HideInInspector] public Sprite loadingScreenImage;
        // Several pictures: one is chosen at random on every load.
        public Sprite[] loadingScreenImages;

        public Sprite PickLoadingScreenImage()
        {
            int n = 0;
            if (loadingScreenImages != null)
                foreach (var s in loadingScreenImages) if (s != null) n++;
            bool legacy = loadingScreenImage != null;
            int total = n + (legacy ? 1 : 0);
            if (total == 0) return null;
            int k = Random.Range(0, total);
            if (loadingScreenImages != null)
                foreach (var s in loadingScreenImages)
                    if (s != null && k-- == 0) return s;
            return loadingScreenImage;
        }

        [Header("Collection content")]
        public Game.Cards.StartingDeckCatalog collectionDeckCatalog;
        public Game.Cards.ResearchProductionCatalog collectionResearchCatalog;
        [Header("Map Objects")]
        // The event's own picture (see EventDefinition.image), shown standalone on a hex once
        // its Hex Event has been left unresolved via Skip — never shown before that (an
        // undiscovered event is a surprise, no map presence at all), and never removed again
        // just because fog covers the hex afterward, same "remembered once seen" exception the
        // resource row already gets (see MapEventDisplay, VisionSystem.
        // HasEverSeenByCurrentViewer). Only removed once the event's reward is actually claimed.
        // Unlike a Base/Citadel/Army marker (baseMarkerPrefab, FactionCardCatalog.armyPrefab), never
        // goes through HexObjectLayout — always sits at eventIconOffset regardless of what else
        // shares the hex.
        public EventMarkerVisual eventMarkerPrefab;
        public Vector2 eventIconOffset = Vector2.zero;
        [Header("Army Viewer")]
        // Instantiated by two different controllers (ArmyButtonRowUI — both the hex-side row
        // and the one embedded in ArmyViewerModalUI — and ArmyViewerModalUI's own unit grid),
        // so this lives here rather than as a duplicated [SerializeField] on each, same
        // reasoning as playerRowPrefab/resourceIconPrefab below.
        public Component armyButtonPrefab;
        public Component armyModalButtonPrefab;
        public Component armyUnitCardPrefab;

        [Header("Detailed Card Stat Colors")]
        // Color of the "(+N)" suffix on a detailed-card stat line's hex/building modifier (e.g.
        // Defense) — see UnitDetailFormatter.WithBonusSuffix, shared by ArmyViewerModalUI and
        // BattleScreenUI.Grid's detailed unit cards.
        public Color statBonusColor = new Color(0.243f, 0.851f, 0.486f);
        // Color of the "(-N)" suffix for an active aviation emergency penalty (HP/Move) — see
        // UnitDetailFormatter.WithPenaltySuffix.
        public Color statPenaltyColor = new Color(1f, 0.361f, 0.361f);

        [Header("Citadel")]
        public ResourceYields citadelResourceBonus = new ResourceYields
        {
            human = 1,
            energy = 1,
            materials = 1,
            tech = 1,
        };

        [Header("Base Building")]
        // Instantiated by BaseViewerModalUI for its facility-slot grid — same reasoning as
        // armyUnitCardPrefab above (shared prefab reference, not a duplicated per-component
        // [SerializeField]).
        public Component baseSlotCardPrefab;
        // Exactly 3 tiers this pass — Level 1->2->3->4, each unlocking one more Facility slot
        // (see BuildingData.UnlockedFacilitySlots). Costs from the user's own spec.
        public BaseUpgradeTier[] baseUpgradeTiers =
        {
            new BaseUpgradeTier { apCost = 2, cost = new ResourceCost { human = 1, energy = 1, materials = 1, tech = 1 } },
            new BaseUpgradeTier { apCost = 4, cost = new ResourceCost { human = 2, energy = 2, materials = 2, tech = 2 } },
            new BaseUpgradeTier { apCost = 6, cost = new ResourceCost { human = 4, energy = 4, materials = 4, tech = 4 } },
        };

        [Header("Resource Extraction")]
        // Indexed by ResourceType (Human/Energy/Materials/Tech) — the 4 always-available,
        // never-in-hand Facility cards a hero builds directly via HexInfoPanelUI's resource
        // action buttons (see HexSelectionController.TryBuildExtractionFacility). Embedded here
        // directly rather than living in a FactionCardCatalog — CardDefinition is a plain
        // [System.Serializable] record, not its own asset, so there'd be nothing for a catalog
        // entry to be referenced BY; CardHandUI/StartingDeckCatalog never see these at all, so
        // they can never be drawn into a hand.
        public CardDefinition[] extractionFacilityCards = new CardDefinition[4];
        // Paid upgrade tiers for an already-placed Collect-tagged Facility — a separate, cheaper ladder from baseUpgradeTiers
        // since this only raises one Facility's own yield contribution, not a whole new slot.
        public BaseUpgradeTier[] facilityUpgradeTiers =
        {
            new BaseUpgradeTier { apCost = 2, cost = new ResourceCost { human = 1, energy = 1, materials = 1, tech = 1 } },
            new BaseUpgradeTier { apCost = 4, cost = new ResourceCost { human = 2, energy = 2, materials = 2, tech = 2 } },
        };
        // Instantiated by HexInfoPanelUI for its up-to-4 "build extractor"
        // buttons — same shared-prefab reasoning as armyButtonPrefab above.
        public Component resourceActionButtonPrefab;
        // The marker for a Base founded from a played CardType.Base card (see
        // HexSelectionController.Factory.BindBaseVisual) — shared by every faction; only the
        // starting citadel is faction-sculpted (FactionCardCatalog.citadelPrefab).
        public MapObjectVisual baseMarkerPrefab;
        // The marker for a hero-built resource site (see HexSelectionController.
        // TryBuildExtractionFacility) — shared by every faction. Its default icon is baked onto
        // its own Object_Image sprite; only a growth art variant (growthFacilityAlternatives)
        // replaces it at runtime via MapObjectVisual.SetIcon.
        public MapObjectVisual facilityMarkerPrefab;

        [Header("Map Growth Art")]
        public Sprite[] growthFacilityAlternatives;
        public Sprite[] growthHuman, growthEnergy, growthMaterials, growthTech;
        public Sprite[] growthCitadelHousing, growthCitadelWarehouses, growthCitadelWorkshops;
        public Material growthCableMaterial;
        public Sprite[] growthFoundations;
        // Share of the largest decoration art MapGrowth lays out (MapGrowth.ArtWidth). 1 is that
        // size; more would overlap neighbours or the hex edge.
        [Range(0.35f, 1f)] public float growthExtractionScale = 1f;
        [Range(0.35f, 1f)] public float growthCitadelScale = 1f;
        public Color growthDecorationTint = new Color(0.97f, 0.96f, 0.94f, 0.90f);

        // A hero-built resource site has no CardDefinition of its own to source stats from
        // (unlike a citadel/card-built Base, which now reads its own card's hitPoints/
        // defenseRating/luck — see CitadelSetupController.SpawnCitadelMarker/
        // HexSelectionController.SpawnBuilding) — these are its baseline instead. See
        // TryBuildExtractionFacility. StructurePoints and Defense are both live (repair, and
        // Defense folds into a defending army's combat roll — see BattleContactPopupUI's
        // buildingDefMod); Luck isn't consumed by anything yet, same as
        // BuildingData.Luck's own general status.
        public int resourceSiteStructurePoints = 6;
        public int resourceSiteDefense = 2;
        [UnityEngine.Serialization.FormerlySerializedAs("resourceSiteFate")]
        public int resourceSiteLuck = 1;

        [Header("Abilities")]
        // Abbreviations, titles and descriptions for every ability tag (see UnitAbilityCatalog).
        public UnitAbilityCatalog abilityCatalog;

        // Shared by every place that lists a card/building/unit's abilities — compact card form
        // and detail-panel form, see UnitAbilityCatalog. PrettyName fallback if the catalog
        // isn't assigned.
        public string FormatAbilities(IEnumerable<string> abilities)
            => abilityCatalog != null ? abilityCatalog.FormatAbilities(abilities)
                : abilities == null ? string.Empty : string.Join(" ", abilities.Select(UnitAbilities.PrettyName));

        // Tag shown on the compact card face of an aviation unit (card.isAviation / UnitData.IsAviation).
        // Detail views already list the Aircraft type tag, so they don't repeat it.
        public const string AirTag = "Air";

        // Compact unit-card face: "Air" first for aviation, then the ability abbreviations.
        public string FormatUnitFace(IEnumerable<string> abilities, bool isAviation)
        {
            string text = FormatAbilities(abilities);
            if (!isAviation) return text;
            return string.IsNullOrEmpty(text) ? AirTag : AirTag + " " + text;
        }

        public string FormatAbilitiesDetailed(IEnumerable<string> abilities)
            => abilityCatalog != null ? abilityCatalog.FormatAbilitiesDetailed(abilities)
                : abilities == null ? string.Empty : string.Join("\n", abilities.Select(UnitAbilities.PrettyName));

        [Header("Citadel Setup Step")]
        // How far from the map edge a player's random starting hex can land.
        public int maxEdgeDistance = 1;
        // Hex distance a candidate starting hex must keep from every "City ruins" terrain hex
        // (see CitadelSetupController.CityRuinsTerrainName) — a starting hex closer than this
        // gets dropped from the eligible pool entirely, same as a Mountains/off-map hex.
        public int minCityRuinsDistance = 2;
        // Hex distance (from the field's own 6 corner hexes — a hexagon-of-hexes field, see
        // MapGenerationSettings) inside which a candidate is rejected even though it's within
        // maxEdgeDistance of an edge — keeps starting hexes off the corner tiles specifically,
        // not just off the edge band in general.
        public int cornerExclusionRadius = 1;

        [Header("Hex Highlight Styles")]
        // Configurable highlight remains only for the citadel setup cluster pick. Ordinary
        // in-game hex selection and the citadel confirmation marker are both the fixed
        // renderer-owned visual and no longer have serialized GameConfig settings.
        public HexHighlightStyle regionHighlightStyle = new HexHighlightStyle();

        // Read-only compatibility surface for HexSelectionController. Nothing is serialized or
        // tunable here: the actual values are authored once in HexShaderHighlight.
        public HexHighlightStyle hexSelectionStyle => HexShaderHighlight.FixedMapSelectionStyle;

        [Header("Resources")]
        public ResourceIconVisual resourceIconPrefab;
        // Horizontal gap between icons in the row, and how far above the hex centre the row
        // sits — both in hex-radius units. If the row shows up below the hex instead of above
        // it, flip the sign of Resource Row Offset (world "up" on screen depends on the
        // camera, no code change needed).
        public float resourceIconSpacing = 0.4f;
        public float resourceRowOffset = 0.6f;

        [Header("Map Generation")]
        public MapGenerationSettings mapGeneration = new MapGenerationSettings();

        [Header("Player Setup")]
        public int minPlayers = 2;
        public int maxPlayers = 4;
        public Component playerRowPrefab;

        [Header("Move Arrow")]
        // Comet-trail move-order preview (see MoveArrowMarker / MoveArrowStyle).
        public MoveArrowStyle moveArrowStyle = new MoveArrowStyle();
        // Which of these two the preview/order arrow uses depends on whether the path (as
        // truncated by Game.Combat.BattleInitiator) ends on a plain hex or on a combat-capable
        // enemy army — no longer the mover's own player colour, so red could be freed up for
        // this and reserved out of PlayerColorPalette (see there).
        public Color moveArrowMoveColor = new Color(0.15f, 0.75f, 0.25f);
        public Color moveArrowAttackColor = new Color(0.80f, 0.15f, 0.15f);
        // Overrides both of the above when the army's remaining MP can't cover the path's full
        // cost this turn — the move/attack is still orderable, just not reachable right now.
        public Color moveArrowUnreachableColor = new Color(0.95f, 0.80f, 0.20f);

        [Header("Vision / Fog of War")]
        // How many hex steps out an army/building's own hex grants vision — 0 means "only the
        // hex it's standing on". Per the project owner's own spec: armies start at 0 (a future
        // scout skill raises this to 1-2 for the army that has it — not modelled yet, so every
        // army uses this same default for now), buildings/citadels default to 1 so a garrisoned
        // base always sees its own immediate neighbourhood. See Game.Map.VisionSystem.
        public int armyVisionRadius = 0;
        public int buildingVisionRadius = 1;
        // Dimming overlay + coordinate-label tunables (see Game.Map.FogOfWarController /
        // Custom/FogOfWar.shader) — one shared style, same pattern as every other style block.
        public FogOfWarStyle fogOfWarStyle = new FogOfWarStyle();

        [Header("Weather")]
        // Sandstorm map art (see Game.Map.SandstormMapLayer). Empty frames = layer draws nothing.
        public SandstormVisualStyle sandstormVisualStyle = new SandstormVisualStyle();

        internal Sprite PickGrowthFoundation(ulong key)
        {
            if (growthFoundations == null || growthFoundations.Length == 0)
                return null;
            int start = (int)(key % (ulong)growthFoundations.Length);
            for (int offset = 0; offset < growthFoundations.Length; offset++)
            {
                Sprite sprite = growthFoundations[(start + offset) % growthFoundations.Length];
                if (sprite != null)
                    return sprite;
            }
            return null;
        }

        StartingDeckCatalog IStartingDeckContent.CollectionDeckCatalog => collectionDeckCatalog;
        ResearchProductionCatalog IProgressionContent.CollectionResearchCatalog => collectionResearchCatalog;
        IReadOnlyList<CardDefinition> IMatchCardContent.ExtractionFacilityCards => extractionFacilityCards == null ? null : System.Array.AsReadOnly(extractionFacilityCards);
        int IVisionRules.ArmyVisionRadius => armyVisionRadius;
        int IVisionRules.BuildingVisionRadius => buildingVisionRadius;
        int IExtractionSiteRules.ResourceSiteStructurePoints => resourceSiteStructurePoints;
        int IExtractionSiteRules.ResourceSiteDefense => resourceSiteDefense;
        int IExtractionSiteRules.ResourceSiteLuck => resourceSiteLuck;
        int ICitadelPlacementRules.MaxEdgeDistance => maxEdgeDistance;
        int ICitadelPlacementRules.MinCityRuinsDistance => minCityRuinsDistance;
        int ICitadelPlacementRules.CornerExclusionRadius => cornerExclusionRadius;
        MoveArrowStyle IMoveArrowStyle.MoveArrowStyle => moveArrowStyle;
        Color IUnitDetailStyle.StatBonusColor => statBonusColor;
        Color IUnitDetailStyle.StatPenaltyColor => statPenaltyColor;
    }
}

