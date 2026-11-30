#if STEAMWORKS_NET
using System;
using System.Globalization;
using Steamworks;
using UnityEngine;

namespace Game.Net.Steam
{
    // The Steam platform: identity of the signed-in user, Steam lobbies (with friends' lobbies), P2P sockets through
    // Valve relays, invites. Registers itself under "steam" when the game loads. Identity and Lobbies exist only after
    // a successful TryInitialize.
    public sealed class SteamNetPlatform : INetPlatform
    {
        public const string PlatformName = "steam";

        private SteamBootstrap bootstrap;
        private SteamPlatformIdentity identity;
        private SteamLobbyService lobbies;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register() => NetPlatformRegistry.Register(PlatformName, () => new SteamNetPlatform());

        public string Name => PlatformName;
        public IPlatformIdentity Identity => identity;
        public ILobbyService Lobbies => lobbies;

        // Avatars of Steam peers (null while loading or absent).
        public SteamPlatformIdentity SteamIdentity => identity;

        private bool Ready => identity != null && bootstrap != null && bootstrap.IsInitialized;

        public bool TryInitialize(out string error)
        {
            error = null;
            if (Ready) return true;
            if (identity != null) Shutdown(); // Steam was shut down under this platform: start again
            bootstrap = SteamBootstrap.Ensure();
            if (!bootstrap.TryInit(out error))
            {
                Debug.Log("Steam not initialized: " + error);
                return false;
            }
            identity = new SteamPlatformIdentity();
            lobbies = new SteamLobbyService(identity, Environment.GetCommandLineArgs());
            Debug.Log("Steam initialized: " + identity.DisplayName);
            return true;
        }

        public ITransport CreateTransport()
        {
            if (!Ready) throw new InvalidOperationException("Steam is not initialized.");
            return new SteamSocketsTransport();
        }

        // Steam callbacks run in SteamBootstrap.Update; this only advances the lobby search timeout.
        public void Tick()
        {
            if (Ready) lobbies.Tick();
        }

        // Leaves the lobby and drops this platform's Steam callbacks. The Steam API itself stays up until the
        // application quits (SteamBootstrap); transports belong to their sessions and are disposed there.
        public void Shutdown()
        {
            if (Ready) lobbies.Leave();
            lobbies?.Dispose();
            identity?.Dispose();
            lobbies = null;
            identity = null;
        }

        public void ShowInviteOverlay(string lobbyId)
        {
            if (!Ready || !ulong.TryParse(lobbyId, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id)) return;
            SteamFriends.ActivateGameOverlayInviteDialog(new CSteamID(id));
        }
    }
}
#endif
