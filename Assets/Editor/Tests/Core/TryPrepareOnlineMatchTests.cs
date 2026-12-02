#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.IO;
using Game.Cards;
using Game.Core;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Progression;
using NUnit.Framework;
using UnityEditor;

namespace Game.EditorTests
{
    // S09: an online start keeps the host's ids and match id; humans get their quota, the host resolves AI decks.
    // Unity asset integration (GameConfig, catalogs) with an isolated collection store: Unity only.
    public sealed class TryPrepareOnlineMatchTests
    {
        private string directory;
        private GameConfig config;
        private CollectionService previous;
        private List<PlayerSetupData> previousPlayers;

        [SetUp] public void SetUp()
        {
            directory = Path.Combine(Path.GetTempPath(), "online-prepare-" + Guid.NewGuid().ToString("N"));
            config = AssetDatabase.LoadAssetAtPath<GameConfig>("Assets/Config/GameConfig.asset");
            Assert.IsNotNull(config);
            var collection = new CollectionService(new DeckRules(config.collectionDeckCatalog, config.collectionResearchCatalog),
                new CollectionProfileStore(directory), new CollectionProfile());
            Assert.IsTrue(collection.InitializeStarters(out string error), error);
            previous = ProgressionContext.Collection;
            previousPlayers = GameSession.Players;
            SetCollection(collection);
        }

        [TearDown] public void TearDown()
        {
            GameSession.ClearMatch();
            NetMatchContext.End();
            GameSession.Players = previousPlayers;
            SetCollection(previous);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        private static void SetCollection(CollectionService c) =>
            typeof(ProgressionContext).GetProperty(nameof(ProgressionContext.Collection)).SetValue(null, c);

        private static PlayerSetupData Human(string id, Faction faction, PlayerControl control)
        {
            var p = new PlayerSetupData { PlayerId = id, Nickname = id, Faction = faction, Control = control };
            var draft = new PlayerSetupData { Nickname = id, IsHuman = true, Faction = faction };
            Assert.IsTrue(GameSession.BuildLoadout(draft, out MatchLoadout loadout, out _, out string error), error);
            p.MatchLoadout = loadout;
            return p;
        }

        [Test] public void KeepsIdsAndMatchId()
        {
            var roster = new List<PlayerSetupData>
            {
                Human("host", Faction.IronConcord, PlayerControl.LocalHuman),
                Human("guest", Faction.Ashen, PlayerControl.RemoteHuman),
                new PlayerSetupData { PlayerId = "ai", Nickname = "ai", Faction = Faction.IronConcord, Control = PlayerControl.Ai },
            };
            NetMatchContext.Begin("m1", "host", new Dictionary<string, NetPeerId>(), isHost: true);

            Assert.IsTrue(GameSession.TryPrepareOnlineMatch(roster, config, "m1", out string error), error);

            Assert.That(GameSession.MatchId, Is.EqualTo("m1"));
            Assert.That(GameSession.Players, Is.SameAs(roster));
            Assert.That(new[] { roster[0].PlayerId, roster[1].PlayerId, roster[2].PlayerId }, Is.EqualTo(new[] { "host", "guest", "ai" }));
            Assert.That(roster[0].BlueprintQuota, Is.Not.Null);
            Assert.That(roster[1].BlueprintQuota, Is.Not.Null);
            Assert.That(roster[1].Control, Is.EqualTo(PlayerControl.RemoteHuman));
            Assert.That(roster[2].BlueprintQuota, Is.Null);
            Assert.That(roster[2].AiDeckName, Is.Not.Null, "the host resolves an AI deck");
            Assert.That(roster[2].AiBlueprints, Is.Not.Null);
            Assert.That(GameSession.Stage, Is.EqualTo(MatchSessionStage.Prepared));
        }

        [Test] public void ClientKeepsTheHostsAiDeckAndRefusesAForeignDeck()
        {
            var ai = new PlayerSetupData { PlayerId = "ai", Nickname = "ai", Faction = Faction.IronConcord,
                Control = PlayerControl.Ai, AiDeckName = "From the host" };
            var roster = new List<PlayerSetupData> { Human("host", Faction.IronConcord, PlayerControl.RemoteHuman),
                Human("me", Faction.Ashen, PlayerControl.LocalHuman), ai };
            NetMatchContext.Begin("m2", "me", new Dictionary<string, NetPeerId>(), isHost: false);

            Assert.IsTrue(GameSession.TryPrepareOnlineMatch(roster, config, "m2", out string error), error);
            Assert.That(ai.AiDeckName, Is.EqualTo("From the host"), "a client does not re-pick the host's AI deck");

            roster[1].Faction = Faction.IronConcord;   // the deck is still the Ashen one
            Assert.IsFalse(GameSession.TryPrepareOnlineMatch(roster, config, "m3", out error));
            Assert.That(error, Is.Not.Empty);
            Assert.That(GameSession.MatchId, Is.EqualTo("m2"), "a refused start commits nothing");
        }
    }
}
#endif
