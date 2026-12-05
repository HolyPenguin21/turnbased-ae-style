#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Core;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Terrain;
using NUnit.Framework;
using UnityEditor;

namespace Game.EditorTests
{
    // S08: the lobby room over the services' session (fake platform, Loopback). The build hash, the chat mute list
    // (PlayerPrefs) and the game's catalogs (GameLobbyRuleHooks) need the engine: Unity only.
    public sealed class LobbyRoomControllerTests
    {
        private int remoteHosts;
        private LoopbackNetwork network;
        private LobbyControllerTests.MemoryLobbies lobbies;
        private LobbyControllerTests.FakePlatform platform;
        private GameLobbyRuleHooks hooks;
        private readonly List<ClientSession> clients = new List<ClientSession>();
        private readonly Dictionary<ulong, LoopbackTransport> transports = new Dictionary<ulong, LoopbackTransport>();
        private NetMessageCodec codec;

        [SetUp] public void SetUp()
        {
            MultiplayerServices.Shutdown();
            network = new LoopbackNetwork();
            lobbies = new LobbyControllerTests.MemoryLobbies();
            platform = new LobbyControllerTests.FakePlatform(network, lobbies, 1, "Host");
            lobbies.ListenAddress = () => platform.LastTransport.Address;
            var config = AssetDatabase.LoadAssetAtPath<GameConfig>("Assets/Config/GameConfig.asset");
            Assert.IsNotNull(config);
            hooks = new GameLobbyRuleHooks(config);
            codec = new NetMessageCodec();
            NetMessages.RegisterAll(codec);
            clients.Clear();
            transports.Clear();
            MultiplayerServices.Initialize(platform, null, tickRunner: false);
            typeof(MultiplayerServices).GetField("launchLobbyTaken", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, false);
        }

        [TearDown] public void TearDown() => MultiplayerServices.Shutdown();

        private static CreateLobbyOptions Options(int slots = 4, string password = null) => new CreateLobbyOptions
        {
            Name = "Room", Visibility = LobbyVisibility.Public, Password = password, MaxSlots = slots,
            MapSize = MapSize.Medium, Biome = Biome.Arid, TurnTimerSeconds = 0,
        };

        private LobbyRoomController HostRoom(CreateLobbyOptions options, out LobbyController controller)
        {
            controller = new LobbyController(platform, MultiplayerServices.NowMs);
            bool? created = null;
            controller.Create(options, (ok, error) => created = ok);
            Assert.That(created, Is.True);
            return new LobbyRoomController(controller, hooks, options);
        }

        private ClientSession Client(ulong peer, string password = null)
        {
            LoopbackTransport transport = network.Create("c" + peer, new NetPeerId(peer));
            transports[peer] = transport;
            var client = new ClientSession(transport, codec, NetBuildInfo.Hash);
            client.Connect(platform.LastTransport.Address, "P" + peer,
                password == null ? null : LobbyController.PasswordHash(password), null, default);
            clients.Add(client);
            return client;
        }

        private void Pump(HostSession remoteHost = null, LobbyRoomController room = null)
        {
            for (int i = 0; i < 6; i++)
            {
                remoteHost?.Tick(MultiplayerServices.NowMs());
                MultiplayerServices.Tick();
                foreach (ClientSession c in clients) c.Tick(MultiplayerServices.NowMs());
                room?.Tick();
            }
        }

        [Test] public void HostSeatsJoinersAndPublishes()
        {
            LobbyRoomController room = HostRoom(Options(), out _);
            Assert.That(room.State.Slots[0].Kind, Is.EqualTo(LobbySlotKind.Human));
            Assert.That(room.State.Slots[0].Name, Is.EqualTo("Host"));
            ClientSession a = Client(2);
            LobbyState seen = null;
            a.Subscribe<LobbyStateMsg>((m, _) => seen = m.State.ToState());
            Pump();
            Assert.That(a.State, Is.EqualTo(ClientState.Connected));
            Assert.That(room.State.Slots[1].Peer, Is.EqualTo(new NetPeerId(2)));
            Assert.That(seen, Is.Not.Null);
            Assert.That(seen.Slots[1].Name, Is.EqualTo("P2"));
            Assert.That(seen.Slots[1].ColorIndex, Is.Not.EqualTo(seen.Slots[0].ColorIndex));
            Assert.That(lobbies.Data["players"], Is.EqualTo("2"));
            Assert.That(lobbies.Data["max"], Is.EqualTo("4"));
        }

        [Test] public void ClientIntentIsAppliedOrSentBack()
        {
            LobbyRoomController room = HostRoom(Options(), out _);
            ClientSession a = Client(2);
            int states = 0;
            a.Subscribe<LobbyStateMsg>((m, _) => states++);
            Pump();
            int before = states;
            a.Send(LobbyIntentMsg.From(new LobbyIntent { Kind = LobbyIntentKind.SetColor, SlotIndex = 1,
                IntValue = room.State.Slots[0].ColorIndex }));
            Pump();
            Assert.That(room.State.Slots[1].ColorIndex, Is.Not.EqualTo(room.State.Slots[0].ColorIndex));
            Assert.That(states, Is.EqualTo(before + 1), "a refused action gets the state back");
            a.Send(LobbyIntentMsg.From(new LobbyIntent { Kind = LobbyIntentKind.SetFaction, SlotIndex = 1, IntValue = (int)Faction.Ashen }));
            a.Send(LobbyIntentMsg.From(new LobbyIntent { Kind = LobbyIntentKind.AddAi, SlotIndex = 2 }));
            Pump();
            Assert.That(room.State.Slots[1].Faction, Is.EqualTo((int)Faction.Ashen));
            Assert.That(room.State.Slots[2].Kind, Is.EqualTo(LobbySlotKind.Open), "only the host adds AI");
        }

        [Test] public void AiAndClosedSlotsFillTheSession()
        {
            LobbyRoomController room = HostRoom(Options(slots: 3), out _);
            Assert.That(room.State.Slots[3].Kind, Is.EqualTo(LobbySlotKind.Closed));
            Assert.IsTrue(room.Send(new LobbyIntent { Kind = LobbyIntentKind.AddAi, SlotIndex = 2 }, out string error), error);
            Assert.That(MultiplayerServices.Host.MaxMembers, Is.EqualTo(2));
            Assert.That(lobbies.MemberLimit, Is.EqualTo(3));
            ClientSession a = Client(2), b = Client(3);
            Pump();
            Assert.That(a.State, Is.EqualTo(ClientState.Connected));
            Assert.That(b.State, Is.EqualTo(ClientState.Rejected));
            Assert.That(b.RejectedReason, Is.EqualTo(RejectReason.LobbyFull));
            Assert.That(lobbies.Data["players"], Is.EqualTo("3"));
        }

        [Test] public void KickAndLossFreeTheSeat()
        {
            LobbyRoomController room = HostRoom(Options(), out _);
            ClientSession a = Client(2), b = Client(3);
            Pump();
            Assert.IsTrue(room.Send(new LobbyIntent { Kind = LobbyIntentKind.Kick, SlotIndex = 1 }, out string error), error);
            Pump();
            Assert.That(a.State, Is.EqualTo(ClientState.Rejected));
            Assert.That(a.RejectedReason, Is.EqualTo(RejectReason.Kicked));
            Assert.That(room.State.Slots[1].Kind, Is.EqualTo(LobbySlotKind.Open));

            transports[3].Dispose();   // b drops without a goodbye
            Pump();
            Assert.That(room.State.Slots[2].Kind, Is.EqualTo(LobbySlotKind.Open));
            Assert.That(MultiplayerServices.Host.Roster.Find(new NetPeerId(3)), Is.Null, "a lost member does not keep its seat");
            Assert.That(MultiplayerServices.Host.MaxMembers, Is.EqualTo(4));
        }

        [Test] public void HostQuittingTheGameTellsEveryoneTheHostLeft()
        {
            HostRoom(Options(), out _);
            ClientSession a = Client(2);
            bool hostLeft = false, lost = false;
            a.HostLeft += () => hostLeft = true;
            a.ConnectionLost += () => lost = true;
            Pump();
            MultiplayerServices.QuitWithGoodbye();   // OnApplicationQuit
            Assert.That(MultiplayerServices.IsInitialized, Is.False);
            Pump();
            Assert.That(hostLeft, Is.True, "not a dropped connection the client would reconnect to");
            Assert.That(lost, Is.False);
        }

        [Test] public void HostLeaveTellsEveryoneTheHostLeft()
        {
            LobbyRoomController room = HostRoom(Options(), out LobbyController controller);
            ClientSession a = Client(2);
            bool hostLeft = false, lost = false;
            a.HostLeft += () => hostLeft = true;
            a.ConnectionLost += () => lost = true;
            Pump();
            room.Leave();
            Assert.That(MultiplayerServices.Host, Is.Null);
            Assert.That(controller.HostedLobbyId, Is.Null);
            Pump();
            Assert.That(hostLeft, Is.True);
            Assert.That(lost, Is.False);
            Assert.That(room.IsOpen, Is.False);
        }

        [Test] public void SettingsChangeThePasswordAndClearReady()
        {
            LobbyRoomController room = HostRoom(Options(), out _);
            var settings = room.State.Settings.Clone();
            settings.MapSize = (int)MapSize.Large;
            settings.Visibility = LobbyVisibility.FriendsOnly;
            Assert.IsTrue(room.ChangeSettings(settings, "pw", out string error), error);
            Assert.That(room.State.Settings.HasPassword, Is.True);
            Assert.That(lobbies.Data["pwd"], Is.EqualTo("1"));
            Assert.That(lobbies.Data["map"], Is.EqualTo("Large"));
            Assert.That(lobbies.Visibility, Is.EqualTo(LobbyVisibility.FriendsOnly));
            ClientSession guest = Client(2), friend = Client(3, "pw");
            Pump();
            Assert.That(guest.RejectedReason, Is.EqualTo(RejectReason.WrongPassword));
            Assert.That(friend.State, Is.EqualTo(ClientState.Connected));

            settings.Visibility = LobbyVisibility.InviteOnly;
            Assert.IsTrue(room.ChangeSettings(settings, "pw", out error), error);
            Assert.That(room.State.Settings.HasPassword, Is.False, "an invite-only lobby has no password");
            Assert.That(room.Password, Is.Null);
        }

        // The client side: a remote host outside the services; the room leaves politely and closes on the host's events.
        private HostSession RemoteHost(out LobbyController controller, out LobbyRoomController room)
        {
            string address = "remote-host-" + (++remoteHosts);
            var host = new HostSession(network.Create(address, new NetPeerId(9)), codec, new NetPeerId(9), "Remote");
            host.Start(null, 4, NetBuildInfo.Hash);
            var info = new LobbyInfo { Id = address, Name = "Remote", HostAddress = address, Players = 1, Max = 4,
                BuildHash = NetBuildInfo.Short16 };
            lobbies.Lobbies[info.Id] = info;
            controller = new LobbyController(platform, MultiplayerServices.NowMs);
            LobbyController c = controller;
            LobbyRoomController opened = null;
            controller.Join(info, null, (ok, error) => { if (ok) opened = new LobbyRoomController(c, hooks, null); });
            for (int i = 0; i < 20 && opened == null; i++) { host.Tick(MultiplayerServices.NowMs()); MultiplayerServices.Tick(); controller.Tick(); }
            Assert.That(opened, Is.Not.Null);
            room = opened;
            return host;
        }

        [Test] public void ClientLeavesPolitelyAndSeesTheState()
        {
            HostSession host = RemoteHost(out _, out LobbyRoomController room);
            var state = LobbyState.Create(new LobbySettings { Name = "Remote", MaxSlots = 4 });
            host.Broadcast(LobbyStateMsg.From(state));
            Pump(host, room);
            Assert.That(room.State, Is.Not.Null);
            Assert.That(room.State.Settings.Name, Is.EqualTo("Remote"));
            NetPeerId left = NetPeerId.None, lost = NetPeerId.None;
            host.MemberLeft += p => left = p;
            host.MemberLost += p => lost = p;
            room.Leave();
            Assert.That(MultiplayerServices.Client, Is.Null);
            Pump(host);
            Assert.That(left, Is.EqualTo(new NetPeerId(1)));
            Assert.That(lost, Is.EqualTo(NetPeerId.None));
        }

        [Test] public void ClientRoomClosesWhenTheHostLeavesOrKicks()
        {
            HostSession host = RemoteHost(out _, out LobbyRoomController room);
            string closed = null;
            room.Closed += reason => closed = reason;
            host.Broadcast(new Disconnect { Reason = DisconnectReason.HostLeft });
            Pump(host, room);
            Assert.That(closed, Is.EqualTo(LobbyRoomController.HostClosedText));
            Assert.That(MultiplayerServices.Client, Is.Null);

            host = RemoteHost(out _, out room);
            closed = null;
            room.Closed += reason => closed = reason;
            host.Kick(new NetPeerId(1), "bye");
            Pump(host, room);
            Assert.That(closed, Is.EqualTo(LobbyRoomController.KickedText));
        }

        // S09: Start hands the session to the match; a launch that sent nothing leaves the room as it was.
        [Test] public void StartHandsTheSessionToTheMatch()
        {
            LobbyRoomController room = HostRoom(Options(), out _);
            Assert.IsTrue(room.Send(new LobbyIntent { Kind = LobbyIntentKind.AddAi, SlotIndex = 1 }, out string error), error);
            Assert.That(room.TryStart(_ => true), Is.False, "the host is not ready");
            room.State.Slots[0].DeckValid = true;
            room.State.Slots[0].Ready = true;
            LobbyState launched = null;
            Assert.That(room.TryStart(lobby => { launched = lobby; return false; }), Is.False);
            Assert.That(launched, Is.SameAs(room.State), "the launch reads the host's own state (with the decks)");
            Assert.That(room.IsOpen, Is.True, "nothing was sent: the room goes on");
            Assert.That(room.TryStart(_ => true), Is.True);
            Assert.That(room.IsOpen, Is.False);
            Assert.That(MultiplayerServices.Host, Is.Not.Null, "the match keeps the session");
            ClientSession a = Client(2);
            Pump(room: room);
            Assert.That(room.State.SlotOf(new NetPeerId(2)), Is.Null, "nobody is seated after the start");
        }

        [Test] public void ClientRoomGoesIdleOnMatchStart()
        {
            HostSession host = RemoteHost(out _, out LobbyRoomController room);
            MatchStart started = null;
            string closed = null;
            room.MatchStarting += m => started = m;
            room.Closed += reason => closed = reason;
            host.Broadcast(new MatchStart { MatchId = "m1", Roster = new RosterPlayerDto[0] });
            Pump(host, room);
            Assert.That(started?.MatchId, Is.EqualTo("m1"));
            Assert.That(room.IsOpen, Is.False);
            Assert.That(MultiplayerServices.Client, Is.Not.Null, "the room did not leave the session");
            host.Broadcast(new Disconnect { Reason = DisconnectReason.HostLeft });
            Pump(host, room);
            Assert.That(closed, Is.Null, "the match, not the room, answers the host from now on");
        }
    }
}
#endif
