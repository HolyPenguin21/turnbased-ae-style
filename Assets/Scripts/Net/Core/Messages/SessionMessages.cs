using System;

namespace Game.Net
{
    // Session messages (Docs/Multiplayer/Messages.md §3.1). Fields are written in declaration order.

    public enum RejectReason : byte { VersionMismatch, WrongPassword, LobbyFull, Kicked, MatchInProgress, Banned, TokenPeerMismatch }
    public enum DisconnectReason : byte { Normal, HostLeft, ProtocolError, Kicked, Timeout }
    public enum MemberState : byte { Connected, Lost }

    // First message of a client after the transport connected. Carries no peer: the host takes it from the transport.
    public sealed class Hello : INetMessage
    {
        public NetMessageType Type => NetMessageType.Hello;
        public string BuildHash;
        public string DisplayName;
        public string PasswordHash;     // null = no password
        public string ReconnectToken;   // null = first join
        public ResumeInfo Resume;       // never null; empty on first join

        public void Write(NetWriter w)
        {
            w.WriteString(BuildHash);
            w.WriteString(DisplayName);
            w.WriteString(PasswordHash);
            w.WriteString(ReconnectToken);
            Resume.Write(w);
        }

        public static Hello Read(NetReader r) => new Hello
        {
            BuildHash = r.ReadString(),
            DisplayName = NetProtocol.ClampNickname(r.ReadString()),
            PasswordHash = r.ReadString(),
            ReconnectToken = r.ReadString(),
            Resume = ResumeInfo.Read(r),
        };
    }

    // What a returning client already has (Protocol.md §3.9, branches A/B/C). Filled by the bridge (S18b).
    public struct ResumeInfo
    {
        public long LastAppliedCanonSeq;     // 0 = none
        public string ActiveLeaseId;         // null = none
        public string PendingSubmissionId;   // null = none
        public string[] ActiveEncounterIds;  // empty = none

        public void Write(NetWriter w)
        {
            w.WriteLong(LastAppliedCanonSeq);
            w.WriteString(ActiveLeaseId);
            w.WriteString(PendingSubmissionId);
            w.WriteStringArray(ActiveEncounterIds ?? Array.Empty<string>());
        }

        public static ResumeInfo Read(NetReader r) => new ResumeInfo
        {
            LastAppliedCanonSeq = r.ReadLong(),
            ActiveLeaseId = r.ReadString(),
            PendingSubmissionId = r.ReadString(),
            ActiveEncounterIds = r.ReadStringArray() ?? Array.Empty<string>(),
        };
    }

    public struct RosterEntry
    {
        // Peer 8 + name length 2 + slot 4 + ping 4 + state 1: no entry is shorter on the wire.
        internal const int MinWireSize = 19;

        public NetPeerId Peer;
        public string Name;
        public int SlotIndex;
        public int PingMs;
        public MemberState State;

        public void Write(NetWriter w)
        {
            w.WritePeer(Peer);
            w.WriteString(Name);
            w.WriteInt(SlotIndex);
            w.WriteInt(PingMs);
            w.WriteByte((byte)State);
        }

        public static RosterEntry Read(NetReader r) => new RosterEntry
        {
            Peer = r.ReadPeer(),
            Name = NetProtocol.ClampNickname(r.ReadString()),
            SlotIndex = r.ReadInt(),
            PingMs = r.ReadInt(),
            State = (MemberState)SessionWire.ReadEnum(r, (byte)MemberState.Lost),
        };

        // null → -1, as every array (Messages.md §1).
        internal static void WriteArray(NetWriter w, RosterEntry[] entries)
        {
            if (entries == null) { w.WriteInt(-1); return; }
            w.WriteInt(entries.Length);
            for (int i = 0; i < entries.Length; i++) entries[i].Write(w);
        }

        internal static RosterEntry[] ReadArray(NetReader r)
        {
            int n = r.ReadInt();
            if (n == -1) return null;
            if (n < 0 || n > r.Remaining / MinWireSize) throw new NetProtocolException("Bad roster length: " + n);
            var result = new RosterEntry[n];
            for (int i = 0; i < n; i++) result[i] = Read(r);
            return result;
        }
    }

    public sealed class Welcome : INetMessage
    {
        public NetMessageType Type => NetMessageType.Welcome;
        public NetPeerId YourPeer;
        public string SessionId;
        public string ReconnectToken;
        public RosterEntry[] Roster;

        public void Write(NetWriter w)
        {
            w.WritePeer(YourPeer);
            w.WriteString(SessionId);
            w.WriteString(ReconnectToken);
            RosterEntry.WriteArray(w, Roster);
        }

        public static Welcome Read(NetReader r) => new Welcome
        {
            YourPeer = r.ReadPeer(),
            SessionId = r.ReadString(),
            ReconnectToken = r.ReadString(),
            Roster = RosterEntry.ReadArray(r),
        };
    }

    public sealed class Reject : INetMessage
    {
        public NetMessageType Type => NetMessageType.Reject;
        public RejectReason Reason;
        public string Text;

        public void Write(NetWriter w)
        {
            w.WriteByte((byte)Reason);
            w.WriteString(Text);
        }

        public static Reject Read(NetReader r) => new Reject
        {
            Reason = (RejectReason)SessionWire.ReadEnum(r, (byte)RejectReason.TokenPeerMismatch),
            Text = r.ReadString(),
        };
    }

    public sealed class Disconnect : INetMessage
    {
        public NetMessageType Type => NetMessageType.Disconnect;
        public DisconnectReason Reason;
        public string Text;

        public void Write(NetWriter w)
        {
            w.WriteByte((byte)Reason);
            w.WriteString(Text);
        }

        public static Disconnect Read(NetReader r) => new Disconnect
        {
            Reason = (DisconnectReason)SessionWire.ReadEnum(r, (byte)DisconnectReason.Timeout),
            Text = r.ReadString(),
        };
    }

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

    public sealed class Ping : INetMessage
    {
        public NetMessageType Type => NetMessageType.Ping;
        public long SentAtMs;
        public void Write(NetWriter w) => w.WriteLong(SentAtMs);
        public static Ping Read(NetReader r) => new Ping { SentAtMs = r.ReadLong() };
    }

    public sealed class Pong : INetMessage
    {
        public NetMessageType Type => NetMessageType.Pong;
        public long SentAtMs;
        public void Write(NetWriter w) => w.WriteLong(SentAtMs);
        public static Pong Read(NetReader r) => new Pong { SentAtMs = r.ReadLong() };
    }

    public sealed class RosterUpdate : INetMessage
    {
        public NetMessageType Type => NetMessageType.RosterUpdate;
        public RosterEntry[] Members;
        public void Write(NetWriter w) => RosterEntry.WriteArray(w, Members);
        public static RosterUpdate Read(NetReader r) => new RosterUpdate { Members = RosterEntry.ReadArray(r) };
    }

    public sealed class Kick : INetMessage
    {
        public NetMessageType Type => NetMessageType.Kick;
        public string Reason;
        public void Write(NetWriter w) => w.WriteString(Reason);
        public static Kick Read(NetReader r) => new Kick { Reason = r.ReadString() };
    }

    internal static class SessionWire
    {
        internal const int MaxId = 64;     // match, player, lease, submission and deck ids (32-character GUIDs); schema hash text
        internal const int MaxHash = 64;   // a sha256 is 32 bytes

        // An id longer than MaxId is malformed data.
        internal static string ReadId(NetReader r)
        {
            string id = r.ReadString();
            if (id != null && id.Length > MaxId) throw new NetProtocolException("Id too long: " + id.Length);
            return id;
        }

        // A hash longer than MaxHash bytes is malformed data.
        internal static byte[] ReadHash(NetReader r)
        {
            byte[] hash = r.ReadBytes();
            if (hash != null && hash.Length > MaxHash) throw new NetProtocolException("Hash too long: " + hash.Length);
            return hash;
        }

        // Enums travel as one byte (Messages.md §1); a value outside the enum is malformed data.
        internal static byte ReadEnum(NetReader r, byte max)
        {
            byte v = r.ReadByte();
            if (v > max) throw new NetProtocolException("Bad enum value: " + v);
            return v;
        }
    }
}
