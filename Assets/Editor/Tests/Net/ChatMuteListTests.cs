#if UNITY_INCLUDE_TESTS
using Game.Net;
using Game.Net.Chat;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class ChatMuteListTests
    {
        [Test]
        public void RoundTrip()
        {
            var a = new NetPeerId(0x1100000000000002UL);
            var b = new NetPeerId(3);
            var list = new ChatMuteList();
            list.Mute(a);
            list.Mute(b);

            ChatMuteList parsed = ChatMuteList.Parse(list.Serialize());

            Assert.That(parsed.IsMuted(a), Is.True);
            Assert.That(parsed.IsMuted(b), Is.True);
            Assert.That(parsed.IsMuted(new NetPeerId(4)), Is.False);
            parsed.Unmute(a);
            Assert.That(ChatMuteList.Parse(parsed.Serialize()).IsMuted(a), Is.False);
        }

        [Test]
        public void ParseSkipsGarbage()
        {
            ChatMuteList parsed = ChatMuteList.Parse("zz, 3 ,,0,-1,FFFFFFFFFFFFFFFFF");
            Assert.That(parsed.IsMuted(new NetPeerId(3)), Is.True);
            Assert.That(parsed.Serialize(), Is.EqualTo("3"));
            Assert.That(ChatMuteList.Parse(null).Serialize(), Is.Empty);
        }
    }
}
#endif
