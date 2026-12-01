#if UNITY_INCLUDE_TESTS
using System;
using System.IO;
using System.Linq;
using Game.Cards;
using Game.Core;
using Game.Multiplayer;
using Game.Players;
using Game.Progression;
using NUnit.Framework;
using UnityEditor;

namespace Game.EditorTests
{
    // S08: a deck travels as the loadout state a match save holds; the host reads it back with the project's
    // catalogs. Unity asset integration (GameConfig, catalogs) with an isolated collection store: Unity only.
    public sealed class LoadoutTransferTests
    {
        private string directory;
        private GameConfig config;
        private CollectionService previous;

        [SetUp] public void SetUp()
        {
            directory = Path.Combine(Path.GetTempPath(), "loadout-transfer-" + Guid.NewGuid().ToString("N"));
            config = AssetDatabase.LoadAssetAtPath<GameConfig>("Assets/Config/GameConfig.asset");
            Assert.IsNotNull(config);
            var collection = new CollectionService(new DeckRules(config.collectionDeckCatalog, config.collectionResearchCatalog),
                new CollectionProfileStore(directory), new CollectionProfile());
            Assert.IsTrue(collection.InitializeStarters(out string error), error);
            previous = ProgressionContext.Collection;
            SetCollection(collection);
        }

        [TearDown] public void TearDown()
        {
            SetCollection(previous);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        private static void SetCollection(CollectionService c) =>
            typeof(ProgressionContext).GetProperty(nameof(ProgressionContext.Collection)).SetValue(null, c);

        private static string Rows(SavedDeck d) => string.Join(";",
            new[] { d.mainCards, d.equipment, d.mutators }.Select(list =>
                string.Join(",", list.OrderBy(e => e.cardKey, StringComparer.Ordinal).Select(e => e.cardKey + "x" + e.count))));

        [Test] public void RoundTrip()
        {
            foreach (Faction faction in DeckRules.PlayableFactions)
            {
                var draft = new PlayerSetupData { Nickname = "a", IsHuman = true, Faction = faction };
                Assert.IsTrue(LoadoutTransfer.TryBuild(draft, out byte[] bytes, out string deckName, out string error), error);
                Assert.IsTrue(GameSession.BuildLoadout(draft, out MatchLoadout original, out SavedDeck deck, out error), error);
                Assert.That(deckName, Is.EqualTo(deck.name));

                Assert.IsTrue(LoadoutTransfer.TryRead(bytes, config, out MatchLoadout read, out error), error);
                Assert.That(read.Faction, Is.EqualTo(faction));
                Assert.That(Rows(read.CaptureState()), Is.EqualTo(Rows(original.CaptureState())));
            }
        }

        // The host's hook: a deck of another faction than the slot's is not valid there (it cannot be Ready).
        [Test] public void ForeignFactionIsRefusedByTheLobbyHook()
        {
            var draft = new PlayerSetupData { Nickname = "a", IsHuman = true, Faction = Faction.Ashen };
            Assert.IsTrue(LoadoutTransfer.TryBuild(draft, out byte[] bytes, out _, out string error), error);
            var hooks = new GameLobbyRuleHooks(config);
            Assert.IsTrue(hooks.ValidateLoadout(bytes, (int)Faction.Ashen, out string deckName));
            Assert.That(deckName, Is.Not.Empty);
            Assert.IsFalse(hooks.ValidateLoadout(bytes, (int)Faction.IronConcord, out _));
        }

        [Test] public void GarbageIsNotADeck()
        {
            Assert.IsFalse(LoadoutTransfer.TryRead(System.Text.Encoding.UTF8.GetBytes("{\"faction\":"), config, out var loadout, out string error));
            Assert.That(loadout, Is.Null);
            Assert.That(error, Is.Not.Empty);
            Assert.IsFalse(LoadoutTransfer.TryRead(null, config, out _, out _));
        }
    }
}
#endif
