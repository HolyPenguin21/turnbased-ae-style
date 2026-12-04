namespace Game.Net
{
    // Decisions outside one's own turn (Docs/Multiplayer/Messages.md §3.5, Protocol.md §3.5). Fields are written in
    // declaration order. The host is the arbiter: the requester applies only DecisionClosed, never DecisionResponse.

    // The wire form of the decision's kind; the game's own enum is Game.Core.DecisionKind (the bridge maps one to the other).
    public enum DecisionKind : byte { AntiAirFire, InitiativePurchase, Acknowledge }
    public enum DecisionOutcome : byte { Answered, TimedOut, Cancelled, OwnerReplacedByAi }

    // Requester → host → the owner: a decision of the owner is open until the host closes it.
    public sealed class DecisionRequest : INetMessage
    {
        public NetMessageType Type => NetMessageType.DecisionRequest;
        public string DecisionId;
        public DecisionContextDto Context;
        public DecisionKind Kind;
        public string OwnerPlayerId;
        public long DeadlineUtcMs;
        public byte[] Payload;

        public void Write(NetWriter w)
        {
            w.WriteString(DecisionId);
            Context.Write(w);
            w.WriteByte((byte)Kind);
            w.WriteString(OwnerPlayerId);
            w.WriteLong(DeadlineUtcMs);
            w.WriteBytes(Payload);
        }

        public static DecisionRequest Read(NetReader r) => new DecisionRequest
        {
            DecisionId = SessionWire.ReadId(r),
            Context = DecisionContextDto.Read(r),
            Kind = (DecisionKind)SessionWire.ReadEnum(r, (byte)DecisionKind.Acknowledge),
            OwnerPlayerId = SessionWire.ReadId(r),
            DeadlineUtcMs = r.ReadLong(),
            Payload = DecisionWire.ReadPayload(r),
        };
    }

    // The owner → host: the owner's choice (the host closes the decision with it, or ignores a late one).
    public sealed class DecisionResponse : INetMessage
    {
        public NetMessageType Type => NetMessageType.DecisionResponse;
        public string DecisionId;
        public byte[] ChoicePayload;

        public void Write(NetWriter w)
        {
            w.WriteString(DecisionId);
            w.WriteBytes(ChoicePayload);
        }

        public static DecisionResponse Read(NetReader r) => new DecisionResponse
        {
            DecisionId = SessionWire.ReadId(r),
            ChoicePayload = DecisionWire.ReadPayload(r),
        };
    }

    // Requester → host: the request is withdrawn (the operation that waited for it is gone).
    public sealed class DecisionCancelled : INetMessage
    {
        public NetMessageType Type => NetMessageType.DecisionCancelled;
        public string DecisionId;

        public void Write(NetWriter w) => w.WriteString(DecisionId);
        public static DecisionCancelled Read(NetReader r) => new DecisionCancelled { DecisionId = SessionWire.ReadId(r) };
    }

    // Host → the requester and the owner: the decision's one final state. ChoicePayload only with Answered.
    public sealed class DecisionClosed : INetMessage
    {
        public NetMessageType Type => NetMessageType.DecisionClosed;
        public string DecisionId;
        public DecisionOutcome Outcome;
        public byte[] ChoicePayload;

        public void Write(NetWriter w)
        {
            w.WriteString(DecisionId);
            w.WriteByte((byte)Outcome);
            w.WriteBytes(ChoicePayload);
        }

        public static DecisionClosed Read(NetReader r) => new DecisionClosed
        {
            DecisionId = SessionWire.ReadId(r),
            Outcome = (DecisionOutcome)SessionWire.ReadEnum(r, (byte)DecisionOutcome.OwnerReplacedByAi),
            ChoicePayload = DecisionWire.ReadPayload(r),
        };
    }

    // Where the decision was asked: the round, the requester's phase (a Game.Turns.StrategicTurnPhase value) and its
    // lease (null outside a lease: the initiative purchase, the host's own turn).
    public struct DecisionContextDto
    {
        public int Round;
        public byte Phase;
        public string LeaseId;

        public void Write(NetWriter w)
        {
            w.WriteInt(Round);
            w.WriteByte(Phase);
            w.WriteString(LeaseId);
        }

        public static DecisionContextDto Read(NetReader r) => new DecisionContextDto
        {
            Round = r.ReadInt(),
            Phase = r.ReadByte(),
            LeaseId = SessionWire.ReadId(r),
        };
    }

    internal static class DecisionWire
    {
        internal const int MaxPayload = 4096;   // an AA view or a list of initiative contributions is far smaller

        internal static byte[] ReadPayload(NetReader r)
        {
            byte[] payload = r.ReadBytes();
            if (payload != null && payload.Length > MaxPayload) throw new NetProtocolException("Decision payload too long: " + payload.Length);
            return payload;
        }
    }
}
