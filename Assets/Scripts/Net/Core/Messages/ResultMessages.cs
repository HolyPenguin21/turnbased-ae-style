namespace Game.Net
{
    // The match result (Docs/Multiplayer/Messages.md §3.10, Protocol.md §3.10). Fields are written in declaration order.

    // Host → everyone: a player is out of the match (announced by the host only).
    public sealed class PlayerEliminated : INetMessage
    {
        public NetMessageType Type => NetMessageType.PlayerEliminated;
        public string PlayerId;
        public int Round;

        public void Write(NetWriter w)
        {
            w.WriteString(PlayerId);
            w.WriteInt(Round);
        }

        public static PlayerEliminated Read(NetReader r) => new PlayerEliminated
        {
            PlayerId = SessionWire.ReadId(r),
            Round = r.ReadInt(),
        };
    }

    // Host → every human, the eliminated included: the match is over, with the one immutable final map of the host's
    // finished world. WinnerPlayerId null = a draw. A repeat (a return, a CanonRequest after the end) is the same instance.
    public sealed class MatchFinished : INetMessage
    {
        public NetMessageType Type => NetMessageType.MatchFinished;
        public string MatchId;
        public string WinnerPlayerId;
        public int Round;
        public FinalSnapshotDto Snapshot;

        public void Write(NetWriter w)
        {
            w.WriteString(MatchId);
            w.WriteString(WinnerPlayerId);
            w.WriteInt(Round);
            Snapshot.Write(w);
        }

        public static MatchFinished Read(NetReader r) => new MatchFinished
        {
            MatchId = SessionWire.ReadId(r),
            WinnerPlayerId = SessionWire.ReadId(r),
            Round = r.ReadInt(),
            Snapshot = FinalSnapshotDto.Read(r),
        };
    }

    // The finished match's map: an ordinary match save checked in the FinalReview mode. No canon number, no lease, no
    // right to act. Sha256 is the hash of the uncompressed SaveBytes (32 bytes); the frame compresses SaveBytes.
    public struct FinalSnapshotDto
    {
        public string PerspectivePlayerId;
        public string SchemaHash;
        public byte[] Sha256;
        public byte[] SaveBytes;

        public void Write(NetWriter w)
        {
            w.WriteString(PerspectivePlayerId);
            w.WriteString(SchemaHash);
            w.WriteBytes(Sha256);
            w.WriteBytes(SaveBytes);
        }

        public static FinalSnapshotDto Read(NetReader r) => new FinalSnapshotDto
        {
            PerspectivePlayerId = SessionWire.ReadId(r),
            SchemaHash = SessionWire.ReadId(r),
            Sha256 = SessionWire.ReadHash(r),
            SaveBytes = r.ReadBytes(),
        };
    }
}
