#if UNITY_INCLUDE_TESTS
using Game.Multiplayer;
using Game.Net;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S11b: once the final map is up the host may leave — the client keeps viewing it (no apply, no request, no error);
    // it leaves through the game menu (the match's handling of a lost host comes with S11c). Loopback, fake snapshots.
    public sealed class FinalReviewExitTests
    {
        private SessionTestKit kit;
        private ClientSession client;
        private FakeMatchSnapshots snapshots;
        private OnlineTurnCoordinator coordinator;
        private int requests;

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            kit = new SessionTestKit();
            client = kit.Join(2);
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "b", null, isHost: false);
            snapshots = new FakeMatchSnapshots { TracksApply = true };
            coordinator = new OnlineTurnCoordinator(null, client, snapshots);
            NetMatchContext.UseTurnCoordinator(coordinator);
            requests = 0;
            kit.Host.Subscribe<CanonRequest>((m, from) => requests++);
        }

        [TearDown] public void TearDown()
        {
            NetMatchContext.End();
            MultiplayerServices.Shutdown();
        }

        [Test] public void HostLeavingAfterTheFinalMapKeepsTheView()
        {
            kit.Host.Broadcast(new MatchFinished
            {
                MatchId = OnlineTurnTestKit.MatchId, WinnerPlayerId = "a", Round = 3,
                Snapshot = new FinalSnapshotDto { PerspectivePlayerId = "a", SchemaHash = new string('a', 64), Sha256 = new byte[32], SaveBytes = new byte[] { 1 } },
            });
            kit.Pump();
            coordinator.OnRestoreCompleted(SnapshotPhase.Settled);
            Assert.That(coordinator.ResultApplied, Is.True);

            bool hostLeft = false;
            client.HostLeft += () => hostLeft = true;
            kit.Host.Broadcast(new Disconnect { Reason = DisconnectReason.HostLeft, Text = "The host left" });
            kit.Pump();
            Assert.That(hostLeft, Is.True);
            Assert.That(coordinator.ResultApplied, Is.True, "the final map stays");
            Assert.That(coordinator.IsDisposed, Is.False);
            Assert.That(snapshots.FinalsApplied.Count, Is.EqualTo(1));
            Assert.That(snapshots.Applied, Is.Empty);
            Assert.That(requests, Is.Zero);
            Assert.That(MatchSnapshotService.IsApplying, Is.False);
            Assert.That(NetMatchContext.EndsWithSession, Is.True, "the exit through the menu ends the online match");
        }
    }
}
#endif
