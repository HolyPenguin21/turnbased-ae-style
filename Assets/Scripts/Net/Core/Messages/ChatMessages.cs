namespace Game.Net
{
    // Chat messages (Docs/Multiplayer/Messages.md §3.8, Protocol.md §3.8). Fields are written in declaration order.

    public enum ChatKind : byte { Player, System }
    public enum ChatChannel : byte { Lobby, Match }

    // Client → host: a line the player typed. The host sanitizes and rate-limits it before broadcasting.
    public sealed class ChatSend : INetMessage
    {
        public NetMessageType Type => NetMessageType.ChatSend;
        public long ClientMsgId;
        public string Text;

        public void Write(NetWriter w)
        {
            w.WriteLong(ClientMsgId);
            w.WriteString(Text);
        }

        public static ChatSend Read(NetReader r) => new ChatSend
        {
            ClientMsgId = r.ReadLong(),
            Text = ChatWire.ClampText(r.ReadString()),
        };
    }

    // Host → everyone: one chat line. Sender is NetPeerId.None for system lines.
    public sealed class ChatBroadcast : INetMessage
    {
        // MsgId 8 + Sender 8 + two string lengths 2+2 + Kind 1 + Channel 1 + TimeUtcMs 8: no line is shorter on the wire.
        internal const int MinWireSize = 30;

        public NetMessageType Type => NetMessageType.ChatBroadcast;
        public long MsgId;
        public NetPeerId Sender;
        public string SenderName;
        public string Text;
        public ChatKind Kind;
        public ChatChannel Channel;
        public long TimeUtcMs;

        public void Write(NetWriter w)
        {
            w.WriteLong(MsgId);
            w.WritePeer(Sender);
            w.WriteString(SenderName);
            w.WriteString(Text);
            w.WriteByte((byte)Kind);
            w.WriteByte((byte)Channel);
            w.WriteLong(TimeUtcMs);
        }

        public static ChatBroadcast Read(NetReader r) => new ChatBroadcast
        {
            MsgId = r.ReadLong(),
            Sender = r.ReadPeer(),
            SenderName = NetProtocol.ClampNickname(r.ReadString()),
            Text = ChatWire.ClampText(r.ReadString()),
            Kind = (ChatKind)SessionWire.ReadEnum(r, (byte)ChatKind.System),
            Channel = (ChatChannel)SessionWire.ReadEnum(r, (byte)ChatChannel.Match),
            TimeUtcMs = r.ReadLong(),
        };
    }

    // Host → one client: the last lines of the current channel, oldest first.
    public sealed class ChatHistory : INetMessage
    {
        public NetMessageType Type => NetMessageType.ChatHistory;
        public ChatBroadcast[] Messages;

        // Elements are written by their own Write, without a frame header; null → -1 (Messages.md §1).
        public void Write(NetWriter w)
        {
            if (Messages == null) { w.WriteInt(-1); return; }
            w.WriteInt(Messages.Length);
            for (int i = 0; i < Messages.Length; i++) Messages[i].Write(w);
        }

        public static ChatHistory Read(NetReader r)
        {
            int n = r.ReadInt();
            if (n == -1) return new ChatHistory();
            if (n < 0 || n > r.Remaining / ChatBroadcast.MinWireSize) throw new NetProtocolException("Bad chat history length: " + n);
            var messages = new ChatBroadcast[n];
            for (int i = 0; i < n; i++) messages[i] = ChatBroadcast.Read(r);
            return new ChatHistory { Messages = messages };
        }
    }

    internal static class ChatWire
    {
        // The length limit of a read line (Messages.md §1); the host's full rules are Game.Net.Chat.ChatTextRules.
        internal static string ClampText(string s) =>
            s == null || s.Length <= NetProtocol.MaxChat ? s : s.Substring(0, NetProtocol.MaxChat);
    }
}
