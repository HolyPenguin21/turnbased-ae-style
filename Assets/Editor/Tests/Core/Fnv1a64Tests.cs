#if UNITY_INCLUDE_TESTS
using Game.Core;
using NUnit.Framework;

namespace Game.EditorTests
{
    // The shared stable hash: the published FNV-1a 64 vectors, and the int form is the four bytes.
    public sealed class Fnv1a64Tests
    {
        [Test]
        public void MatchesPublishedVectors()
        {
            Assert.That(Fnv1a64.Of(""), Is.EqualTo(Fnv1a64.Offset));
            Assert.That(Fnv1a64.Of(null), Is.EqualTo(Fnv1a64.Offset));
            Assert.That(Fnv1a64.Of("a"), Is.EqualTo(0xaf63dc4c8601ec8cUL));
            Assert.That(Fnv1a64.Of("foobar"), Is.EqualTo(0x85944171f73967e8UL));
        }

        [Test]
        public void IntIsItsFourBytesLowFirst()
        {
            Assert.That(Fnv1a64.Add(Fnv1a64.Offset, 0x00726162), Is.EqualTo(Fnv1a64.Of("bar\0")));
            Assert.That(Fnv1a64.Add(Fnv1a64.Offset, -1), Is.Not.EqualTo(Fnv1a64.Add(Fnv1a64.Offset, 1)));
        }
    }
}
#endif
