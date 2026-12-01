#if UNITY_INCLUDE_TESTS
using Game.Net;
using Game.Net.Chat;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class ChatTextRulesTests
    {
        [Test]
        public void Sanitizes()
        {
            Assert.That(ChatTextRules.Sanitize("  a\nb<c>  "), Is.EqualTo("ab‹c>"));
            Assert.That(ChatTextRules.Sanitize(new string('x', NetProtocol.MaxChat + 1)), Has.Length.EqualTo(NetProtocol.MaxChat));
            Assert.That(ChatTextRules.Sanitize("   "), Is.Null);
            Assert.That(ChatTextRules.Sanitize("\r\n\t"), Is.Null);
            Assert.That(ChatTextRules.Sanitize(null), Is.Null);
        }
    }
}
#endif
