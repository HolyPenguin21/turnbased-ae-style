#if UNITY_INCLUDE_TESTS
using System.Text.RegularExpressions;
using Game.Multiplayer;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S07: the build hash compared in Hello and written to the lobby ("ver"). Needs the engine
    // (Application.version, the content manifest from Resources): runs in Unity only.
    public sealed class NetBuildInfoTests
    {
        [Test] public void HashIsStable()
        {
            string first = NetBuildInfo.Hash;
            string second = NetBuildInfo.Hash;

            Assert.That(second, Is.EqualTo(first));
            Assert.That(first, Has.Length.EqualTo(64));
            Assert.That(Regex.IsMatch(first, "^[0-9a-f]{64}$"), Is.True, first);
            Assert.That(NetBuildInfo.Short16, Is.EqualTo(first.Substring(0, 16)));
        }
    }
}
#endif
