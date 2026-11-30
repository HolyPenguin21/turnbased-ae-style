#if UNITY_INCLUDE_TESTS
using Game.Multiplayer;
using Game.Players;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S05: online roles from the roster — the local player's human is LocalHuman, other humans RemoteHuman.
    public sealed class OnlineControlMapperTests
    {
        private static PlayerSetupData Human(string id) => new PlayerSetupData { PlayerId = id, Nickname = id, IsHuman = true };

        [Test] public void MapsByLocalId()
        {
            var a = Human("a"); var b = Human("b"); var c = Human("c"); var d = new PlayerSetupData { PlayerId = "d" };
            OnlineControlMapper.Apply(new[] { a, b, c, d }, "b");
            Assert.That(a.Control, Is.EqualTo(PlayerControl.RemoteHuman));
            Assert.That(b.Control, Is.EqualTo(PlayerControl.LocalHuman));
            Assert.That(c.Control, Is.EqualTo(PlayerControl.RemoteHuman));
            Assert.That(d.Control, Is.EqualTo(PlayerControl.Ai));
        }

        [Test] public void RemappingMovesTheLocalSeatAndSkipsNulls()
        {
            var a = Human("a"); var b = Human("b");
            OnlineControlMapper.Apply(new[] { a, null, b }, "b");
            OnlineControlMapper.Apply(new[] { a, null, b }, "a");
            Assert.That(a.Control, Is.EqualTo(PlayerControl.LocalHuman));
            Assert.That(b.Control, Is.EqualTo(PlayerControl.RemoteHuman));
            Assert.DoesNotThrow(() => OnlineControlMapper.Apply(null, "a"));
        }
    }
}
#endif
