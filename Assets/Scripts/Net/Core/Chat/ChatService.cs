using System;
using System.Collections.Generic;

namespace Game.Net
{
    // The one chat of a session (lobby and match, Protocol.md §3.8). The host sanitizes, rate-limits, numbers and
    // broadcasts every line and keeps the history of the current channel for those who join or return; a client
    // sends ChatSend and shows what the host broadcasts. Muting is local: muted senders are hidden here only, system
    // lines are never hidden. Single-threaded: everything runs from the session's Tick or the caller's frame.
    public sealed class ChatService
    {
        public const int HistoryLimit = 100;
        public const string TooFastText = "You are sending messages too fast.";
        private const string UnknownName = "Player";

        private readonly HostSession host;          // null on a client
        private readonly ClientSession client;      // null on the host
        private readonly Func<long> clockMs;
        private readonly ChatMuteList mutes;
        private readonly Func<NetPeerId, string> nameOf;
        private readonly ChatRateLimiter limiter = new ChatRateLimiter();
        // Host: the history of the channel; client: what the host sent. Muted senders are filtered out by Visible.
        private readonly List<ChatMessage> lines = new List<ChatMessage>();
        private readonly List<ChatMessage> visible = new List<ChatMessage>();
        // Last known names: a member who left is no longer in the roster when its "left" line is written.
        private readonly Dictionary<NetPeerId, string> names = new Dictionary<NetPeerId, string>();
        private readonly NetPeerId hostPeer;
        private long lastMsgId;
        private long lastClientMsgId;
        private bool detached;

        // nameOf: the display name of a member (the host's roster); unused on a client, where names come with the line.
        public ChatService(NetSession session, bool isHost, Func<long> clockMs, ChatMuteList mutes,
                           Func<NetPeerId, string> nameOf)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            this.clockMs = clockMs ?? throw new ArgumentNullException(nameof(clockMs));
            this.mutes = mutes ?? new ChatMuteList();
            this.nameOf = nameOf ?? (_ => null);
            if (isHost)
            {
                host = session as HostSession ?? throw new ArgumentException("The host chat needs a HostSession", nameof(session));
                foreach (SessionMember member in host.Roster.Members)
                {
                    if (member.SlotIndex == 0) hostPeer = member.Peer;
                    NameOf(member.Peer);
                }
                host.Subscribe<ChatSend>(OnChatSend);
                host.MemberJoined += OnMemberJoined;
                host.MemberLeft += OnMemberLeft;
                host.MemberLost += OnMemberLost;
                host.MemberReturned += OnMemberReturned;
            }
            else
            {
                client = session as ClientSession ?? throw new ArgumentException("The client chat needs a ClientSession", nameof(session));
                client.Subscribe<ChatBroadcast>(OnChatBroadcast);
                client.Subscribe<ChatHistory>(OnChatHistory);
            }
        }

        public bool IsHost => host != null;
        // This machine's peer: the host's own, or the client's once Welcome arrived.
        public NetPeerId LocalPeer => host != null ? hostPeer : client.LocalPeer;
        public ChatChannel Channel { get; private set; }

        // Without muted senders, oldest first, at most HistoryLimit lines.
        public IReadOnlyList<ChatMessage> Visible
        {
            get
            {
                visible.Clear();
                foreach (ChatMessage line in lines)
                    if (IsShown(line)) visible.Add(line);
                return visible;
            }
        }

        // A line that passes the mute filter (system lines always do).
        public event Action<ChatMessage> Received;
        // Visible was replaced as a whole (history from the host, channel change): redraw it from Visible.
        public event Action VisibleReset;

        // A new channel starts empty: its history is not mixed with the previous one.
        public void SetChannel(ChatChannel channel)
        {
            if (detached) return;
            Channel = channel;
            lines.Clear();
            VisibleReset?.Invoke();
        }

        // Client → ChatSend; host → broadcast at once. An empty line is not sent.
        public void Send(string text)
        {
            if (detached) return;
            string clean = ChatTextRules.Sanitize(text);
            if (clean == null) return;
            if (client != null)
            {
                client.Send(new ChatSend { ClientMsgId = ++lastClientMsgId, Text = clean });
                return;
            }
            Publish(hostPeer, NameOf(hostPeer), clean, ChatKind.Player, default);
        }

        // Host only: a system line for everyone (S08+: "<name> is ready", "Turn <n>: <name>", ...).
        public void PostSystem(string text)
        {
            if (detached) return;
            if (host == null) throw new InvalidOperationException("Only the host posts system chat lines");
            PostSystem(text, default);
        }

        // Stops handling the session (subscriptions to the session's messages cannot be removed, so they go idle).
        public void Detach()
        {
            if (detached) return;
            detached = true;
            if (host != null)
            {
                host.MemberJoined -= OnMemberJoined;
                host.MemberLeft -= OnMemberLeft;
                host.MemberLost -= OnMemberLost;
                host.MemberReturned -= OnMemberReturned;
            }
            Received = null;
            VisibleReset = null;
        }

        private void PostSystem(string text, NetPeerId except)
        {
            if (string.IsNullOrEmpty(text)) return;
            Publish(NetPeerId.None, null, text, ChatKind.System, except);
        }

        // Host: number the line, send it to the members (but `except`), keep it in the history and show it here.
        private void Publish(NetPeerId sender, string senderName, string text, ChatKind kind, NetPeerId except)
        {
            var line = new ChatMessage
            {
                Id = ++lastMsgId,
                Sender = sender,
                SenderName = senderName,
                Text = text,
                Kind = kind,
                Channel = Channel,
                TimeUtcMs = clockMs(),
            };
            host.Broadcast(line.ToBroadcast(), except);
            Add(line);
        }

        private void OnChatSend(ChatSend m, NetPeerId from)
        {
            if (detached) return;
            string text = ChatTextRules.Sanitize(m.Text);
            if (text == null) return;
            long now = clockMs();
            if (!limiter.TryAccept(from, now))
            {
                // Only the sender is told; the warning is not part of the history.
                host.SendTo(from, new ChatBroadcast
                {
                    MsgId = ++lastMsgId, Sender = NetPeerId.None, Text = TooFastText,
                    Kind = ChatKind.System, Channel = Channel, TimeUtcMs = now,
                });
                return;
            }
            Publish(from, NameOf(from), text, ChatKind.Player, default);
        }

        // The newcomer gets the history first; the "joined" line goes to the others (the newcomer knows it joined).
        private void OnMemberJoined(NetPeerId peer)
        {
            host.SendTo(peer, History());
            PostSystem(NameOf(peer) + " joined", peer);
        }

        private void OnMemberReturned(NetPeerId peer, ResumeInfo resume)
        {
            host.SendTo(peer, History());
            PostSystem(NameOf(peer) + " reconnected", peer);
        }

        private void OnMemberLeft(NetPeerId peer) => PostSystem(NameOf(peer) + " left");
        private void OnMemberLost(NetPeerId peer) => PostSystem(NameOf(peer) + " lost connection");

        private ChatHistory History()
        {
            var messages = new ChatBroadcast[lines.Count];
            for (int i = 0; i < lines.Count; i++) messages[i] = lines[i].ToBroadcast();
            return new ChatHistory { Messages = messages };
        }

        private void OnChatBroadcast(ChatBroadcast m, NetPeerId from)
        {
            if (detached) return;
            Add(ChatMessage.From(m));
        }

        private void OnChatHistory(ChatHistory m, NetPeerId from)
        {
            if (detached) return;
            lines.Clear();
            ChatBroadcast[] messages = m.Messages ?? Array.Empty<ChatBroadcast>();
            int first = Math.Max(0, messages.Length - HistoryLimit);
            for (int i = first; i < messages.Length; i++) lines.Add(ChatMessage.From(messages[i]));
            VisibleReset?.Invoke();
        }

        private void Add(ChatMessage line)
        {
            lines.Add(line);
            if (lines.Count > HistoryLimit) lines.RemoveAt(0);
            if (IsShown(line)) Received?.Invoke(line);
        }

        private bool IsShown(ChatMessage line) => line.Kind == ChatKind.System || !mutes.IsMuted(line.Sender);

        private string NameOf(NetPeerId peer)
        {
            string name = nameOf(peer);
            if (name != null) names[peer] = name;
            else names.TryGetValue(peer, out name);
            return name ?? UnknownName;
        }
    }
}
