namespace Game.Net
{
    // Network identity of a participant: SteamID64 on Steam, a random ulong on the Dev platform.
    public readonly struct NetPeerId : System.IEquatable<NetPeerId>
    {
        public readonly ulong Value;
        public NetPeerId(ulong value) { Value = value; }
        public static readonly NetPeerId None = default;
        public bool IsValid => Value != 0;
        public bool Equals(NetPeerId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is NetPeerId o && Equals(o);
        public override int GetHashCode() => Value.GetHashCode();
        public override string ToString() => Value.ToString("X16");
        public static bool operator ==(NetPeerId a, NetPeerId b) => a.Value == b.Value;
        public static bool operator !=(NetPeerId a, NetPeerId b) => a.Value != b.Value;
    }
}
