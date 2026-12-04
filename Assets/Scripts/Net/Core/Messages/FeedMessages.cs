namespace Game.Net
{
    // The turn feed (Docs/Multiplayer/Messages.md §3.6, Protocol.md §3.6): what a remote viewer may see of a turn played
    // on another machine, already filtered by that viewer's fog. Fields are written in declaration order.
    public enum FeedEventKind : byte { TurnActivity, ArmyPath, ArmyAppeared, ArmyGone, BattleAt, Strike, BuildingChanged, Notice }
    public enum ArmyGoneReason : byte { Destroyed, LeftView, Merged }
    public enum StrikeKind : byte { Air, Missile, Bomb }

    // The machine playing the turn → host → the viewer (the host sends its own batches directly).
    public sealed class FeedBatch : INetMessage
    {
        public NetMessageType Type => NetMessageType.FeedBatch;
        public string ViewerPlayerId;
        public long CanonSeq;
        public FeedEventDto[] Events;

        public void Write(NetWriter w)
        {
            w.WriteString(ViewerPlayerId);
            w.WriteLong(CanonSeq);
            if (Events == null) { w.WriteInt(-1); return; }
            w.WriteInt(Events.Length);
            for (int i = 0; i < Events.Length; i++) Events[i].Write(w);
        }

        public static FeedBatch Read(NetReader r)
        {
            var batch = new FeedBatch { ViewerPlayerId = SessionWire.ReadId(r), CanonSeq = r.ReadLong() };
            int n = r.ReadInt();
            if (n == -1) return batch;
            if (n < 0 || n > r.Remaining / FeedEventDto.MinWireSize) throw new NetProtocolException("Bad feed length: " + n);
            batch.Events = new FeedEventDto[n];
            for (int i = 0; i < n; i++) batch.Events[i] = FeedEventDto.Read(r);
            return batch;
        }
    }

    // One event; which fields carry what depends on Kind:
    //   TurnActivity    PlayerId (whose turn), Subkind (Game.Ai.AiActivity), Text (its phrase)
    //   ArmyPath        ArmyId, PlayerId (owner), Appearance (null: the viewer knows the army), Hexes (steps the viewer saw)
    //   ArmyAppeared    ArmyId, PlayerId (owner), Appearance, Hexes = [where]
    //   ArmyGone        ArmyId, Hexes = [where], Subkind (ArmyGoneReason)
    //   BattleAt        Hexes = [where], PlayerId (attacker), OtherPlayerId (defender), WinnerPlayerId: null = started,
    //                   "" = ended without a winner, otherwise the winner
    //   Strike          Hexes = [from if HasFrom, to if HasTo] — an end the viewer does not see is not sent; Subkind (StrikeKind)
    //   BuildingChanged Hexes = [where], PlayerId (owner; null: gone), Text (kind key)
    //   Notice          Text
    public struct FeedEventDto
    {
        internal const int MinWireSize = 32;   // kind, time, the null strings/arrays and the flags
        public const int MaxAppearance = 256 * 1024;   // a frozen marker in the save's visual form
        internal const int MaxText = 200;

        public FeedEventKind Kind;
        public long AtMs;
        public string PlayerId;
        public int ArmyId;
        public byte[] Appearance;
        public HexDto[] Hexes;
        public bool HasFrom;
        public bool HasTo;
        public byte Subkind;
        public string Text;
        public string OtherPlayerId;
        public string WinnerPlayerId;

        public void Write(NetWriter w)
        {
            w.WriteByte((byte)Kind);
            w.WriteLong(AtMs);
            w.WriteString(PlayerId);
            w.WriteInt(ArmyId);
            w.WriteBytes(Appearance);
            HexDto.WriteArray(w, Hexes);
            w.WriteBool(HasFrom);
            w.WriteBool(HasTo);
            w.WriteByte(Subkind);
            w.WriteString(Text);
            w.WriteString(OtherPlayerId);
            w.WriteString(WinnerPlayerId);
        }

        public static FeedEventDto Read(NetReader r)
        {
            var e = new FeedEventDto
            {
                Kind = (FeedEventKind)SessionWire.ReadEnum(r, (byte)FeedEventKind.Notice),
                AtMs = r.ReadLong(),
                PlayerId = SessionWire.ReadId(r),
                ArmyId = r.ReadInt(),
                Appearance = r.ReadBytes(),
                Hexes = HexDto.ReadArray(r),
                HasFrom = r.ReadBool(),
                HasTo = r.ReadBool(),
                Subkind = r.ReadByte(),
                Text = r.ReadString(),
                OtherPlayerId = SessionWire.ReadId(r),
                WinnerPlayerId = SessionWire.ReadId(r),
            };
            if (e.Appearance != null && e.Appearance.Length > MaxAppearance)
                throw new NetProtocolException("Feed appearance too long: " + e.Appearance.Length);
            if (e.Text != null && e.Text.Length > MaxText) throw new NetProtocolException("Feed text too long: " + e.Text.Length);
            return e;
        }
    }
}
