#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Multiplayer;
using Game.Net;
using Game.Net.Chat;
using Game.Terrain;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S07: the lobby browser's logic (the fakes are shared with LobbyRoomControllerTests, S08) over a fake platform (Loopback transports, lobbies in memory). The build hash
    // (Application.version, the content manifest) and the chat mute list (PlayerPrefs) need the engine: Unity only.
    public sealed class LobbyControllerTests
    {
        private const string HostAddress = "host";

        // Lobbies shared by the fake platforms of one test, filtered like the Dev and Steam services.
        internal sealed class MemoryLobbies : ILobbyService
        {
            public readonly Dictionary<string, LobbyInfo> Lobbies = new Dictionary<string, LobbyInfo>();
            public string CreateError;
            public Func<string> ListenAddress = () => null;
            private int nextId;

            public event Action<string> JoinRequestedExternally { add { } remove { } }

            public void Create(LobbyCreateRequest request, Action<bool, string, string> done)
            {
                if (CreateError != null) { done(false, null, CreateError); return; }
                Dictionary<string, string> d = request.Data;
                string id = "L" + (++nextId);
                Lobbies[id] = new LobbyInfo
                {
                    Id = id, Name = d["name"], HostName = d["host"], Map = d["map"], Biome = d["biome"],
                    BuildHash = d["ver"], HostAddress = ListenAddress(),
                    Players = int.Parse(d["players"]), Max = int.Parse(d["max"]), TimerSeconds = int.Parse(d["timer"]),
                    HasPassword = d["pwd"] == "1", InGame = d["state"] == "ingame",
                };
                done(true, id, null);
            }

            public void Search(LobbySearchFilter filter, Action<IReadOnlyList<LobbyInfo>, string> done) =>
                done(Lobbies.Values.Where(l => (string.IsNullOrEmpty(filter.BuildHash) || filter.BuildHash == l.BuildHash)
                    && (filter.ShowPassworded || !l.HasPassword) && (filter.ShowFull || l.Players < l.Max)).ToList(), null);

            public void Join(string lobbyId, Action<bool, LobbyInfo, string> done)
            {
                if (Lobbies.TryGetValue(lobbyId, out LobbyInfo info)) done(true, info, null);
                else done(false, null, "The lobby is no longer available.");
            }

            public void Leave() { }
            public readonly Dictionary<string, string> Data = new Dictionary<string, string>();
            public LobbyVisibility? Visibility;
            public int MemberLimit;
            public void SetData(string key, string value) => Data[key] = value;
            public void SetVisibility(LobbyVisibility visibility) => Visibility = visibility;
            public void SetMemberLimit(int maxMembers) => MemberLimit = maxMembers;
            public bool ShowInviteDialog() => false;
            public string GetData(string key) => null;
            public void Tick() { }
        }

        internal sealed class FakeIdentity : IPlatformIdentity
        {
            public NetPeerId LocalPeer { get; set; }
            public string DisplayName { get; set; }
            public object TryGetAvatar(NetPeerId peer) => null;
        }

        internal sealed class FakePlatform : INetPlatform
        {
            private readonly LoopbackNetwork network;
            private readonly FakeIdentity identity;
            private int transports;
            public LoopbackTransport LastTransport;

            public FakePlatform(LoopbackNetwork network, MemoryLobbies lobbies, ulong peer, string name)
            {
                this.network = network;
                Lobbies = lobbies;
                identity = new FakeIdentity { LocalPeer = new NetPeerId(peer), DisplayName = name };
            }

            public Func<ITransport> TransportOverride;

            public string Name => "fake";
            public IPlatformIdentity Identity => identity;
            public ILobbyService Lobbies { get; }
            public bool TryInitialize(out string error) { error = null; return true; }
            public ITransport CreateTransport() => TransportOverride != null ? TransportOverride()
                : LastTransport = network.Create("p" + identity.LocalPeer.Value + "-" + (++transports), identity.LocalPeer);
            public void Tick() { }
            public void Shutdown() { }
        }

        private LoopbackNetwork network;
        private MemoryLobbies lobbies;
        private FakePlatform platform;
        private long now;

        [SetUp] public void SetUp()
        {
            MultiplayerServices.Shutdown();
            ForgetLaunchLobby();
            network = new LoopbackNetwork();
            lobbies = new MemoryLobbies();
            platform = new FakePlatform(network, lobbies, 7, "Client");
            now = 1_000;
        }

        [TearDown] public void TearDown()
        {
            MultiplayerServices.Shutdown();
            ForgetLaunchLobby();
        }

        // The "used once per process" flag outlives Shutdown on purpose; tests start from a fresh process state.
        private static void ForgetLaunchLobby() =>
            typeof(MultiplayerServices).GetField("launchLobbyTaken", BindingFlags.Static | BindingFlags.NonPublic)
                .SetValue(null, false);

        private LobbyController Controller()
        {
            MultiplayerServices.Initialize(platform, null, tickRunner: false);
            return new LobbyController(platform, () => now);
        }

        private static CreateLobbyOptions Options(string password) => new CreateLobbyOptions
        {
            Name = "Room", Visibility = LobbyVisibility.Public, Password = password, MaxSlots = 3,
            MapSize = MapSize.Large, Biome = Biome.Desert, TurnTimerSeconds = 300,
        };

        // A host outside the services (they hold one session), listening at HostAddress, with a lobby to join.
        private HostSession RemoteHost(string password, out LobbyInfo lobby)
        {
            var codec = new NetMessageCodec();
            NetMessages.RegisterAll(codec);
            var host = new HostSession(network.Create(HostAddress, new NetPeerId(1)), codec, new NetPeerId(1), "Host");
            host.Start(password == null ? null : LobbyController.PasswordHash(password), 4, NetBuildInfo.Hash);
            lobby = new LobbyInfo { Id = "R1", Name = "Remote", HostAddress = HostAddress, Players = 1, Max = 4,
                HasPassword = password != null, BuildHash = NetBuildInfo.Short16 };
            lobbies.Lobbies[lobby.Id] = lobby;
            return host;
        }

        private static void Pump(LobbyController controller, HostSession host, Func<bool> until)
        {
            for (int i = 0; i < 50 && !until(); i++)
            {
                host?.Tick(MultiplayerServices.NowMs());
                MultiplayerServices.Tick();
                controller.Tick();
            }
        }

        [Test] public void CreateThenSearchFinds()
        {
            LobbyController controller = Controller();
            lobbies.ListenAddress = () => platform.LastTransport.Address;
            bool? created = null;
            controller.Create(Options("secret"), (ok, error) => created = ok);
            Assert.That(created, Is.True);
            Assert.That(MultiplayerServices.Host, Is.Not.Null);
            Assert.That(ChatBridge.Service, Is.Not.Null.And.Property(nameof(ChatService.IsHost)).True);

            IReadOnlyList<LobbyInfo> found = null;
            controller.Search(new LobbySearchFilter { ShowFull = false, ShowPassworded = true }, (list, error) => found = list);

            Assert.That(found, Has.Count.EqualTo(1));
            LobbyInfo lobby = found[0];
            Assert.That(lobby.HasPassword, Is.True);
            Assert.That(lobby.Name, Is.EqualTo("Room"));
            Assert.That(lobby.HostName, Is.EqualTo("Client"));
            Assert.That(lobby.BuildHash, Is.EqualTo(NetBuildInfo.Short16));
            Assert.That(lobby.Max, Is.EqualTo(3));
            Assert.That(lobby.Map, Is.EqualTo("Large"));
            Assert.That(lobby.TimerSeconds, Is.EqualTo(300));
            Assert.That(lobby.HostAddress, Is.EqualTo(platform.LastTransport.Address));

            Assert.That(controller.HostedLobbyId, Is.EqualTo(lobby.Id), "the browser must not offer to join its own lobby");

            controller.Search(new LobbySearchFilter { ShowPassworded = false }, (list, error) => found = list);
            Assert.That(found, Is.Empty, "a passworded lobby is hidden by the filter");

            controller.Leave();
            Assert.That(controller.HostedLobbyId, Is.Null);
            Assert.That(MultiplayerServices.Host, Is.Null);
            Assert.That(ChatBridge.Service, Is.Null);
        }

        [Test] public void CreateFailureEndsTheSession()
        {
            LobbyController controller = Controller();
            lobbies.CreateError = "No lobby for you";
            bool? created = null;
            string message = null;
            controller.Create(Options(null), (ok, error) => { created = ok; message = error; });

            Assert.That(created, Is.False);
            Assert.That(message, Is.EqualTo("No lobby for you"));
            Assert.That(MultiplayerServices.Host, Is.Null);
            Assert.That(ChatBridge.Service, Is.Null);
        }

        private sealed class FailingListenTransport : ITransport
        {
            public bool Disposed;
            public bool IsListening => false;
            public void Listen() => throw new InvalidOperationException("port in use");
            public NetConnectionId Connect(string address) => default;
            public void Send(NetConnectionId connection, byte[] frame) { }
            public void Close(NetConnectionId connection, string reason) { }
            public void Poll(List<TransportEvent> into) { }
            public void Dispose() => Disposed = true;
        }

        // A host that cannot listen: the error is reported and the transport the services took is released.
        [Test] public void HostStartFailureReleasesTheTransport()
        {
            LobbyController controller = Controller();
            var transport = new FailingListenTransport();
            platform.TransportOverride = () => transport;
            string message = null;
            controller.Create(Options(null), (ok, error) => message = ok ? null : error);

            Assert.That(message, Does.StartWith("Could not start the lobby").And.Contain("port in use"));
            Assert.That(transport.Disposed, Is.True);
            Assert.That(MultiplayerServices.Host, Is.Null);
            Assert.That(ChatBridge.Service, Is.Null);
            Assert.That(lobbies.Lobbies, Is.Empty);
        }

        [Test] public void WrongPasswordMessage()
        {
            LobbyController controller = Controller();
            HostSession host = RemoteHost("right", out LobbyInfo lobby);
            bool? joined = null;
            string message = null;
            controller.Join(lobby, "wrong", (ok, error) => { joined = ok; message = error; });
            Pump(controller, host, () => joined != null);

            Assert.That(joined, Is.False);
            Assert.That(message, Is.EqualTo("Wrong password"));
            Assert.That(MultiplayerServices.Client, Is.Null, "a refused join leaves the session");
            Assert.That(controller.IsJoining, Is.False);
        }

        [Test] public void HostSilentTimesOut()
        {
            LobbyController controller = Controller();
            RemoteHost(null, out LobbyInfo lobby);   // never ticked: no Welcome ever comes
            bool? joined = null;
            string message = null;
            controller.Join(lobby, null, (ok, error) => { joined = ok; message = error; });
            MultiplayerServices.Tick();
            controller.Tick();
            Assert.That(joined, Is.Null);

            now += 15_001;
            controller.Tick();

            Assert.That(joined, Is.False);
            Assert.That(message, Is.EqualTo("Host is not responding."));
            Assert.That(MultiplayerServices.Client, Is.Null);
        }

        // The host sends ChatHistory right after Welcome; the client's chat must exist before that frame is read.
        [Test] public void JoinKeepsTheHostsChatHistory()
        {
            LobbyController controller = Controller();
            HostSession host = RemoteHost("right", out LobbyInfo lobby);
            var hostChat = new ChatService(host, true, () => now, null, peer => host.Roster.Find(peer)?.Name);
            hostChat.Send("hello before you came");
            bool? joined = null;
            controller.Join(lobby, "right", (ok, error) => joined = ok);
            Pump(controller, host, () => ChatBridge.Service != null && ChatBridge.Service.Visible.Count > 0);

            Assert.That(joined, Is.True);
            Assert.That(MultiplayerServices.Client.State, Is.EqualTo(ClientState.Connected));
            Assert.That(ChatBridge.Service.IsHost, Is.False);
            Assert.That(ChatBridge.Service.Visible.Select(m => m.Text), Does.Contain("hello before you came"));
            hostChat.Detach();
        }

        [Test] public void InGameLobbyIsNotJoined()
        {
            LobbyController controller = Controller();
            string message = null;
            controller.Join(new LobbyInfo { Id = "X", InGame = true }, null, (ok, error) => message = error);
            Assert.That(message, Is.EqualTo("The match has already started."));
            Assert.That(MultiplayerServices.Client, Is.Null);
        }

        [Test] public void LaunchLobbyIsTakenOncePerProcess()
        {
            MultiplayerServices.Initialize(platform, "123", tickRunner: false);
            Assert.That(MultiplayerServices.TakeLaunchLobbyId(), Is.EqualTo("123"));
            Assert.That(MultiplayerServices.TakeLaunchLobbyId(), Is.Null);

            MultiplayerServices.Shutdown();
            MultiplayerServices.Initialize(platform, "123", tickRunner: false);
            Assert.That(MultiplayerServices.LaunchLobbyId, Is.EqualTo("123"));
            Assert.That(MultiplayerServices.TakeLaunchLobbyId(), Is.Null, "returning to the menu must not join again");
        }

        [Test] public void RejectReasonsHaveTheirTexts()
        {
            Assert.That(LobbyController.RejectText(RejectReason.WrongPassword), Is.EqualTo("Wrong password"));
            Assert.That(LobbyController.RejectText(RejectReason.LobbyFull), Is.EqualTo("Lobby is full"));
            Assert.That(LobbyController.RejectText(RejectReason.VersionMismatch), Is.EqualTo("Version mismatch: update the game"));
            Assert.That(LobbyController.RejectText(RejectReason.MatchInProgress), Is.EqualTo("The match has already started."));
        }
    }
}
#endif
