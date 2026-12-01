namespace Game.Net.Chat
{
    // One chat line as the chat service keeps and shows it (the wire form is Game.Net.ChatBroadcast).
    // Read-only outside the chat module: only the service creates lines.
    public sealed class ChatMessage
    {
        public long Id { get; }
        public NetPeerId Sender { get; }        // NetPeerId.None for system lines
        public string SenderName { get; }
        public string Text { get; }
        public ChatKind Kind { get; }
        public ChatChannel Channel { get; }
        public long TimeUtcMs { get; }

        internal ChatMessage(long id, NetPeerId sender, string senderName, string text, ChatKind kind, ChatChannel channel,
                             long timeUtcMs)
        {
            Id = id;
            Sender = sender;
            SenderName = senderName;
            Text = text;
            Kind = kind;
            Channel = channel;
            TimeUtcMs = timeUtcMs;
        }

        internal static ChatMessage From(ChatBroadcast m) =>
            new ChatMessage(m.MsgId, m.Sender, m.SenderName, m.Text, m.Kind, m.Channel, m.TimeUtcMs);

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
