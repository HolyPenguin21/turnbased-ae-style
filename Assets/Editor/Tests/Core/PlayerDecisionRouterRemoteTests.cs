#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Game.Core;
using Game.Players;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S05: a remote human's decision routes to Remote; their screen is never taken on this machine.
    public sealed class PlayerDecisionRouterRemoteTests
    {
        private List<PlayerSetupData> previousPlayers;
        private IDecisionHandoff previousHandoff;

        [SetUp] public void SetUp()
        {
            previousPlayers = GameSession.Players;
            previousHandoff = PlayerDecisionRouter.Handoff;
            LocalSeat.Reset();
        }

        [TearDown] public void TearDown()
        {
            GameSession.Players = previousPlayers;
            PlayerDecisionRouter.Handoff = previousHandoff;
            LocalSeat.Reset();
        }

        private static PlayerSetupData Player(string id, PlayerControl control) =>
            new PlayerSetupData { PlayerId = id, Nickname = id, Control = control };

        [Test] public void RemoteRouteDoesNotThrow()
        {
            var remote = Player("a", PlayerControl.RemoteHuman);
            var local = Player("b", PlayerControl.LocalHuman);
            Assert.That(PlayerDecisionRouter.Route(remote, local), Is.EqualTo(DecisionRoute.Remote));
            Assert.That(PlayerDecisionRouter.Route(remote, null), Is.EqualTo(DecisionRoute.Remote));
            Assert.That(PlayerDecisionRouter.EncounterHandoffTarget(new[] { remote, local }, local), Is.Null);
            Assert.That(PlayerDecisionRouter.EncounterHandoffTarget(new[] { remote }, local), Is.Null);
            Assert.That(PlayerDecisionRouter.EncounterHandoffTarget(new[] { remote, local }, null), Is.SameAs(local));
        }

        [Test] public void TakeScreenForARemoteOwnerDoesNothing()
        {
            var remote = Player("a", PlayerControl.RemoteHuman);
            var local = Player("b", PlayerControl.LocalHuman);
            GameSession.Players = new List<PlayerSetupData> { remote, local };
            var handoff = new RecordingDecisionHandoff();
            PlayerDecisionRouter.Handoff = handoff;

            System.Collections.IEnumerator take = PlayerDecisionRouter.TakeScreenFor(remote, "AA", p => Assert.Fail("nothing to return"));
            Assert.That(take.MoveNext(), Is.False);
            Assert.That(handoff.Taken + handoff.Returned, Is.EqualTo(0));
        }
    }
}
#endif
