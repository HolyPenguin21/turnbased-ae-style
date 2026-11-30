namespace Game.Net
{
    // Protocol version and hard limits (Docs/Multiplayer/Protocol.md §1).
    public static class NetProtocol
    {
        public const ushort Version = 1;
        public const int MaxNickname = 32, MaxChat = 200, MaxLobbyName = 40;
        public const int MaxStringBytes = 4096, MaxBytes = 32 * 1024 * 1024;
        public const int CompressThreshold = 4 * 1024, ChunkSize = 256 * 1024;
        public const long ChunkTimeoutMs = 30_000;
        public static string ClampNickname(string s) => s == null ? null : (s.Length > MaxNickname ? s.Substring(0, MaxNickname) : s);
    }
}
