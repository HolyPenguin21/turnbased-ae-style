namespace Game.Net
{
    // One chat line as the chat service keeps and shows it (the wire form is ChatBroadcast).
    public sealed class ChatMessage
    {
        public long Id;
        public NetPeerId Sender;        // NetPeerId.None for system lines
        public string SenderName;
        public string Text;
        public ChatKind Kind;
        public ChatChannel Channel;
        public long TimeUtcMs;

        internal static ChatMessage From(ChatBroadcast m) => new ChatMessage
        {
            Id = m.MsgId,
            Sender = m.Sender,
            SenderName = m.SenderName,
            Text = m.Text,
            Kind = m.Kind,
            Channel = m.Channel,
            TimeUtcMs = m.TimeUtcMs,
        };

        internal ChatBroadcast ToBroadcast() => new ChatBroadcast
        {
            MsgId = Id,
            Sender = Sender,
            SenderName = SenderName,
            Text = Text,
            Kind = Kind,
            Channel = Channel,
            TimeUtcMs = TimeUtcMs,
        };
    }
}
