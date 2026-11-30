namespace Game.Net
{
    // Session messages (Docs/Multiplayer/Messages.md §3.1). S01 declares only Chunk; the rest arrive with S02.

    // One piece of a frame larger than NetProtocol.ChunkSize (Protocol.md §1).
    public sealed class Chunk : INetMessage
    {
        public NetMessageType Type => NetMessageType.Chunk;
        public uint TransferId;
        public ushort Index;
        public ushort Count;
        public int TotalLength;
        public byte[] Sha256;   // sha256 of the whole frame; only in Index == 0, otherwise null
        public byte[] Data;

        public void Write(NetWriter w)
        {
            w.WriteUInt(TransferId);
            w.WriteUShort(Index);
            w.WriteUShort(Count);
            w.WriteInt(TotalLength);
            w.WriteBytes(Sha256);
            w.WriteBytes(Data);
        }

        public static Chunk Read(NetReader r) => new Chunk
        {
            TransferId = r.ReadUInt(),
            Index = r.ReadUShort(),
            Count = r.ReadUShort(),
            TotalLength = r.ReadInt(),
            Sha256 = r.ReadBytes(),
            Data = r.ReadBytes(),
        };
    }
}
