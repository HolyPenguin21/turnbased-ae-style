using System;
using System.IO;

namespace Game.Net.Dev
{
    // The Dev platform: identity from the command line, a file lobby registry, loopback TCP transports.
    // Registered under "dev" by the bridge (S05): this assembly has no UnityEngine.
    public sealed class DevNetPlatform : INetPlatform
    {
        public const string PlatformName = "dev";

        private readonly DevPlatformIdentity identity;
        private readonly DevLobbyService lobbies;
        private TcpDevTransport lastTransport;

        // lobbyDirectory: null → DevLobbyService.DefaultDirectory(). clockMs: wall-clock milliseconds shared by all
        // instances (lobby heartbeats are compared across processes).
        public DevNetPlatform(string[] commandLineArgs, string lobbyDirectory, Func<long> clockMs)
        {
            identity = new DevPlatformIdentity(commandLineArgs);
            lobbies = new DevLobbyService(lobbyDirectory, identity, clockMs) { ListenPort = ListeningPort };
        }

        public string Name => PlatformName;
        public IPlatformIdentity Identity => identity;
        public ILobbyService Lobbies => lobbies;

        public bool TryInitialize(out string error)
        {
            if (identity.ArgumentError != null)
            {
                error = identity.ArgumentError;
                return false;
            }
            try { Directory.CreateDirectory(lobbies.LobbyDirectory); }
            catch (Exception ex)
            {
                error = "Cannot create the Dev lobby directory " + lobbies.LobbyDirectory + ": " + ex.Message;
                return false;
            }
            error = null;
            return true;
        }

        // Each transport listens on a free port chosen by the OS (several hosts can run on one PC); the lobby file
        // carries the actual port, so clients never need a fixed one.
        public ITransport CreateTransport()
        {
            lastTransport = new TcpDevTransport(identity.LocalPeer, 0);
            return lastTransport;
        }

        public void Tick() => lobbies.Tick();

        // Deletes this instance's own lobby file; transports belong to their sessions and are disposed there.
        public void Shutdown() => lobbies.Leave();

        private int ListeningPort() =>
            lastTransport != null && lastTransport.IsListening ? lastTransport.BoundPort : 0;
    }
}
