#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Net.Chat;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class ChatServiceTests
    {
        private static readonly NetPeerId A = new NetPeerId(2), B = new NetPeerId(3), C = new NetPeerId(4);

        private SessionTestKit kit;
        private ChatService hostChat;

        [SetUp]
        public void SetUp()
        {
            kit = new SessionTestKit { Now = 1_000_000 };
            hostChat = HostChat();
        }

        private ChatService HostChat() =>
            new ChatService(kit.Host, true, () => kit.Now, new ChatMuteList(), peer => kit.Host.Roster.Find(peer)?.Name);

        // A client whose chat exists before it connects, as the lobby does it.
        private ChatService JoinWithChat(ulong peer, string name, ChatMuteList mutes = null)
        {
            ClientSession client = kit.Client(peer);
            var chat = new ChatService(client, false, () => kit.Now, mutes ?? new ChatMuteList(), null);
            client.Connect("host", name, null, null, default);
            kit.Pump();
            Assert.That(client.State, Is.EqualTo(ClientState.Connected));
            return chat;
        }

        private static List<ChatMessage> Players(ChatService chat) =>
            chat.Visible.Where(m => m.Kind == ChatKind.Player).ToList();

        [Test]
        public void BroadcastToAll()
        {
            ChatService a = JoinWithChat(2, "A"), b = JoinWithChat(3, "B");
            var receivedByB = new List<ChatMessage>();
            b.Received += receivedByB.Add;

            a.Send("  hello <b>  ");
            kit.Pump();

            foreach (ChatService chat in new[] { hostChat, a, b })
            {
                ChatMessage line = Players(chat).Single();
                Assert.That(line.SenderName, Is.EqualTo("A"));
                Assert.That(line.Sender, Is.EqualTo(A));
                Assert.That(line.Text, Is.EqualTo("hello ‹b>"));
                Assert.That(line.TimeUtcMs, Is.EqualTo(kit.Now));
            }
            Assert.That(receivedByB.Where(m => m.Kind == ChatKind.Player).Select(m => m.Text), Is.EqualTo(new[] { "hello ‹b>" }));

            hostChat.Send("from host");
            kit.Pump();
            Assert.That(Players(b).Last().SenderName, Is.EqualTo("H"));
            Assert.That(Players(b).Last().Sender, Is.EqualTo(SessionTestKit.HostPeer));
            Assert.That(a.LocalPeer, Is.EqualTo(A));
            Assert.That(hostChat.LocalPeer, Is.EqualTo(SessionTestKit.HostPeer));
        }

        [Test]
        public void MutedHiddenOnlyForMuter()
        {
            ChatService a = JoinWithChat(2, "A");
            var mutesOfB = new ChatMuteList();
            mutesOfB.Mute(A);
            ChatService b = JoinWithChat(3, "B", mutesOfB);
            var receivedByB = new List<ChatMessage>();
            b.Received += receivedByB.Add;

            a.Send("hi");
            kit.Pump();

            Assert.That(Players(b), Is.Empty);
            Assert.That(receivedByB, Is.Empty);
            Assert.That(Players(hostChat).Single().Text, Is.EqualTo("hi"));
            Assert.That(Players(a).Single().Text, Is.EqualTo("hi"));

            mutesOfB.Unmute(A);
            Assert.That(Players(b).Single().Text, Is.EqualTo("hi"), "muting hides lines, it does not drop them");
        }

        [Test]
        public void SystemNotMuted()
        {
            JoinWithChat(2, "A");
            var mutesOfB = new ChatMuteList();
            mutesOfB.Mute(A);
            ChatService b = JoinWithChat(3, "B", mutesOfB);

            hostChat.PostSystem("A joined");
            kit.Pump();

            Assert.That(b.Visible.Last().Kind, Is.EqualTo(ChatKind.System));
            Assert.That(b.Visible.Last().Text, Is.EqualTo("A joined"));
            Assert.That(b.Visible.Last().Sender, Is.EqualTo(NetPeerId.None));
        }

        [Test]
        public void LateJoinerGetsHistory()
        {
            // A was in the session before the chat started: no "A joined" line in the history.
            hostChat.Detach();
            kit.Join(2, "A");
            hostChat = HostChat();
            var a = new ChatService(kit.Transports.Keys.Single(), false, () => kit.Now, new ChatMuteList(), null);
            a.Send("one");
            kit.Pump();
            hostChat.Send("two");
            hostChat.Send("three");
            kit.Pump();
            var resets = 0;

            ClientSession client = kit.Client(4);
            var c = new ChatService(client, false, () => kit.Now, new ChatMuteList(), null);
            c.VisibleReset += () => resets++;
            client.Connect("host", "C", null, null, default);
            kit.Pump();

            Assert.That(c.Visible.Count, Is.EqualTo(3));
            Assert.That(c.Visible.Select(m => m.Text), Is.EqualTo(new[] { "one", "two", "three" }));
            Assert.That(resets, Is.EqualTo(1));
            // The others are told; the newcomer's history already ends before its own "joined".
            Assert.That(a.Visible.Last().Text, Is.EqualTo("C joined"));
            Assert.That(hostChat.Visible.Last().Text, Is.EqualTo("C joined"));
        }

        [Test]
        public void SpamCut()
        {
            ChatService a = JoinWithChat(2, "A"), b = JoinWithChat(3, "B");

            for (int i = 0; i < 7; i++) a.Send("spam " + i);
            kit.Pump();

            Assert.That(Players(hostChat), Has.Count.EqualTo(5));
            Assert.That(Players(b), Has.Count.EqualTo(5));
            Assert.That(a.Visible.Count(m => m.Kind == ChatKind.System && m.Text == ChatService.TooFastText), Is.EqualTo(2));
            Assert.That(b.Visible.Any(m => m.Text == ChatService.TooFastText), Is.False, "only the sender is warned");
            Assert.That(hostChat.Visible.Any(m => m.Text == ChatService.TooFastText), Is.False);

            kit.Now += 5000;
            a.Send("later");
            kit.Pump();
            Assert.That(Players(b).Last().Text, Is.EqualTo("later"));
        }

        [Test]
        public void MembershipLinesUseTheLastKnownName()
        {
            ClientSession clientA = kit.Client(2);
            var a = new ChatService(clientA, false, () => kit.Now, new ChatMuteList(), null);
            clientA.Connect("host", "A", null, null, default);
            kit.Pump();
            JoinWithChat(3, "B");

            kit.Host.Kick(B, "bye");
            kit.Pump();
            kit.Net.DropConnection(A);
            kit.Pump();

            Assert.That(hostChat.Visible.Select(m => m.Text),
                Is.EqualTo(new[] { "A joined", "B joined", "B left", "A lost connection" }));
            Assert.That(a.Visible.Select(m => m.Text), Is.EqualTo(new[] { "B joined", "B left" }));
        }

        [Test]
        public void HistoryKeepsTheLast100()
        {
            ChatService a = JoinWithChat(2, "A");
            for (int i = 0; i < ChatService.HistoryLimit + 5; i++) hostChat.Send("line " + i);
            kit.Pump();
            foreach (ChatService chat in new[] { hostChat, a })
            {
                Assert.That(chat.Visible, Has.Count.EqualTo(ChatService.HistoryLimit));
                Assert.That(chat.Visible.First().Text, Is.EqualTo("line 5"));
            }

            ClientSession late = kit.Client(4);
            var c = new ChatService(late, false, () => kit.Now, new ChatMuteList(), null);
            late.Connect("host", "C", null, null, default);
            kit.Pump();

            Assert.That(c.Visible, Has.Count.EqualTo(ChatService.HistoryLimit));
            Assert.That(c.Visible.First().Text, Is.EqualTo("line 5"));
        }

        [Test]
        public void ChannelChangeClearsHistory()
        {
            ChatService a = JoinWithChat(2, "A");
            hostChat.Send("lobby line");
            kit.Pump();

            hostChat.SetChannel(ChatChannel.Match);
            a.SetChannel(ChatChannel.Match);
            Assert.That(hostChat.Visible, Is.Empty);
            Assert.That(a.Visible, Is.Empty);
            hostChat.Send("match line");
            kit.Pump();

            Assert.That(a.Visible.Single().Channel, Is.EqualTo(ChatChannel.Match));
            ClientSession late = kit.Client(4);
            var c = new ChatService(late, false, () => kit.Now, new ChatMuteList(), null);
            late.Connect("host", "C", null, null, default);
            kit.Pump();
            Assert.That(c.Visible.Select(m => m.Text), Is.EqualTo(new[] { "match line" }));
        }

        [Test]
        public void DetachedServiceIgnoresTheSession()
        {
            ChatService a = JoinWithChat(2, "A");
            int received = 0;
            a.Received += _ => received++;
            hostChat.Detach();

            a.Send("hi");
            kit.Pump();
            JoinWithChat(4, "C");

            Assert.That(received, Is.EqualTo(0));
            Assert.That(hostChat.Visible.Where(m => m.Kind == ChatKind.Player), Is.Empty);
        }

        [Test]
        public void ChatMessagesRoundTrip()
        {
            NetMessageCodec codec = SessionTestKit.Codec();
            var line = new ChatBroadcast
            {
                MsgId = 7, Sender = A, SenderName = "A", Text = "Привет 👋", Kind = ChatKind.Player,
                Channel = ChatChannel.Match, TimeUtcMs = 123,
            };
            Assert.That(codec.TryDecode(codec.Encode(new ChatHistory { Messages = new[] { line, line } }),
                out INetMessage decoded, out string error), Is.True, error);
            ChatBroadcast back = ((ChatHistory)decoded).Messages[1];
            Assert.That(back.Text, Is.EqualTo("Привет 👋"));
            Assert.That(back.Channel, Is.EqualTo(ChatChannel.Match));
            Assert.That(back.Sender, Is.EqualTo(A));

            Assert.That(codec.TryDecode(codec.Encode(new ChatSend { ClientMsgId = 1, Text = new string('x', 300) }),
                out decoded, out error), Is.True, error);
            Assert.That(((ChatSend)decoded).Text, Has.Length.EqualTo(NetProtocol.MaxChat));
        }
    }
}
#endif
