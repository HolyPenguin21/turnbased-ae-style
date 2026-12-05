namespace Game.Net
{
    // Live challenges and battles between machines (Docs/Multiplayer/Messages.md §3.7, Protocol.md §3.7). The authority
    // (the machine playing the turn) runs the encounter; the participant's mirror repeats every accepted input on the same
    // seed and compares digests. All of them go through the host (A→H→participant and back). Fields in declaration order.
    public enum EncounterKind : byte { Challenge, GroundBattle }

    // Authority → host → participants: the encounter starts (or starts again for a restarted process, the same id).
    public sealed class EncounterOpen : INetMessage
    {
        public NetMessageType Type => NetMessageType.EncounterOpen;
        public string EncounterId;
        public EncounterKind Kind;
        public int Seed;
        public byte[] Setup;
        public string[] ParticipantPlayerIds;

        public void Write(NetWriter w)
        {
            w.WriteString(EncounterId);
            w.WriteByte((byte)Kind);
            w.WriteInt(Seed);
            w.WriteBytes(Setup);
            w.WriteStringArray(ParticipantPlayerIds);
        }

        public static EncounterOpen Read(NetReader r) => new EncounterOpen
        {
            EncounterId = SessionWire.ReadId(r),
            Kind = (EncounterKind)SessionWire.ReadEnum(r, (byte)EncounterKind.GroundBattle),
            Seed = r.ReadInt(),
            Setup = EncounterWire.ReadPayload(r, EncounterWire.MaxSetup),
            ParticipantPlayerIds = r.ReadArray(SessionWire.ReadId, 2, "participants", EncounterWire.MaxParticipants),
        };
    }

    // Participant → host → authority: the participant's own input (the authority executes it or ignores it).
    public sealed class EncounterInput : INetMessage
    {
        public NetMessageType Type => NetMessageType.EncounterInput;
        public string EncounterId;
        public int InputSeq;
        public byte[] Input;

        public void Write(NetWriter w)
        {
            w.WriteString(EncounterId);
            w.WriteInt(InputSeq);
            w.WriteBytes(Input);
        }

        public static EncounterInput Read(NetReader r) => new EncounterInput
        {
            EncounterId = SessionWire.ReadId(r),
            InputSeq = r.ReadInt(),
            Input = EncounterWire.ReadPayload(r, EncounterWire.MaxInput),
        };
    }

    // Authority → host → participants: an accepted input of either side with the authority's digest after it.
    public sealed class EncounterStep : INetMessage
    {
        public NetMessageType Type => NetMessageType.EncounterStep;
        public string EncounterId;
        public int StepSeq;
        public byte[] Input;
        public ulong Digest;

        public void Write(NetWriter w)
        {
            w.WriteString(EncounterId);
            w.WriteInt(StepSeq);
            w.WriteBytes(Input);
            w.WriteULong(Digest);
        }

        public static EncounterStep Read(NetReader r) => new EncounterStep
        {
            EncounterId = SessionWire.ReadId(r),
            StepSeq = r.ReadInt(),
            Input = EncounterWire.ReadPayload(r, EncounterWire.MaxInput),
            Digest = r.ReadULong(),
        };
    }

    // Authority → host → participant: every accepted input 1..UpToStepSeq with its digest (the mirror rebuilds from them).
    public sealed class EncounterResync : INetMessage
    {
        public NetMessageType Type => NetMessageType.EncounterResync;
        public string EncounterId;
        public int UpToStepSeq;
        public JournalEntryDto[] Journal;

        public void Write(NetWriter w)
        {
            w.WriteString(EncounterId);
            w.WriteInt(UpToStepSeq);
            w.WriteArray(Journal, (x, e) => e.Write(x));
        }

        public static EncounterResync Read(NetReader r) => new EncounterResync
        {
            EncounterId = SessionWire.ReadId(r),
            UpToStepSeq = r.ReadInt(),
            Journal = r.ReadArray(JournalEntryDto.Read, JournalEntryDto.MinWireSize, "journal", EncounterWire.MaxJournal),
        };
    }

    // Authority → host → participants: the encounter's result (null: it ended without one — cancelled).
    public sealed class EncounterClose : INetMessage
    {
        public NetMessageType Type => NetMessageType.EncounterClose;
        public string EncounterId;
        public byte[] Result;

        public void Write(NetWriter w)
        {
            w.WriteString(EncounterId);
            w.WriteBytes(Result);
        }

        public static EncounterClose Read(NetReader r) => new EncounterClose
        {
            EncounterId = SessionWire.ReadId(r),
            Result = EncounterWire.ReadPayload(r, EncounterWire.MaxResult),
        };
    }

    // Participant → host → authority: the mirror's digest differs after this step.
    public sealed class EncounterResyncRequest : INetMessage
    {
        public NetMessageType Type => NetMessageType.EncounterResyncRequest;
        public string EncounterId;
        public int MismatchStepSeq;
        public ulong LocalDigest;

        public void Write(NetWriter w)
        {
            w.WriteString(EncounterId);
            w.WriteInt(MismatchStepSeq);
            w.WriteULong(LocalDigest);
        }

        public static EncounterResyncRequest Read(NetReader r) => new EncounterResyncRequest
        {
            EncounterId = SessionWire.ReadId(r),
            MismatchStepSeq = r.ReadInt(),
            LocalDigest = r.ReadULong(),
        };
    }

    // Participant → host → authority: the mirror could not rebuild; the authority's AI takes this side.
    public sealed class EncounterFallback : INetMessage
    {
        public NetMessageType Type => NetMessageType.EncounterFallback;
        public string EncounterId;
        public string Reason;

        public void Write(NetWriter w)
        {
            w.WriteString(EncounterId);
            w.WriteString(Reason);
        }

        public static EncounterFallback Read(NetReader r)
        {
            var m = new EncounterFallback { EncounterId = SessionWire.ReadId(r), Reason = r.ReadString() };
            if (m.Reason != null && m.Reason.Length > EncounterWire.MaxReason) m.Reason = m.Reason.Substring(0, EncounterWire.MaxReason);
            return m;
        }
    }

    // Participant → host → authority: the mirror rebuilt and replayed up to RestoredStepSeq with this digest.
    public sealed class EncounterResynced : INetMessage
    {
        public NetMessageType Type => NetMessageType.EncounterResynced;
        public string EncounterId;
        public int RestoredStepSeq;
        public ulong Digest;

        public void Write(NetWriter w)
        {
            w.WriteString(EncounterId);
            w.WriteInt(RestoredStepSeq);
            w.WriteULong(Digest);
        }

        public static EncounterResynced Read(NetReader r) => new EncounterResynced
        {
            EncounterId = SessionWire.ReadId(r),
            RestoredStepSeq = r.ReadInt(),
            Digest = r.ReadULong(),
        };
    }

    // One accepted input of the journal with the authority's digest after it.
    public struct JournalEntryDto
    {
        internal const int MinWireSize = 16;   // step, the input's length, the digest

        public int StepSeq;
        public byte[] Input;
        public ulong Digest;

        public void Write(NetWriter w)
        {
            w.WriteInt(StepSeq);
            w.WriteBytes(Input);
            w.WriteULong(Digest);
        }

        public static JournalEntryDto Read(NetReader r) => new JournalEntryDto
        {
            StepSeq = r.ReadInt(),
            Input = EncounterWire.ReadPayload(r, EncounterWire.MaxInput),
            Digest = r.ReadULong(),
        };
    }

    internal static class EncounterWire
    {
        internal const int MaxSetup = 256 * 1024;   // a few units and tactic hands in the save's JSON form
        internal const int MaxInput = 1024;         // a challenge input is a dozen bytes; a battle action more
        internal const int MaxResult = 64 * 1024;
        internal const int MaxJournal = 4096;
        internal const int MaxParticipants = 8;
        internal const int MaxReason = 200;

        internal static byte[] ReadPayload(NetReader r, int max)
        {
            byte[] payload = r.ReadBytes();
            if (payload != null && payload.Length > max) throw new NetProtocolException("Encounter payload too long: " + payload.Length);
            return payload;
        }
    }
}
