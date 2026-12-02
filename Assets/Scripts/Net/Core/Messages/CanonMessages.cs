namespace Game.Net
{
    // Canon and turn lease (Docs/Multiplayer/Messages.md §3.4, Protocol.md §3.4, §5). Fields are written in declaration
    // order. S10a declares and registers them; the host and the clients start sending them in S10b and S11a.

    public enum SnapshotPhaseByte : byte { Settled = 0, AwaitingConfirmation = 1 }   // = Game.Turns.SnapshotPhase
    public enum LeaseRejectReason : byte { WrongLease, WrongSender, WrongBase, WrongPhase, WrongPerspective, StateMismatch, DecodeFailed, ApplyFailed }
    public enum LeaseRevokeReason : byte { Timeout, Disconnected, HostDecision }

    // Host → everyone: a new canon.
    public sealed class CanonUpdate : INetMessage
    {
        public NetMessageType Type => NetMessageType.CanonUpdate;
        public SnapshotEnvelopeDto Envelope;

        public void Write(NetWriter w) => Envelope.Write(w);
        public static CanonUpdate Read(NetReader r) => new CanonUpdate { Envelope = SnapshotEnvelopeDto.Read(r) };
    }

    // Host → the lease holder: its turn starts on this canon (Envelope.CanonSeq = BaseCanonSeq). DeadlineUtcMs 0 = no timer.
    public sealed class LeaseGranted : INetMessage
    {
        public NetMessageType Type => NetMessageType.LeaseGranted;
        public string LeaseId;
        public long BaseCanonSeq;
        public long DeadlineUtcMs;
        public SnapshotEnvelopeDto Envelope;

        public void Write(NetWriter w)
        {
            w.WriteString(LeaseId);
            w.WriteLong(BaseCanonSeq);
            w.WriteLong(DeadlineUtcMs);
            Envelope.Write(w);
        }

        public static LeaseGranted Read(NetReader r) => new LeaseGranted
        {
            LeaseId = CanonWire.ReadId(r),
            BaseCanonSeq = r.ReadLong(),
            DeadlineUtcMs = r.ReadLong(),
            Envelope = SnapshotEnvelopeDto.Read(r),
        };
    }

    // Lease holder → host: the finished turn (a Settled snapshot, CanonSeq 0). A repeat of the same send keeps its
    // SubmissionId. Final: the last turn of the match (validation FinalTurnSubmission, S11b).
    public sealed class TurnSubmitted : INetMessage
    {
        public NetMessageType Type => NetMessageType.TurnSubmitted;
        public string LeaseId;
        public string SubmissionId;
        public long BaseCanonSeq;
        public bool Final;
        public SnapshotEnvelopeDto Envelope;

        public void Write(NetWriter w)
        {
            w.WriteString(LeaseId);
            w.WriteString(SubmissionId);
            w.WriteLong(BaseCanonSeq);
            w.WriteBool(Final);
            Envelope.Write(w);
        }

        public static TurnSubmitted Read(NetReader r) => new TurnSubmitted
        {
            LeaseId = CanonWire.ReadId(r),
            SubmissionId = CanonWire.ReadId(r),
            BaseCanonSeq = r.ReadLong(),
            Final = r.ReadBool(),
            Envelope = SnapshotEnvelopeDto.Read(r),
        };
    }

    // Host → the lease holder: the submission failed its checks.
    public sealed class TurnRejected : INetMessage
    {
        public NetMessageType Type => NetMessageType.TurnRejected;
        public string LeaseId;
        public string SubmissionId;
        public LeaseRejectReason Reason;
        public string Text;

        public void Write(NetWriter w)
        {
            w.WriteString(LeaseId);
            w.WriteString(SubmissionId);
            w.WriteByte((byte)Reason);
            w.WriteString(Text);
        }

        public static TurnRejected Read(NetReader r) => new TurnRejected
        {
            LeaseId = CanonWire.ReadId(r),
            SubmissionId = CanonWire.ReadId(r),
            Reason = (LeaseRejectReason)SessionWire.ReadEnum(r, (byte)LeaseRejectReason.ApplyFailed),
            Text = r.ReadString(),
        };
    }

    // Host → the lease holder: the turn is applied. AcceptedCanonSeq 0 — the final turn, which never becomes a canon (S11b).
    public sealed class TurnAccepted : INetMessage
    {
        public NetMessageType Type => NetMessageType.TurnAccepted;
        public string LeaseId;
        public string SubmissionId;
        public long AcceptedCanonSeq;

        public void Write(NetWriter w)
        {
            w.WriteString(LeaseId);
            w.WriteString(SubmissionId);
            w.WriteLong(AcceptedCanonSeq);
        }

        public static TurnAccepted Read(NetReader r) => new TurnAccepted
        {
            LeaseId = CanonWire.ReadId(r),
            SubmissionId = CanonWire.ReadId(r),
            AcceptedCanonSeq = r.ReadLong(),
        };
    }

    // Host → the lease holder: the lease is withdrawn.
    public sealed class LeaseRevoked : INetMessage
    {
        public NetMessageType Type => NetMessageType.LeaseRevoked;
        public string LeaseId;
        public LeaseRevokeReason Reason;

        public void Write(NetWriter w)
        {
            w.WriteString(LeaseId);
            w.WriteByte((byte)Reason);
        }

        public static LeaseRevoked Read(NetReader r) => new LeaseRevoked
        {
            LeaseId = CanonWire.ReadId(r),
            Reason = (LeaseRevokeReason)SessionWire.ReadEnum(r, (byte)LeaseRevokeReason.HostDecision),
        };
    }

    // Host → everyone: the turn timer changed or paused.
    public sealed class TurnTimer : INetMessage
    {
        public NetMessageType Type => NetMessageType.TurnTimer;
        public string PlayerId;
        public long DeadlineUtcMs;
        public bool Paused;

        public void Write(NetWriter w)
        {
            w.WriteString(PlayerId);
            w.WriteLong(DeadlineUtcMs);
            w.WriteBool(Paused);
        }

        public static TurnTimer Read(NetReader r) => new TurnTimer
        {
            PlayerId = CanonWire.ReadId(r),
            DeadlineUtcMs = r.ReadLong(),
            Paused = r.ReadBool(),
        };
    }

    // Client → host: a gap in the canon numbers or a return; the host answers with its last canon.
    public sealed class CanonRequest : INetMessage
    {
        public NetMessageType Type => NetMessageType.CanonRequest;
        public long LastKnownSeq;

        public void Write(NetWriter w) => w.WriteLong(LastKnownSeq);
        public static CanonRequest Read(NetReader r) => new CanonRequest { LastKnownSeq = r.ReadLong() };
    }

    // Host → everyone: any player's turn starts. LeaseId is empty for the host's own and AI turns.
    public sealed class TurnStarted : INetMessage
    {
        public NetMessageType Type => NetMessageType.TurnStarted;
        public string PlayerId;
        public int Round;
        public string LeaseId;

        public void Write(NetWriter w)
        {
            w.WriteString(PlayerId);
            w.WriteInt(Round);
            w.WriteString(LeaseId);
        }

        public static TurnStarted Read(NetReader r) => new TurnStarted
        {
            PlayerId = CanonWire.ReadId(r),
            Round = r.ReadInt(),
            LeaseId = CanonWire.ReadId(r),
        };
    }

    // The wire form of Game.Multiplayer.MatchSnapshotEnvelope (Protocol.md §5). Sha256 is the hash of the uncompressed
    // SaveBytes; SaveBytes is an ordinary match save (the frame compresses it).
    public struct SnapshotEnvelopeDto
    {
        public string MatchId;
        public long CanonSeq;
        public SnapshotPhaseByte Phase;
        public string PerspectivePlayerId;
        public string LeaseHolderPlayerId;   // null or empty for the host's own and AI turns
        public string SchemaHash;
        public byte[] Sha256;
        public byte[] SaveBytes;

        public void Write(NetWriter w)
        {
            w.WriteString(MatchId);
            w.WriteLong(CanonSeq);
            w.WriteByte((byte)Phase);
            w.WriteString(PerspectivePlayerId);
            w.WriteString(LeaseHolderPlayerId);
            w.WriteString(SchemaHash);
            w.WriteBytes(Sha256);
            w.WriteBytes(SaveBytes);
        }

        public static SnapshotEnvelopeDto Read(NetReader r)
        {
            var e = new SnapshotEnvelopeDto
            {
                MatchId = CanonWire.ReadId(r),
                CanonSeq = r.ReadLong(),
                Phase = (SnapshotPhaseByte)SessionWire.ReadEnum(r, (byte)SnapshotPhaseByte.AwaitingConfirmation),
                PerspectivePlayerId = CanonWire.ReadId(r),
                LeaseHolderPlayerId = CanonWire.ReadId(r),
                SchemaHash = CanonWire.ReadId(r),
                Sha256 = r.ReadBytes(),
                SaveBytes = r.ReadBytes(),
            };
            if (e.Sha256 != null && e.Sha256.Length > LobbyWire.MaxHash)
                throw new NetProtocolException("Snapshot hash too long: " + e.Sha256.Length);
            return e;
        }
    }

    internal static class CanonWire
    {
        // Match, player, lease and submission ids are 32-character GUIDs; the schema hash is 64 hex characters.
        internal static string ReadId(NetReader r)
        {
            string id = r.ReadString();
            if (id != null && id.Length > LobbyWire.MaxId) throw new NetProtocolException("Id too long: " + id.Length);
            return id;
        }
    }
}
