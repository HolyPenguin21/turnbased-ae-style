#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.IO;
using Game.Net;
using Game.Net.Dev;
using NUnit.Framework;

namespace Game.EditorTests
{
    // Each test has its own lobby directory under the temp folder, deleted in TearDown.
    public sealed class DevLobbyServiceTests
    {
        private sealed class Identity : IPlatformIdentity
        {
            public NetPeerId LocalPeer { get; set; }
            public string DisplayName { get; set; }
            public object TryGetAvatar(NetPeerId peer) => null;
        }

        private string directory;
        private long now;

        [SetUp]
        public void SetUp()
        {
            directory = Path.Combine(Path.GetTempPath(), "rustmarch-dev-lobby-tests-" + Guid.NewGuid().ToString("N"));
            now = 1_000_000;
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }

        private DevLobbyService Service(ulong peer, string name = "Alice") =>
            new DevLobbyService(directory, new Identity { LocalPeer = new NetPeerId(peer), DisplayName = name }, () => now);

        private static LobbyCreateRequest Request(string name = "Alice's game", bool password = false) =>
            new LobbyCreateRequest
            {
                Name = name,
                Visibility = LobbyVisibility.Public,
                MaxMembers = 3,
                Data = new Dictionary<string, string>
                {
                    ["game"] = "rustmarch", ["ver"] = "0123456789abcdef", ["name"] = name, ["host"] = "Alice",
                    ["players"] = "1", ["max"] = "3", ["map"] = "Medium", ["biome"] = "Desert", ["timer"] = "120",
                    ["pwd"] = password ? "1" : "0", ["state"] = "lobby",
                },
            };

        private static string Create(DevLobbyService service, LobbyCreateRequest request)
        {
            string id = null;
            service.Create(request, (ok, lobbyId, error) =>
            {
                Assert.That(ok, Is.True, error);
                id = lobbyId;
            });
            Assert.That(id, Is.Not.Null.And.Not.Empty);
            return id;
        }

        private static IReadOnlyList<LobbyInfo> Search(DevLobbyService service, LobbySearchFilter filter = null)
        {
            IReadOnlyList<LobbyInfo> found = null;
            service.Search(filter ?? new LobbySearchFilter { ShowFull = true, ShowPassworded = true },
                (list, error) => { Assert.That(error, Is.Null); found = list; });
            return found;
        }

        [Test]
        public void CreateThenSearch()
        {
            string id = Create(Service(7), Request("A = B \\ C"));

            IReadOnlyList<LobbyInfo> found = Search(Service(8, "Bob"), new LobbySearchFilter { BuildHash = "0123456789abcdef" });
            Assert.That(found, Has.Count.EqualTo(1), "another instance sees the lobby through the shared directory");
            LobbyInfo info = found[0];
            Assert.That(info.Id, Is.EqualTo(id));
            Assert.That(info.Name, Is.EqualTo("A = B \\ C"), "'=' and '\\' survive the file format");
            Assert.That(info.HostName, Is.EqualTo("Alice"));
            Assert.That(info.BuildHash, Is.EqualTo("0123456789abcdef"));
            Assert.That(info.Map, Is.EqualTo("Medium"));
            Assert.That(info.Biome, Is.EqualTo("Desert"));
            Assert.That(info.Players, Is.EqualTo(1));
            Assert.That(info.Max, Is.EqualTo(3));
            Assert.That(info.TimerSeconds, Is.EqualTo(120));
            Assert.That(info.HasPassword, Is.False);
            Assert.That(info.InGame, Is.False);
            Assert.That(info.IsFriendLobby, Is.False);
            Assert.That(info.MpSaveMatchId, Is.Null);
            Assert.That(info.Owner, Is.EqualTo(new NetPeerId(7)));
            Assert.That(info.HostAddress, Is.EqualTo("127.0.0.1:" + TcpDevTransport.DefaultPort));
        }

        [Test]
        public void SearchFilters()
        {
            DevLobbyService a = Service(1), b = Service(2), c = Service(3), d = Service(4);
            Create(a, Request("open"));
            Create(b, Request("locked", password: true));
            LobbyCreateRequest full = Request("full");
            full.Data["players"] = "3";
            Create(c, full);
            LobbyCreateRequest old = Request("old build");
            old.Data["ver"] = "ffffffffffffffff";
            Create(d, old);

            var names = new List<string>();
            foreach (LobbyInfo info in Search(Service(9), new LobbySearchFilter { BuildHash = "0123456789abcdef" }))
                names.Add(info.Name);
            Assert.That(names, Is.EquivalentTo(new[] { "open" }));
            Assert.That(Search(Service(9)), Has.Count.EqualTo(4), "no filter: everything alive");
        }

        [Test]
        public void StaleHidden()
        {
            DevLobbyService host = Service(7);
            Create(host, Request());
            now += DevLobbyService.StaleAfterMs;
            Assert.That(Search(Service(8)), Has.Count.EqualTo(1), "exactly 10 s old is still alive");

            now += 1;
            Assert.That(Search(Service(8)), Is.Empty, "a heartbeat older than 10 s hides the lobby");
            Assert.That(Search(host), Is.Empty);
            bool joined = true;
            Service(8).Join(Path.GetFileNameWithoutExtension(Directory.GetFiles(directory)[0]),
                (ok, info, error) => joined = ok);
            Assert.That(joined, Is.False, "a stale lobby cannot be joined");
        }

        [Test]
        public void TickKeepsHeartbeatAlive()
        {
            DevLobbyService host = Service(7);
            Create(host, Request());
            for (int i = 0; i < 30; i++)
            {
                now += 1000;
                host.Tick();
            }
            Assert.That(Search(Service(8)), Has.Count.EqualTo(1), "30 s with a Tick every second");
        }

        [Test]
        public void LeaveDeletes()
        {
            DevLobbyService host = Service(7);
            string id = Create(host, Request());
            string path = Path.Combine(directory, id + DevLobbyService.FileExtension);
            Assert.That(File.Exists(path), Is.True);

            DevLobbyService member = Service(8);
            member.Join(id, (ok, info, error) => Assert.That(ok, Is.True, error));
            member.Leave();
            Assert.That(File.Exists(path), Is.True, "a member's Leave keeps the lobby");

            host.Leave();
            Assert.That(File.Exists(path), Is.False);
            Assert.That(Search(Service(9)), Is.Empty);
            Assert.That(Directory.GetFiles(directory), Is.Empty, "no temporary files are left behind");
        }

        [Test]
        public void JoinReadsHostAddressAndData()
        {
            DevLobbyService host = Service(7);
            string id = Create(host, Request());
            host.SetData("players", "2");
            host.SetData(DevLobbyService.KeyHostAddress, "10.0.0.1:1"); // reserved: ignored

            DevLobbyService member = Service(8);
            LobbyInfo joined = null;
            member.Join(id, (ok, info, error) => joined = info);
            Assert.That(joined, Is.Not.Null);
            Assert.That(joined.HostAddress, Is.EqualTo("127.0.0.1:" + TcpDevTransport.DefaultPort));
            Assert.That(joined.Players, Is.EqualTo(2));

            host.SetData("state", "ingame");
            Assert.That(member.GetData("state"), Is.EqualTo("ingame"), "a member reads the current file");
            member.SetData("state", "lobby"); // only the owner writes
            Assert.That(host.GetData("state"), Is.EqualTo("ingame"));

            bool missing = true;
            member.Join("..\\escape", (ok, info, error) => missing = !ok);
            Assert.That(missing, Is.True, "an id is never a path");
        }

        [Test]
        public void PlatformWritesTheListeningPort()
        {
            var platform = new DevNetPlatform(new[] { "game.exe", "-mpdev", "-mpname", "Bob", "-mpid", "42" }, directory, () => now);
            Assert.That(platform.TryInitialize(out string error), Is.True, error);
            Assert.That(platform.Name, Is.EqualTo("dev"));
            Assert.That(platform.Identity.LocalPeer, Is.EqualTo(new NetPeerId(42)));
            Assert.That(platform.Identity.DisplayName, Is.EqualTo("Bob"));

            bool created = true;
            platform.Lobbies.Create(Request(), (ok, id, e) => created = ok);
            Assert.That(created, Is.False, "no listening transport: no address to publish");

            var transport = (TcpDevTransport)platform.CreateTransport();
            try
            {
                transport.Listen();
                Create((DevLobbyService)platform.Lobbies, Request());
                IReadOnlyList<LobbyInfo> found = Search(Service(8));
                Assert.That(found, Has.Count.EqualTo(1));
                Assert.That(found[0].HostAddress, Is.EqualTo("127.0.0.1:" + transport.BoundPort));
                Assert.That(found[0].Owner, Is.EqualTo(new NetPeerId(42)));

                platform.Shutdown();
                Assert.That(Search(Service(8)), Is.Empty, "Shutdown deletes the own lobby");
            }
            finally { transport.Dispose(); }
        }

        [Test]
        public void IdentityFromArguments()
        {
            var bad = new DevNetPlatform(new[] { "-mpid", "abc" }, directory, () => now);
            Assert.That(bad.TryInitialize(out string error), Is.False);
            Assert.That(error, Does.Contain("-mpid"));

            var noArgs = new DevPlatformIdentity(new string[0]);
            Assert.That(noArgs.LocalPeer.IsValid, Is.True, "a random non-zero id");
            Assert.That(noArgs.DisplayName, Is.EqualTo(NetProtocol.ClampNickname(Environment.UserName)));

            var longName = new DevPlatformIdentity(new[] { "-mpname", new string('x', 100) });
            Assert.That(longName.DisplayName.Length, Is.EqualTo(NetProtocol.MaxNickname));
        }
    }
}
#endif
