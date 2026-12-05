using System;
using System.Globalization;
using Game.Core;
using Game.Net;
using Game.Net.Dev;
using Game.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Multiplayer
{
    // The one place the game reaches the network: picks the platform (Steam, or Dev for local testing), owns the
    // message codec and the current host or client session, and ticks them every frame from a hidden component.
    // The Steam module registers itself under "steam" when its package is installed; without it TryInitialize
    // reports "Steam is not running." (this assembly never references Game.Net.Steam).
    public static class MultiplayerServices
    {
        public const string DevArgument = "-mpdev";
        public const string ConnectLobbyArgument = "+connect_lobby";
        public const string PlatformPreference = "mp.platform";
        public const string SteamNotRunning = "Steam is not running.";
        public const string InviteOutsideMenuText = "Finish or leave the current match to join";
        public const string SteamPlatformName = "steam";

        private static INetPlatform platform;
        private static NetMessageCodec codec;
        private static HostSession host;
        private static ClientSession client;
        private static ITransport sessionTransport;
        private static string launchLobbyId;
        private static bool launchLobbyTaken;   // once per process: Shutdown does not clear it
        private static ILobbyService inviteSource;
        private static MultiplayerServicesRunner runner;

        public static bool IsInitialized => platform != null;
        public static INetPlatform Platform => platform;
        public static NetMessageCodec Codec => codec;
        public static HostSession Host => host;          // null on a client
        public static ClientSession Client => client;    // null on the host
        // The lobby Steam asked this process to join at launch ("+connect_lobby <id>"); null when absent.
        // Invites that arrive while the game runs are InviteReceived instead. The main menu joins through
        // TakeLaunchLobbyId, so that coming back from a match does not join the same lobby again.
        public static string LaunchLobbyId => launchLobbyId;

        // A platform invite accepted while the game runs (ILobbyService.JoinRequestedExternally), raised in the
        // MainMenu scene only; in any other scene the player is told to leave the match first and the invite is dropped.
        public static event Action<string> InviteReceived;

        // Wall-clock Unix milliseconds: shared by every process on the PC (Dev lobby heartbeats are compared across
        // processes), also the session clock.
        internal static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // Already initialized → true. A Dev instance (-mpdev, or the mp.platform=dev preference in the editor and
        // development builds) switches to its own profile for -mpid before anything else reads it.
        public static bool TryInitialize(out string error)
        {
            error = null;
            if (IsInitialized) return true;

            string[] args = Environment.GetCommandLineArgs();
            bool dev = WantsDevPlatform(args);
            string name = SteamPlatformName;
            if (dev)
            {
                NetPlatformRegistry.Register(DevNetPlatform.PlatformName,
                    () => new DevNetPlatform(args, null, NowMs));
                name = DevNetPlatform.PlatformName;
            }

            if (!NetPlatformRegistry.TryCreate(name, out INetPlatform created))
            {
                error = SteamNotRunning;
                return false;
            }
            // An invalid -mpid fails here (DevPlatformIdentity validates it), before any profile switch.
            if (!created.TryInitialize(out error)) return false;
            if (dev && ArgumentValue(args, DevPlatformIdentity.IdArgument) != null)   // no -mpid: a random id, normal profile
                UseDevProfile(created.Identity.LocalPeer.Value.ToString(CultureInfo.InvariantCulture));

            Initialize(created, ArgumentValue(args, ConnectLobbyArgument), tickRunner: true);
            Debug.Log("[MP] Platform " + platform.Name + ": " + platform.Identity?.DisplayName);
            return true;
        }

        // The services over an initialized platform. tickRunner: false leaves ticking to the caller (EditMode tests,
        // where the hidden DontDestroyOnLoad object cannot be created; they call Tick themselves).
        internal static void Initialize(INetPlatform initialized, string launchLobby, bool tickRunner)
        {
            if (initialized == null) throw new ArgumentNullException(nameof(initialized));
            if (IsInitialized) throw new InvalidOperationException("MultiplayerServices is already initialized.");
            var newCodec = new NetMessageCodec();
            NetMessages.RegisterAll(newCodec);
            codec = newCodec;
            platform = initialized;
            launchLobbyId = launchLobby;
            inviteSource = initialized.Lobbies;
            if (inviteSource != null) inviteSource.JoinRequestedExternally += OnJoinRequested;
            if (!tickRunner) return;

            var go = new GameObject("MultiplayerServices") { hideFlags = HideFlags.HideInHierarchy };
            UnityEngine.Object.DontDestroyOnLoad(go);
            runner = go.AddComponent<MultiplayerServicesRunner>();
        }

        // The launch invite ("+connect_lobby <id>") once per process; then null, also after Shutdown and a new
        // TryInitialize (the process arguments stay the same).
        public static string TakeLaunchLobbyId()
        {
            if (launchLobbyTaken || launchLobbyId == null) return null;
            launchLobbyTaken = true;
            return launchLobbyId;
        }

        // One session at a time: starting a new one closes the previous session's transport. The transport is owned
        // from the call on, also when the host fails to start (EndSession then disposes it).
        public static void StartHost(ITransport transport, string passwordHash, int maxMembers, string buildHash)
        {
            RequireInitialized();
            if (transport == null) throw new ArgumentNullException(nameof(transport));
            CloseSession();
            sessionTransport = transport;
            var session = new HostSession(transport, codec, platform.Identity.LocalPeer, platform.Identity.DisplayName)
            {
                Log = LogSession,
            };
            session.Start(passwordHash, maxMembers, buildHash);
            host = session;
        }

        public static void StartClient(ITransport transport, string buildHash)
        {
            RequireInitialized();
            if (transport == null) throw new ArgumentNullException(nameof(transport));
            CloseSession();
            sessionTransport = transport;
            client = new ClientSession(transport, codec, buildHash) { Log = LogSession };
        }

        // Closes the chat and the current host or client session with its transport; the platform (and its lobby)
        // stays. No-op without a session.
        public static void EndSession()
        {
            try { ChatBridge.Stop(); }
            finally { CloseSession(); }
        }

        // This machine leaves the launch but keeps the platform: a client says goodbye (leaving, while still connected),
        // the session closes, the platform lobby is left.
        internal static void EndSessionAndLeaveLobby(ClientSession leaving = null)
        {
            SendLeaving(leaving);
            EndSession();
            platform?.Lobbies.Leave();
        }

        // The goodbyes of a session, one wording for the lobby, the launch, the placement and the turn flow: a client
        // tells the host it leaves (only while still connected); the host tells everyone the match stopped on an error.
        internal static void SendLeaving(ClientSession client)
        {
            if (client != null && client.State == ClientState.Connected)
                client.Send(new Disconnect { Reason = DisconnectReason.Normal, Text = "Left" });
        }

        // Outside a match (the lobby room, the game closing there): the host closes the room for everyone (Disconnect
        // HostLeft), a client says it leaves.
        internal static void SendRoomGoodbye(HostSession session, ClientSession client)
        {
            if (session != null) session.Broadcast(new Disconnect { Reason = DisconnectReason.HostLeft, Text = "The host left" });
            else SendLeaving(client);
        }

        // The game is closing (the hidden runner's OnApplicationQuit): the same goodbye as leaving through the menu, so the
        // others are not left reconnecting to a host that is gone — in a match the coordinator's LeaveMatch, outside one
        // SendRoomGoodbye. Then Shutdown.
        internal static void QuitWithGoodbye()
        {
            try
            {
                OnlineTurnCoordinator match = NetMatchContext.TurnCoordinator;
                if (match != null && !match.IsDisposed) match.LeaveMatch();
                else SendRoomGoodbye(host, client);
            }
            catch (Exception ex) { Debug.LogException(ex); }
            finally { Shutdown(); }
        }

        internal static void BroadcastMatchError(HostSession session, string text) =>
            session?.Broadcast(new MatchAborted { Reason = AbortReason.Error, Text = text });

        // Closes the chat, the session and its transport (EndSession), leaves the lobby and releases the platform.
        // No-op when not initialized.
        public static void Shutdown()
        {
            INetPlatform oldPlatform = platform;
            MultiplayerServicesRunner oldRunner = runner;
            if (inviteSource != null) inviteSource.JoinRequestedExternally -= OnJoinRequested;
            inviteSource = null;
            platform = null;
            codec = null;
            launchLobbyId = null;
            runner = null;
            try { EndSession(); }
            finally
            {
                try { oldPlatform?.Shutdown(); }
                finally { if (oldRunner != null) UnityEngine.Object.Destroy(oldRunner.gameObject); }
            }
        }

        // The hidden component's frame: platform callbacks first, then the session pumps, then the match's turn
        // coordinator (the only per-frame entry of the coordinator, S10b).
        internal static void Tick()
        {
            if (platform == null) return;
            platform.Tick();
            long now = NowMs();
            host?.Tick(now);
            client?.Tick(now);
            NetMatchContext.TurnCoordinator?.Tick(now);
        }

        private static void CloseSession()
        {
            ITransport transport = sessionTransport;
            host = null;
            client = null;
            sessionTransport = null;
            transport?.Dispose();
        }

        private static void RequireInitialized()
        {
            if (!IsInitialized) throw new InvalidOperationException("MultiplayerServices is not initialized.");
        }

        private static void LogSession(string message) => Debug.Log("[MP] " + message);

        private static void OnJoinRequested(string lobbyId)
        {
            if (string.IsNullOrEmpty(lobbyId)) return;
            if (SceneManager.GetActiveScene().name == Game.Core.SceneNames.MainMenu)
            {
                if (InviteReceived != null) InviteReceived(lobbyId);
                else Debug.Log("[MP] Invite to lobby " + lobbyId + " ignored: no lobby browser in the menu.");
                return;
            }
            CollectionScreensUI.ShowMessage(null, InviteOutsideMenuText);
        }

        private static bool WantsDevPlatform(string[] args) =>
            Array.IndexOf(args, DevArgument) >= 0
            || ((Application.isEditor || Debug.isDebugBuild) && PlayerPrefs.GetString(PlatformPreference) == DevNetPlatform.PlatformName);

        // The collection is opened once per process: switching the root after that would split the profile.
        private static void UseDevProfile(string mpid)
        {
            if (Game.Progression.ProgressionContext.Collection != null)
                Debug.LogWarning("[MP] Dev profile " + mpid + " chosen after the collection was loaded; "
                    + "call MultiplayerServices.TryInitialize before the collection is first opened.");
            ProfileStorage.UseDevProfile(mpid);
        }

        // The argument after the flag; null when the flag or its value is missing.
        private static string ArgumentValue(string[] args, string flag)
        {
            if (args == null) return null;
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], flag, StringComparison.Ordinal)) return args[i + 1];
            return null;
        }
    }

    // Hidden, DontDestroyOnLoad: ticks the platform and the session every frame and closes them when the game quits.
    internal sealed class MultiplayerServicesRunner : MonoBehaviour
    {
        private void Update() => MultiplayerServices.Tick();
        private void OnApplicationQuit() => MultiplayerServices.QuitWithGoodbye();
    }
}
