#if UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Game.Saves;
using Game.UI;
using Game.Ai;
using Game.Aviation;
using Game.Campaign;
using Game.Cards;
using Game.Combat;
using Game.Core;
using Game.Economy;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Progression;
using Game.Setup;
using Game.Terrain;
using Game.Turns;
using Game.Units;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.SceneManagement;
using UnityEditor.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.EditorTests
{
    // The native save fixture shared by the file-save tests (MatchSaveIntegrationTests) and the online snapshot
    // tests (S10a): an isolated scene, a real GameConfig and content manifest, and one complete outgoing match
    // (CaptureFile) captured through the production codec.
    public abstract class MatchSaveTestWorld
    {
        protected const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        protected static readonly HexCoord Home = new HexCoord(0, 0), Hidden = new HexCoord(1, 0), Bonus = new HexCoord(-1, 0);
        protected GameObject objects, scene;
        protected Scene isolatedScene, previousActiveScene;
        protected GameConfig config;
        protected Texture2D texture;
        protected Sprite observedSprite, changedSprite;
        protected StartingDeckCatalog catalog;
        protected FactionCardCatalog faction;
        protected ResearchProductionCatalog research;
        protected CollectionService collection, previousCollection;
        protected string profileDirectory;
        protected UnityEngine.Random.State randomBefore;
        protected MatchSaveAssetManifest manifest;
        protected List<MatchSaveSpriteAsset> previousSprites;
        protected List<MatchSaveMaterialAsset> previousMaterials;
        protected List<EventCatalog> previousEvents;
        protected EventCatalog eventCatalog;
        private protected MatchSaveStore store;
        protected HexMap outgoingMap;
        protected GameTurnController outgoingTurns;
        protected HexSelectionController outgoingSelection;
        protected PlayerSetupData outgoingHuman, outgoingAi;
        protected ArmyData outgoingArmy, outgoingHiddenArmy;
        protected UnitData outgoingUnit, outgoingHiddenUnit;
        protected int gunnerId;
        protected string SlotPath(int slot) => Path.Combine(profileDirectory, "matches", "slot-" + slot + ".json");

        protected static void Set(object target, string field, object value) => target.GetType().GetField(field, Private).SetValue(target, value);
        protected static object Call(object target, string method, params object[] arguments)
        {
            var found = TestReflection.FindMethod(target.GetType(), method, Private, arguments);
            Assert.That(found, Is.Not.Null, "The fixture must exercise the runtime scene owner: " + method);
            try { return found.Invoke(target, arguments); }
            catch (TargetInvocationException ex) { throw ex.InnerException; }
        }
        protected GameObject Child(string name, Transform parent = null)
        {
            var go = new GameObject(name); go.transform.SetParent(parent ?? objects.transform); return go;
        }
        protected HexSelectionController Selection(string name, HexMap map)
        {
            var selection = Child(name).AddComponent<HexSelectionController>();
            Set(selection, "map", map); Set(selection, "gameConfig", config); return selection;
        }
        protected MapObjectVisual Marker(string name, Color color)
        {
            var go = Child(name);
            var visual = go.AddComponent<MapObjectVisual>();
            var circle = go.AddComponent<SpriteRenderer>(); circle.sprite = observedSprite; Set(visual, "innerCircle", circle);
            var flag = Child("flag", go.transform).AddComponent<SpriteRenderer>(); flag.sprite = observedSprite;
            Set(visual, "factionAccent", flag);
            go.AddComponent<MapFlagAnimator>(); visual.SetColor(color); return visual;
        }
        protected void SetCollection(CollectionService value) => typeof(ProgressionContext)
            .GetField("<Collection>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, value);

        [SetUp]
        public void SetUp()
        {
            randomBefore = UnityEngine.Random.state;
            MatchStateInventory.EndMatch();
            previousActiveScene = SceneManager.GetActiveScene();
            isolatedScene = IsolatedTestScene.Open();
            SceneManager.SetActiveScene(isolatedScene);
            objects = new GameObject("file-save-fixture"); objects.SetActive(false);
            SceneManager.MoveGameObjectToScene(objects, isolatedScene);
            config = ScriptableObject.CreateInstance<GameConfig>();
            texture = new Texture2D(2, 1);
            observedSprite = Sprite.Create(texture, new Rect(0, 0, 1, 1), new Vector2(.5f, .5f));
            changedSprite = Sprite.Create(texture, new Rect(1, 0, 1, 1), new Vector2(.5f, .5f));
            config.mapGeneration = new MapGenerationSettings { radius = 1, complexCount = 0, borderDepthFraction = .5f,
                terrainTypes = new List<TerrainTypeEntry> { new TerrainTypeEntry {
                    contentKey = "restore.terrain", textureKey = "restore.texture", terrainName = "Restore", texture = texture } } };
            config.resourceIconPrefab = Child("resource prefab").AddComponent<ResourceIconVisual>();
            config.eventMarkerPrefab = Child("event prefab").AddComponent<EventMarkerVisual>();
            catalog = ScriptableObject.CreateInstance<StartingDeckCatalog>();
            research = ScriptableObject.CreateInstance<ResearchProductionCatalog>();
            faction = ScriptableObject.CreateInstance<FactionCardCatalog>(); faction.faction = Faction.IronConcord;
            faction.cards.Add(new CardDefinition { authoredKey = "restore.card", displayName = "Restored card",
                faction = Faction.IronConcord, cardType = CardType.Unit, deckCopyLimit = 4 });
            catalog.catalogs.Add(faction);
            config.collectionDeckCatalog = catalog; config.collectionResearchCatalog = research;
            var marker = Marker("authored marker prefab", Color.white);
            marker.transform.Find("flag").GetComponent<SpriteRenderer>().sprite = changedSprite;
            faction.armyPrefab = marker; faction.citadelPrefab = marker;
            config.baseMarkerPrefab = marker; config.facilityMarkerPrefab = marker;
            manifest = Resources.Load<MatchSaveAssetManifest>("MatchSaveAssetManifest");
            Assert.That(manifest, Is.Not.Null, "Editor must generate the production content manifest.");
            previousSprites = manifest.Sprites; previousMaterials = manifest.Materials; previousEvents = manifest.EventCatalogs;
            manifest.Sprites = new List<MatchSaveSpriteAsset>(previousSprites) {
                new MatchSaveSpriteAsset { Key = "native-test:observed", Asset = observedSprite },
                new MatchSaveSpriteAsset { Key = "native-test:changed", Asset = changedSprite } };
            manifest.Materials = new List<MatchSaveMaterialAsset>(previousMaterials);
            var material = marker.GetComponent<SpriteRenderer>().sharedMaterial;
            if (material != null && !manifest.Materials.Any(x => x.Asset == material))
                manifest.Materials.Add(new MatchSaveMaterialAsset { Key = "native-test:sprite-material", Asset = material });
            eventCatalog = ScriptableObject.CreateInstance<EventCatalog>();
            eventCatalog.cardCatalogs.Add(faction);
            eventCatalog.events.Add(new EventDefinition { authoredKey = "save.event", name = "Saved Library", grantsRandomCollectionCard = true });
            manifest.EventCatalogs = new List<EventCatalog>(previousEvents) { eventCatalog };
            profileDirectory = Path.Combine(Path.GetTempPath(), "match-restore-" + Guid.NewGuid().ToString("N"));
            collection = new CollectionService(new DeckRules(catalog, research), new CollectionProfileStore(profileDirectory), new CollectionProfile());
            previousCollection = ProgressionContext.Collection; SetCollection(collection);
            store = new MatchSaveStore(Path.Combine(profileDirectory, "matches"));
        }

        [TearDown]
        public void TearDown()
        {
            // Assertions run BEFORE this hygiene. In particular this is never used to make
            // an injected-failure cleanup assertion pass.
            MatchStateInventory.EndMatch(); SetCollection(previousCollection);
            if (manifest != null && previousSprites != null)
            { manifest.Sprites = previousSprites; manifest.Materials = previousMaterials; manifest.EventCatalogs = previousEvents; }
            Object.DestroyImmediate(eventCatalog);
            Object.DestroyImmediate(objects);
            if (previousActiveScene.IsValid()) SceneManager.SetActiveScene(previousActiveScene);
            IsolatedTestScene.Close(isolatedScene);
            Object.DestroyImmediate(config);
            Object.DestroyImmediate(observedSprite); Object.DestroyImmediate(changedSprite); Object.DestroyImmediate(texture);
            Object.DestroyImmediate(catalog); Object.DestroyImmediate(research); Object.DestroyImmediate(faction);
            if (Directory.Exists(profileDirectory)) Directory.Delete(profileDirectory, true);
            UnityEngine.Random.state = randomBefore;
        }

        protected byte[] CaptureFile(bool destroyHiddenBuilding = false)
        {
            var oldMapObject = Child("outgoing map");
            var oldMap = oldMapObject.AddComponent<HexMap>();
            var generator = oldMapObject.AddComponent<HexMapGenerator>(); Set(generator, "gameConfig", config);
            generator.Generate();
            // A real match owns its weather from BeginGame; this one has reached round 7.
            SandstormState.Initialize(new MatchWeatherConditions(MatchWeatherProfile.OneSandstorm, 11), oldMap);
            SandstormState.AdvanceRound(oldMap, SavedTurn().Round);
            var human = new PlayerSetupData { PlayerId = "human", IsHuman = true, Faction = Faction.IronConcord };
            var ai = new PlayerSetupData { PlayerId = "ai", ColorIndex = 1, Faction = Faction.IronConcord };
            human.Hand = new PlayerHandData(new[] { faction.cards[0], faction.cards[0], faction.cards[0] }, 1, 4);
            human.Hand.SetCurrentTurn(7);
            var aiHand = new AiHandData(null, ai.Faction, 0); aiHand.SetCurrentTurn(6);
            aiHand.AddCard(new CardData(faction.cards[0])); AiHandRegistry.RegisterRestored(ai, aiHand);
            GameSession.Players = new List<PlayerSetupData> { human, ai };
            typeof(GameSession).GetField("<MatchId>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic)
                .SetValue(null, "native-file-match");
            typeof(GameSession).GetField("<RewardsEligible>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic)
                .SetValue(null, true);
            var startingDeck = new SavedDeck { deckId = "profile-deck", name = "Before save", faction = human.Faction,
                mainCards = new List<DeckCardEntry> { new DeckCardEntry { cardKey = faction.cards[0].authoredKey, count = 1 } } };
            human.SelectedDeckId = startingDeck.deckId;
            human.MatchLoadout = new MatchLoadout(startingDeck, collection.Rules, _ => 1);
            human.BlueprintQuota = new BlueprintQuota(human.MatchLoadout);
            var oldTurns = Child("outgoing turns").AddComponent<GameTurnController>();
            oldTurns.ResumeGame(SavedTurn());
            Set(oldTurns, "gameConfig", config);
            var root = PlayerRoot.Create(human, "outgoing root"); root.transform.SetParent(objects.transform);
            root.RestoreEconomyState(new PlayerEconomyState { ActionPoints = 3, Human = 2, Energy = 5, Materials = 7, Tech = 11,
                InitiativeContributions = new List<ResourceType> { ResourceType.Tech, ResourceType.Human } });
            PlayerRootRegistry.Register(human, root);
            var aiRoot = PlayerRoot.Create(ai, "outgoing AI root"); aiRoot.transform.SetParent(objects.transform);
            PlayerRootRegistry.Register(ai, aiRoot);
            var army = new ArmyData { Owner = human, Hex = Home };
            var unit = new UnitData { Owner = human, Name = "Spent defender", MoveMax = 3, HitPointsMax = 5, HitPointsCurrent = 4 };
            unit.RestoreMovementSpent(7); army.Members.Add(unit); army.MarkActivated();
            var hiddenArmy = new ArmyData { Owner = ai, Hex = Hidden };
            var hiddenUnit = new UnitData { Owner = ai, Name = "Observed scout", HitPointsMax = 3, HitPointsCurrent = 3, MoveMax = 2 };
            hiddenArmy.Members.Add(hiddenUnit);
            var building = new BuildingData { Owner = human, Hex = Hidden }; building.FacilitySlots[0] = new FacilityData();
            var gunner = new UnitData { Owner = ai, Name = "Facility gunner" }; building.FacilitySlots[0].AntiAirGunner = gunner;
            using (MatchRestoreScope.Begin())
            { ArmyRegistry.Register(army); ArmyRegistry.Register(hiddenArmy); BuildingRegistry.Register(Hidden, building); }
            AntiAirState.RecordPrompted(unit, hiddenArmy.Id, true);
            AntiAirState.RecordPrompted(gunner, army.Id, false);
            HumanVisualMemory.ObserveArmy(human, hiddenArmy, Hidden);
            HumanVisualMemory.ObserveBuilding(human, Hidden, true);
            var oldSelection = Selection("outgoing selection", oldMap);
            Set(oldTurns, "hexSelectionController", oldSelection);
            Set(oldSelection, "turnController", oldTurns);
            var buildingArt = Marker("observed building", Color.red); building.Visual = buildingArt;
            var armyArt = Marker("observed army", Color.yellow);
            var controller = armyArt.gameObject.AddComponent<ArmyController>(); Call(controller, "Awake");
            hiddenArmy.Controller = controller; controller.SetData(hiddenArmy);
            Call(oldSelection, "UpdateRememberedBuildingVisual", human, Hidden, buildingArt);
            Call(oldSelection, "UpdateRememberedArmyVisual", human, hiddenArmy);
            // Hidden world changes after the observation. The source captures the changed live
            // facts and the old renderer/sighting facts through their different owner APIs.
            building.Owner = ai; // Captured while hidden: retain the old owner's frozen flag.
            buildingArt.SetColor(Color.blue); buildingArt.transform.Find("flag").GetComponent<SpriteRenderer>().sprite = changedSprite;
            hiddenUnit.HitPointsCurrent = 1; hiddenUnit.IsHidden = true;
            StealthSystem.MarkDetected(hiddenUnit, human);
            var detection = StealthSystem.CaptureState();
            detection.Notices.Add(new DetectionNoticesState { PlayerId = human.PlayerId, Notices = new List<string> { "Saved detection report" } });
            StealthSystem.RestoreState(detection, id => id == hiddenUnit.RuntimeId ? hiddenUnit : null, id => id == human.PlayerId ? human : ai);
            VisionSystem.RestoreState(new VisionState { CurrentViewerId = "human", Players = new List<PlayerVisionState> {
                new PlayerVisionState { PlayerId = "human", Visible = new List<HexCoord> { Home, Bonus },
                    Visited = new List<HexCoord> { Home }, EverSeen = new List<HexCoord> { Home, Hidden, Bonus } },
                new PlayerVisionState { PlayerId = "ai", Visible = new List<HexCoord> { Hidden }, EverSeen = new List<HexCoord> { Hidden } } } },
                id => id == "human" ? human : ai);
            HexResourceBonusRegistry.RestoreState(new[] { new HexResourceBonusState { Hex = Bonus, Bonus = new ResourceYields { energy = 2 } } });
            var eventEntry = new HexEventRegistry.Entry { Definition = eventCatalog.events[0], Skipped = true }; eventEntry.DiscoveredBy.Add(human); eventEntry.KnownBy.Add(human);
            HexEventRegistry.RestoreEntries(new[] { new HexEventEntryState<HexEventRegistry.Entry> { Hex = Home, Payload = eventEntry } }, (hex, entry) => entry);
            DelayedBattleRegistry.Add(new PendingBattle { Hex = Hidden, Participants = new List<ArmyData> { hiddenArmy, army } });
            if (destroyHiddenBuilding) using (MatchRestoreScope.Begin()) BuildingRegistry.Unregister(Hidden);
            outgoingMap = oldMap; outgoingTurns = oldTurns; outgoingSelection = oldSelection;
            outgoingHuman = human; outgoingAi = ai; outgoingArmy = army; outgoingHiddenArmy = hiddenArmy;
            outgoingUnit = unit; outgoingHiddenUnit = hiddenUnit; gunnerId = gunner.RuntimeId;
            // Include issued but departed IDs; decode must never reserve or issue identities.
            _ = new ArmyData(); _ = new UnitData(); _ = new CardData(faction.cards[0]);
            Assert.That(oldTurns.CanSaveMatch(out string reason), Is.True, reason);
            return MatchSaveCodec.Capture(config, oldMap, oldTurns, oldSelection);
        }

        protected static GameTurnState SavedTurn() => new GameTurnState { Round = 7, PlayerOrder = new[] { "ai", "human" }, CurrentPlayerIndex = 1,
            Completed = new[] { new PlayerTurnCount { PlayerId = "ai", CompletedTurns = 7 }, new PlayerTurnCount { PlayerId = "human", CompletedTurns = 6 } },
            GreetingsShown = new[] { "human" }, PendingMessages = Array.Empty<PlayerTurnMessages>() };

        // Online shape after CaptureFile (S10a): this machine's human "host" is the viewer while the remote human
        // "human" plays the current turn of round 7 (order ai, host, human). Returns the local host.
        protected PlayerSetupData AddLocalViewerForRemoteTurn()
        {
            var host = new PlayerSetupData { PlayerId = "host", Nickname = "Host", IsHuman = true, Faction = Faction.IronConcord, ColorIndex = 2 };
            host.Hand = new PlayerHandData(new[] { faction.cards[0], faction.cards[0] }, 1, 4);
            host.Hand.SetCurrentTurn(7);
            var deck = new SavedDeck { deckId = "host-deck", name = "Host deck", faction = host.Faction,
                mainCards = new List<DeckCardEntry> { new DeckCardEntry { cardKey = faction.cards[0].authoredKey, count = 1 } } };
            host.SelectedDeckId = deck.deckId;
            host.MatchLoadout = new MatchLoadout(deck, collection.Rules, _ => 1);
            host.BlueprintQuota = new BlueprintQuota(host.MatchLoadout);
            GameSession.Players.Add(host);
            var root = PlayerRoot.Create(host, "outgoing host root"); root.transform.SetParent(objects.transform);
            root.RestoreEconomyState(new PlayerEconomyState { ActionPoints = 2, Human = 1, Energy = 1, Materials = 1, Tech = 1 });
            PlayerRootRegistry.Register(host, root);
            outgoingHuman.Control = PlayerControl.RemoteHuman;
            var turn = SavedTurn(); turn.PlayerOrder = new[] { "ai", "host", "human" }; turn.CurrentPlayerIndex = 2;
            turn.Completed = turn.Completed.Concat(new[] { new PlayerTurnCount { PlayerId = "host", CompletedTurns = 7 } }).ToArray();
            turn.GreetingsShown = new[] { "human", "host" };
            outgoingTurns.ResumeGame(turn);
            // ResumeGame seats the current human as the viewer; online the viewer is always the local player.
            VisionSystem.RestoreState(new VisionState { CurrentViewerId = "host", Players = new List<PlayerVisionState> {
                new PlayerVisionState { PlayerId = "human", Visible = new List<HexCoord> { Home, Bonus },
                    Visited = new List<HexCoord> { Home }, EverSeen = new List<HexCoord> { Home, Hidden, Bonus } },
                new PlayerVisionState { PlayerId = "host", Visible = new List<HexCoord> { Bonus }, EverSeen = new List<HexCoord> { Bonus } },
                new PlayerVisionState { PlayerId = "ai", Visible = new List<HexCoord> { Hidden }, EverSeen = new List<HexCoord> { Hidden } } } },
                id => GameSession.Players.Single(p => p.PlayerId == id));
            Assert.That(VisionSystem.CurrentViewer, Is.SameAs(host));
            Assert.That(outgoingTurns.CurrentPlayer, Is.SameAs(outgoingHuman));
            return host;
        }
    }
}
#endif
