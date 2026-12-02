#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Game.Cards;
using Game.Core;
using Game.Map;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Progression;
using Game.Setup;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.EditorTests
{
    // S09: the room becomes one roster on every machine; the host waits for every client's map before placement.
    // Unity asset integration (GameConfig, catalogs, decks) with an isolated collection store: Unity only.
    public sealed class OnlineRosterTests
    {
        private string directory;
        private GameConfig config;
        private CollectionService previous;

        [SetUp] public void SetUp()
        {
            directory = Path.Combine(Path.GetTempPath(), "online-roster-" + Guid.NewGuid().ToString("N"));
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
            CitadelSetupController.AuthorityOverride = null;
            SetCollection(previous);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        private static void SetCollection(CollectionService c) =>
            typeof(ProgressionContext).GetProperty(nameof(ProgressionContext.Collection)).SetValue(null, c);

        private static byte[] Deck(Faction faction)
        {
            var draft = new PlayerSetupData { Nickname = "d", IsHuman = true, Faction = faction };
            Assert.IsTrue(LoadoutTransfer.TryBuild(draft, out byte[] bytes, out _, out string error), error);
            return bytes;
        }

        private static LobbySlot Human(int index, ulong peer, Faction faction, int color) => new LobbySlot
        {
            Index = index, Kind = LobbySlotKind.Human, Peer = new NetPeerId(peer), Name = "P" + peer,
            Faction = (int)faction, ColorIndex = color, DeckValid = true, Ready = true, LoadoutBytes = Deck(faction),
        };

        private LobbyState Lobby()
        {
            var state = LobbyState.Create(new LobbySettings { Name = "Room", MaxSlots = 4, MapSize = 6 });
            state.Slots[0] = Human(0, 1, Faction.IronConcord, 0);
            state.Slots[1] = new LobbySlot { Index = 1, Kind = LobbySlotKind.Ai, Name = "Bot", Faction = (int)Faction.Random, ColorIndex = 1 };
            state.Slots[2] = Human(2, 3, Faction.Ashen, 2);
            return state;
        }

        [Test] public void RandomResolvedIdsUnique()
        {
            Assert.IsTrue(OnlineMatchLauncher.TryBuildRoster(Lobby(), config, new System.Random(5),
                out List<PlayerSetupData> roster, out string error), error);
            Assert.That(roster.Count, Is.EqualTo(3));
            Assert.That(roster.Any(p => p.Faction == Faction.Random), Is.False);
            Assert.That(roster.Select(p => p.PlayerId).Distinct().Count(), Is.EqualTo(3));
            Assert.That(roster.Select(p => p.Control),
                Is.EqualTo(new[] { PlayerControl.LocalHuman, PlayerControl.Ai, PlayerControl.RemoteHuman }));
            Assert.That(roster[1].AiDeckName, Is.Not.Null, "the host picks the AI's authored deck");
            Assert.That(roster[0].MatchLoadout.Faction, Is.EqualTo(Faction.IronConcord));
            Assert.That(roster[2].MatchLoadout.Faction, Is.EqualTo(Faction.Ashen));
        }

        [Test] public void EveryMachineReadsTheSameRosterWithItsOwnSeat()
        {
            LobbyState lobby = Lobby();
            Assert.IsTrue(OnlineMatchLauncher.TryBuildRoster(lobby, config, new System.Random(5),
                out List<PlayerSetupData> roster, out string error), error);
            var start = new MatchStart { MatchId = "m", Roster = OnlineMatchLauncher.ToDtos(roster, lobby) };
            Assert.That(start.Roster[1].LoadoutBytes, Is.Null, "an AI has no collection deck online");

            Assert.IsTrue(OnlineMatchLauncher.TryReadRoster(start, config, new NetPeerId(3),
                out List<PlayerSetupData> client, out error), error);
            Assert.That(client.Select(p => p.PlayerId), Is.EqualTo(roster.Select(p => p.PlayerId)));
            Assert.That(client.Select(p => p.Faction), Is.EqualTo(roster.Select(p => p.Faction)));
            Assert.That(client.Select(p => p.Control),
                Is.EqualTo(new[] { PlayerControl.RemoteHuman, PlayerControl.Ai, PlayerControl.LocalHuman }));
            Assert.That(client[1].AiDeckName, Is.EqualTo(roster[1].AiDeckName));
            Assert.That(client[2].MatchLoadout.Faction, Is.EqualTo(Faction.Ashen));

            Assert.IsFalse(OnlineMatchLauncher.TryReadRoster(start, config, new NetPeerId(42), out _, out error),
                "a machine without a seat does not start");
        }

        [Test] public void HostWaitsForEveryMapAndStopsOnAMismatch()
        {
            var kit = new SessionTestKit();
            ClientSession a = kit.Join(2), b = kit.Join(3);
            var layout = new HexMapLayout { FieldRadius = 6 };
            var authority = new OnlineSetupAuthority(kit.Host, null, "m", "h", new[] { new NetPeerId(2), new NetPeerId(3) });
            CitadelSetupController.AuthorityOverride = authority;
            int begun = 0;
            authority.OnSetupReady(null, layout, () => begun++);
            a.Send(new MatchStartAck { MatchId = "m", LayoutHash = OnlineSetupAuthority.LayoutHash(layout) });
            b.Send(new MatchStartAck { MatchId = "other", LayoutHash = OnlineSetupAuthority.LayoutHash(layout) });
            kit.Pump();
            Assert.That(begun, Is.Zero, "an ack of another match does not count");
            b.Send(new MatchStartAck { MatchId = "m", LayoutHash = OnlineSetupAuthority.LayoutHash(layout) });
            kit.Pump();
            Assert.That(begun, Is.EqualTo(1));

            var mismatch = new OnlineSetupAuthority(kit.Host, null, "m2", "h", new[] { new NetPeerId(2) });
            CitadelSetupController.AuthorityOverride = mismatch;
            MatchAborted aborted = null;
            a.Subscribe<MatchAborted>((m, _) => aborted = m);
            mismatch.OnSetupReady(null, layout, () => begun++);
            a.Send(new MatchStartAck { MatchId = "m2", LayoutHash = OnlineSetupAuthority.LayoutHash(new HexMapLayout { FieldRadius = 7 }) });
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("differs from the host's"));
            kit.Pump();
            Assert.That(begun, Is.EqualTo(1), "a different map never starts the placement");
            Assert.That(aborted?.Text, Is.EqualTo(OnlineSetupAuthority.MismatchText));
        }
    }
}
#endif
