#if UNITY_INCLUDE_TESTS
using Game.Players;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S11a: who decides for a side at this machine. Offline it equals IsHuman (no RemoteHuman exists).
    public sealed class PlayerControlRulesTests
    {
        private static PlayerSetupData With(PlayerControl control) => new PlayerSetupData { PlayerId = "p", Control = control };

        [Test] public void LocalHumanIsDecidedHere() => Assert.That(PlayerControlRules.IsDecidedHere(With(PlayerControl.LocalHuman)), Is.True);

        [Test] public void RemoteHumanAiAndNobodyAreNot()
        {
            Assert.That(PlayerControlRules.IsDecidedHere(With(PlayerControl.RemoteHuman)), Is.False);
            Assert.That(PlayerControlRules.IsDecidedHere(With(PlayerControl.Ai)), Is.False);
            Assert.That(PlayerControlRules.IsDecidedHere(null), Is.False);
        }

        [Test] public void OfflineItIsIsHuman()
        {
            foreach (bool human in new[] { true, false })
            {
                var p = new PlayerSetupData { PlayerId = "p", IsHuman = human };
                Assert.That(PlayerControlRules.IsDecidedHere(p), Is.EqualTo(p.IsHuman));
            }
        }
    }
}
#endif
