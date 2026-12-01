#if UNITY_INCLUDE_TESTS
using Game.Net;
using Game.Net.Chat;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class ChatRateLimiterTests
    {
        [Test]
        public void SixthInWindowRejected()
        {
            var limiter = new ChatRateLimiter();
            var a = new NetPeerId(2);
            for (int i = 0; i < 5; i++) Assert.That(limiter.TryAccept(a, 1000 + i * 100), Is.True, "message " + i);

            Assert.That(limiter.TryAccept(a, 5999), Is.False);
            Assert.That(limiter.TryAccept(new NetPeerId(3), 5999), Is.True, "the limit is per sender");
            Assert.That(limiter.TryAccept(a, 6000), Is.True, "5 s after the first accepted line");
        }
    }
}
#endif
