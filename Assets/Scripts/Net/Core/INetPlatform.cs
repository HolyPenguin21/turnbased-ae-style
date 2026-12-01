using System;
using System.Collections.Generic;

namespace Game.Net
{
    public interface IPlatformIdentity
    {
        NetPeerId LocalPeer { get; }
        string DisplayName { get; }
        // The peer's avatar as the platform's own image object (Steam: UnityEngine.Texture2D); null while loading or
        // when the platform has none (Dev). The core has no engine types, so the UI casts it.
        object TryGetAvatar(NetPeerId peer);
    }

    public enum LobbyVisibility : byte { Public, FriendsOnly, InviteOnly }

    // A lobby as the browser sees it (platform lobby data, Protocol.md §4). The session's LobbyStateMsg is the truth.
    public sealed class LobbyInfo
    {
        public string Id, Name, HostName, Map, Biome, BuildHash, MpSaveMatchId, HostAddress;
        public int Players, Max, TimerSeconds;
        public bool HasPassword, InGame, IsFriendLobby;
        public NetPeerId Owner;
    }

    public sealed class LobbySearchFilter
    {
        public bool ShowFull, ShowPassworded;
        public string BuildHash;
    }

    public sealed class LobbyCreateRequest
    {
        public string Name;
        public LobbyVisibility Visibility;
        public int MaxMembers;
        public Dictionary<string, string> Data;
    }

    public interface ILobbyService
    {
        void Create(LobbyCreateRequest request, Action<bool, string, string> done);   // ok, lobbyId, error
        void Search(LobbySearchFilter filter, Action<IReadOnlyList<LobbyInfo>, string> done);
        void Join(string lobbyId, Action<bool, LobbyInfo, string> done);
        void Leave();
        void SetData(string key, string value);
        // Owner only, for the lobby this instance created (S08 room settings); otherwise no-op.
        void SetVisibility(LobbyVisibility visibility);
        void SetMemberLimit(int maxMembers);
        // Opens the platform's invite dialog for the current lobby; false when the platform has none (Dev).
        bool ShowInviteDialog();
        string GetData(string key);
        event Action<string> JoinRequestedExternally;   // Steam invite while the game runs (+connect_lobby at launch: MultiplayerServices.LaunchLobbyId)
        void Tick();
    }

    public interface INetPlatform
    {
        string Name { get; }                      // "steam" | "dev"
        bool TryInitialize(out string error);
        IPlatformIdentity Identity { get; }
        ILobbyService Lobbies { get; }
        ITransport CreateTransport();
        void Tick();
        void Shutdown();
    }

    // Platform factories by name. Registered by their owners (S04 Steam at load, S05 Dev), read by the bridge.
    // Static wiring: classified as MatchStateKind.Wiring in MatchStateInventory.
    public static class NetPlatformRegistry
    {
        private static readonly Dictionary<string, Func<INetPlatform>> factories =
            new Dictionary<string, Func<INetPlatform>>(StringComparer.Ordinal);

        // Registering a name again replaces its factory.
        public static void Register(string name, Func<INetPlatform> factory)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            factories[name] = factory ?? throw new ArgumentNullException(nameof(factory));
        }

        public static bool TryCreate(string name, out INetPlatform platform)
        {
            platform = null;
            if (name == null || !factories.TryGetValue(name, out Func<INetPlatform> factory)) return false;
            platform = factory();
            return platform != null;
        }
    }
}
