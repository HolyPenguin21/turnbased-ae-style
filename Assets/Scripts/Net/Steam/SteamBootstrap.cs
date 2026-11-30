#if STEAMWORKS_NET
using Steamworks;
using UnityEngine;

namespace Game.Net.Steam
{
    // Owns the Steam API lifetime for the process: SteamAPI.Init once, SteamAPI.RunCallbacks every frame, Shutdown on
    // quit. One persistent object, created by SteamNetPlatform.TryInitialize. The "initialized" state lives on this
    // object rather than in a static field: it ends with the object (leaving play mode, quitting), and Game.* keeps
    // no unclassified static state (MatchStateInventory).
    public sealed class SteamBootstrap : MonoBehaviour
    {
        private const string ObjectName = "SteamBootstrap";

        private bool initialized;

        internal bool IsInitialized => initialized;

        // The existing bootstrap or a new one that survives scene loads.
        internal static SteamBootstrap Ensure()
        {
            SteamBootstrap existing = FindAnyObjectByType<SteamBootstrap>();
            if (existing != null) return existing;
            var host = new GameObject(ObjectName);
            DontDestroyOnLoad(host);
            return host.AddComponent<SteamBootstrap>();
        }

        internal bool TryInit(out string error)
        {
            error = null;
            if (initialized) return true;
            try
            {
                if (!Packsize.Test() || !DllCheck.Test())
                {
                    error = "Steamworks library mismatch.";
                    return false;
                }
                if (!SteamAPI.Init())
                {
                    error = "Steam is not running.";
                    return false;
                }
            }
            catch (System.DllNotFoundException)
            {
                error = "Steam is not available.";
                return false;
            }
            SteamNetworkingUtils.InitRelayNetworkAccess();
            initialized = true;
            return true;
        }

        private void Update()
        {
            if (initialized) SteamAPI.RunCallbacks();
        }

        private void OnApplicationQuit() => ShutdownSteam();

        // Also covers the object being destroyed without a quit: the next bootstrap initializes Steam again.
        private void OnDestroy() => ShutdownSteam();

        private void ShutdownSteam()
        {
            if (!initialized) return;
            initialized = false;
            SteamAPI.Shutdown();
        }
    }
}
#endif
