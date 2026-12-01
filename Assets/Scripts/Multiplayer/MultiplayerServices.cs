using System;
using System.Globalization;
using Game.Core;
using Game.Net;
using Game.Net.Dev;
using UnityEngine;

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
        private const string SteamPlatformName = "steam";

        private static INetPlatform platform;
        private static NetMessageCodec codec;
        private static HostSession host;
        private static ClientSession client;
        private static ITransport sessionTransport;
        private static string launchLobbyId;
        private static MultiplayerServicesRunner runner;

        public static bool IsInitialized => platform != null;
        public static INetPlatform Platform => platform;
        public static NetMessageCodec Codec => codec;
        public static HostSession Host => host;          // null on a client
        public static ClientSession Client => client;    // null on the host
        // The lobby Steam asked this process to join at launch ("+connect_lobby <id>"); null when absent.
        // Invites that arrive while the game runs come from ILobbyService.JoinRequestedExternally instead.
        public static string LaunchLobbyId => launchLobbyId;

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

            var newCodec = new NetMessageCodec();
            NetMessages.RegisterAll(newCodec);
            codec = newCodec;
            platform = created;
            launchLobbyId = ArgumentValue(args, ConnectLobbyArgument);

            var go = new GameObject("MultiplayerServices") { hideFlags = HideFlags.HideInHierarchy };
            UnityEngine.Object.DontDestroyOnLoad(go);
            runner = go.AddComponent<MultiplayerServicesRunner>();
            Debug.Log("[MP] Platform " + platform.Name + ": " + platform.Identity?.DisplayName);
            return true;
        }

        // One session at a time: starting a new one closes the previous session's transport.
        public static void StartHost(ITransport transport, string passwordHash, int maxMembers, string buildHash)
        {
            RequireInitialized();
            if (transport == null) throw new ArgumentNullException(nameof(transport));
            CloseSession();
            var session = new HostSession(transport, codec, platform.Identity.LocalPeer, platform.Identity.DisplayName)
            {
                Log = LogSession,
            };
            session.Start(passwordHash, maxMembers, buildHash);
            sessionTransport = transport;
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

        // Closes the chat, the session and its transport, leaves the lobby and releases the platform.
        // No-op when not initialized.
        public static void Shutdown()
        {
            ChatBridge.Stop();
            INetPlatform oldPlatform = platform;
            MultiplayerServicesRunner oldRunner = runner;
            platform = null;
            codec = null;
            launchLobbyId = null;
            runner = null;
            try { CloseSession(); }
            finally
            {
                try { oldPlatform?.Shutdown(); }
                finally { if (oldRunner != null) UnityEngine.Object.Destroy(oldRunner.gameObject); }
            }
        }

        // The hidden component's frame: platform callbacks first, then the session pumps.
        internal static void Tick()
        {
            if (platform == null) return;
            platform.Tick();
            long now = NowMs();
            host?.Tick(now);
            client?.Tick(now);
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
        private void OnApplicationQuit() => MultiplayerServices.Shutdown();
    }
}
