#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Game.Cards;
using Game.Core;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Progression;
using Game.Setup;
using Game.Terrain;
using Game.Turns;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Game.EditorTests
{
    // The native EditMode match world shared by the restore transaction tests (MatchRestoreIntegrationTests) and the
    // file-save fixture (MatchSaveTestWorld): an isolated scene, one inactive root for every test object, a real
    // GameConfig with a one-ring map, one faction card catalog and a temporary collection profile. A fixture adds its
    // own content in BuildWorld and takes it back in ReleaseWorld.
    public abstract class NativeMatchTestWorld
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

        // True: the isolated scene is the active one for the whole test (objects created without a parent land there).
        protected virtual bool ActivateIsolatedScene => false;
        // The end of SetUp: the fixture's own content.
        protected virtual void BuildWorld() { }
        // TearDown after the match is ended and the collection restored, before the test objects are destroyed.
        protected virtual void ReleaseWorld() { }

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
        // The incoming Game scene of a restore: real scene owners, the production early reset (Awake) and the pending map.
        protected CitadelSetupController PrepareScene(IMatchRestoreSource source, out HexMap map, out GameTurnController turns, out HexSelectionController selection)
        {
            scene = Child("incoming Game scene"); scene.SetActive(false);
            var mapObject = Child("restored map", scene.transform); map = mapObject.AddComponent<HexMap>();
            var generator = mapObject.AddComponent<HexMapGenerator>(); Set(generator, "gameConfig", config);
            var resources = mapObject.AddComponent<MapResourceDisplay>(); Set(resources, "gameConfig", config);
            var events = mapObject.AddComponent<MapEventDisplay>(); Set(events, "gameConfig", config);
            turns = Child("restored turns", scene.transform).AddComponent<GameTurnController>();
            selection = Selection("restored selection", map); selection.transform.SetParent(scene.transform);
            Set(selection, "turnController", turns); Set(turns, "hexSelectionController", selection); Set(turns, "gameConfig", config);
            var setup = Child("real scene setup", scene.transform).AddComponent<CitadelSetupController>();
            Set(setup, "map", map); Set(setup, "gameConfig", config); Set(setup, "turnController", turns); Set(setup, "hexSelectionController", selection);
            // This is the production early scene reset, not test code clearing each registry.
            Call(setup, "Awake");
            Assert.That(GameSession.PendingRestore, Is.SameAs(source));
            Assert.That(ArmyRegistry.AllOccupiedHexes(), Is.Empty);
            Assert.That(HumanVisualMemory.CaptureState(_ => "unexpected").Players, Is.Empty);
            generator.BuildFromLayout(GameSession.PendingRestore.Map);
            return setup;
        }

        protected bool RestoreThroughSceneOwner(CitadelSetupController setup) => (bool)Call(setup, "TryRestorePreparedMatch");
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
            if (ActivateIsolatedScene) SceneManager.SetActiveScene(isolatedScene);
            objects = new GameObject("native-match-fixture"); objects.SetActive(false);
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
            // Only the permanent profile uses a real temporary store.
            profileDirectory = Path.Combine(Path.GetTempPath(), "match-restore-" + Guid.NewGuid().ToString("N"));
            collection = new CollectionService(new DeckRules(catalog, research), new CollectionProfileStore(profileDirectory), new CollectionProfile());
            previousCollection = ProgressionContext.Collection; SetCollection(collection);
            BuildWorld();
        }

        [TearDown]
        public void TearDown()
        {
            // Assertions run BEFORE this hygiene. In particular this is never used to make
            // an injected-failure cleanup assertion pass.
            MatchStateInventory.EndMatch(); SetCollection(previousCollection);
            ReleaseWorld();
            Object.DestroyImmediate(objects);
            if (ActivateIsolatedScene && previousActiveScene.IsValid()) SceneManager.SetActiveScene(previousActiveScene);
            IsolatedTestScene.Close(isolatedScene);
            Object.DestroyImmediate(config);
            Object.DestroyImmediate(observedSprite); Object.DestroyImmediate(changedSprite); Object.DestroyImmediate(texture);
            Object.DestroyImmediate(catalog); Object.DestroyImmediate(research); Object.DestroyImmediate(faction);
            if (Directory.Exists(profileDirectory)) Directory.Delete(profileDirectory, true);
            UnityEngine.Random.state = randomBefore;
        }
    }
}
#endif
