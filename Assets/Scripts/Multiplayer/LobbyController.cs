using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Net;
using Game.Saves;
using Game.Terrain;

namespace Game.Multiplayer
{
    // The lobby browser's logic (no MonoBehaviour): search, create (host session + platform lobby + chat) and join
    // (platform lobby, then the host session; chat starts on Welcome). One pending join at a time; Tick polls it.
    public sealed class LobbyController
    {
        public const long JoinTimeoutMs = 15_000;
        public const string HostNotRespondingText = "Host is not responding.";
        public const string WrongPasswordText = "Wrong password";
        public const string LobbyFullText = "Lobby is full";
        public const string VersionMismatchText = "Version mismatch: update the game";
        public const string MatchInProgressText = "The match has already started.";
        public const string RefusedText = "The host refused the connection.";

        private sealed class PendingJoin
        {
            public Action<bool, string> Done;
            public string PasswordHash;
            public long StartedMs;
            public ClientSession Session;
            public Action OnConnected, OnLost;

            public void Unsubscribe()
            {
                if (Session == null) return;
                Session.Connected -= OnConnected;
                Session.ConnectionLost -= OnLost;
                Session.HostLeft -= OnLost;
            }
        }

        private readonly INetPlatform platform;
        private readonly Func<long> clockMs;
        private PendingJoin join;
        private int createSerial;
        private string hostedLobbyId;

        public LobbyController(INetPlatform platform, Func<long> clockMs)
        {
            this.platform = platform ?? throw new ArgumentNullException(nameof(platform));
            this.clockMs = clockMs ?? throw new ArgumentNullException(nameof(clockMs));
        }

        public bool IsJoining => join != null;
        // The platform lobby this controller created and still hosts; null otherwise. Joining it would only destroy it.
        public string HostedLobbyId => hostedLobbyId;

        // Only lobbies of this build: a filter without BuildHash gets NetBuildInfo.Short16 (lobby key "ver").
        public void Search(LobbySearchFilter filter, Action<IReadOnlyList<LobbyInfo>, string> done)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            var query = new LobbySearchFilter
            {
                ShowFull = filter != null && filter.ShowFull,
                ShowPassworded = filter != null && filter.ShowPassworded,
                BuildHash = filter?.BuildHash ?? NetBuildInfo.Short16,
            };
            platform.Lobbies.Search(query, done);
        }

        // Starts the host session and its chat, then publishes the platform lobby (Protocol.md §4). On failure the
        // session and chat are closed again.
        public void Create(CreateLobbyOptions options, Action<bool, string> done)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (done == null) throw new ArgumentNullException(nameof(done));
            Leave();
            int serial = createSerial;
            bool hasPassword = !string.IsNullOrEmpty(options.Password);
            try
            {
                ITransport transport = platform.CreateTransport();
                MultiplayerServices.StartHost(transport, hasPassword ? PasswordHash(options.Password) : null,
                    options.MaxSlots, NetBuildInfo.Hash);
                ChatBridge.Start(MultiplayerServices.Host, isHost: true);
            }
            catch (Exception ex)
            {
                MultiplayerServices.EndSession();
                done(false, "Could not start the lobby: " + ex.Message);
                return;
            }

            var request = new LobbyCreateRequest
            {
                Name = options.Name,
                Visibility = options.Visibility,
                MaxMembers = options.MaxSlots,
                Data = LobbyData(options),
            };
            platform.Lobbies.Create(request, (ok, lobbyId, error) =>
            {
                if (serial != createSerial) return;   // left or superseded meanwhile
                if (!ok)
                {
                    MultiplayerServices.EndSession();
                    done(false, error ?? "Could not create the lobby.");
                    return;
                }
                hostedLobbyId = lobbyId;
                done(true, null);
            });
        }

        // Joins the platform lobby, then connects to its host. done(true) once the host welcomed us (the chat is
        // started in the same moment, before the host's chat history is read); otherwise done(false, text) and
        // everything is left again.
        public void Join(LobbyInfo lobby, string password, Action<bool, string> done)
        {
            if (lobby == null) throw new ArgumentNullException(nameof(lobby));
            if (done == null) throw new ArgumentNullException(nameof(done));
            if (lobby.InGame)
            {
                done(false, MatchInProgressText);
                return;
            }
            Leave();
            var pending = new PendingJoin
            {
                Done = done,
                PasswordHash = string.IsNullOrEmpty(password) ? null : PasswordHash(password),
                StartedMs = clockMs(),
            };
            join = pending;
            platform.Lobbies.Join(lobby.Id, (ok, info, error) => OnLobbyJoined(pending, ok, info, error));
        }

        // Leaves everything: a pending create or join, the session with its chat, and the platform lobby.
        public void Leave()
        {
            createSerial++;
            hostedLobbyId = null;
            PendingJoin pending = join;
            join = null;
            pending?.Unsubscribe();
            MultiplayerServices.EndSession();
            platform.Lobbies.Leave();
        }

        // Called every frame by the browser: a refusal (the session has no event for it) and the join timeout.
        public void Tick()
        {
            PendingJoin pending = join;
            if (pending == null) return;
            if (pending.Session != null && pending.Session.State == ClientState.Rejected)
                Fail(pending, RejectText(pending.Session.RejectedReason));
            else if (clockMs() - pending.StartedMs > JoinTimeoutMs)
                Fail(pending, HostNotRespondingText);
        }

        internal static string RejectText(RejectReason? reason)
        {
            switch (reason)
            {
                case RejectReason.WrongPassword: return WrongPasswordText;
                case RejectReason.LobbyFull: return LobbyFullText;
                case RejectReason.VersionMismatch: return VersionMismatchText;
                case RejectReason.MatchInProgress: return MatchInProgressText;
                default: return RefusedText;
            }
        }

        // The password travels as its sha256 hex (Hello.PasswordHash); the host compares the same hash.
        internal static string PasswordHash(string password) => MatchSaveCodec.Sha256(password);

        private void OnLobbyJoined(PendingJoin pending, bool ok, LobbyInfo info, string error)
        {
            if (join != pending) return;
            if (!ok || info == null)
            {
                Fail(pending, error ?? "Could not join the lobby.");
                return;
            }
            if (info.InGame)
            {
                Fail(pending, MatchInProgressText);
                return;
            }
            try
            {
                MultiplayerServices.StartClient(platform.CreateTransport(), NetBuildInfo.Hash);
                ClientSession session = MultiplayerServices.Client;
                pending.Session = session;
                // Connected is raised while Welcome is read, before the next frame of the same poll (the host's
                // ChatHistory): starting the chat here is what keeps that history.
                pending.OnConnected = () => Succeed(pending);
                pending.OnLost = () => Fail(pending, HostNotRespondingText);
                session.Connected += pending.OnConnected;
                session.ConnectionLost += pending.OnLost;
                session.HostLeft += pending.OnLost;
                session.Connect(info.HostAddress, platform.Identity.DisplayName, pending.PasswordHash, null, default);
            }
            catch (Exception ex)
            {
                Fail(pending, "Could not connect to the host: " + ex.Message);
            }
        }

        private void Succeed(PendingJoin pending)
        {
            if (join != pending) return;
            join = null;
            pending.Unsubscribe();
            ChatBridge.Start(pending.Session, isHost: false);
            pending.Done(true, null);
        }

        private void Fail(PendingJoin pending, string text)
        {
            if (join != pending) return;
            Leave();
            pending.Done(false, text);
        }

        // The room's settings as the lobby is created (S08: the room starts from them).
        public static LobbySettings SettingsOf(CreateLobbyOptions o) => new LobbySettings
        {
            Name = o.Name ?? "",
            MapSize = (int)o.MapSize,
            Biome = (int)o.Biome,
            TimerSeconds = o.TurnTimerSeconds,
            MaxSlots = o.MaxSlots,
            Visibility = o.Visibility,
            HasPassword = !string.IsNullOrEmpty(o.Password),
        };

        // The hosted lobby follows the room (S08): its data keys, member limit and visibility. Host only.
        public void UpdateLobbyData(LobbyState state)
        {
            if (state?.Settings == null || hostedLobbyId == null) return;
            ILobbyService lobbies = platform.Lobbies;
            foreach (KeyValuePair<string, string> pair in RoomData(state.Settings, state.Occupied))
                lobbies.SetData(pair.Key, pair.Value);
            lobbies.SetMemberLimit(state.Settings.MaxSlots);
            lobbies.SetVisibility(state.Settings.Visibility);
        }

        // Protocol.md §4; "game" is the Steam module's own key (SteamConfig.GameKey), the Dev registry needs none.
        private Dictionary<string, string> LobbyData(CreateLobbyOptions o)
        {
            Dictionary<string, string> data = RoomData(SettingsOf(o), 1);
            data["ver"] = NetBuildInfo.Short16;
            data["name"] = o.Name ?? "";
            data["host"] = platform.Identity.DisplayName ?? "";
            data["state"] = "lobby";
            return data;
        }

        // The keys the room changes (players = taken seats, humans and AI; max = slots that are not closed).
        internal static Dictionary<string, string> RoomData(LobbySettings s, int players) =>
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["players"] = players.ToString(CultureInfo.InvariantCulture),
                ["max"] = s.MaxSlots.ToString(CultureInfo.InvariantCulture),
                ["map"] = ((MapSize)s.MapSize).ToString(),
                ["biome"] = ((Biome)s.Biome).ToString(),
                ["timer"] = s.TimerSeconds.ToString(CultureInfo.InvariantCulture),
                ["pwd"] = s.HasPassword ? "1" : "0",
            };
    }

    public sealed class CreateLobbyOptions
    {
        public string Name; public LobbyVisibility Visibility; public string Password; // null = no password
        public int MaxSlots; public MapSize MapSize; public Biome Biome; public int TurnTimerSeconds;
    }
}
