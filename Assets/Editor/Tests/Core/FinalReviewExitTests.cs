#if UNITY_INCLUDE_TESTS
using Game.Multiplayer;
using Game.Net;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S11b: once the final map is up the host may leave — the client keeps viewing it (no apply, no request, no error);
    // it leaves through the game menu. S11c: the same for the host's MatchAborted(HostLeft) and a lost connection; only
    // the session closes (Protocol.md §3.10). Loopback, fake snapshots.
    public sealed class FinalReviewExitTests
    {
        private SessionTestKit kit;
        private ClientSession client;
        private FakeMatchSnapshots snapshots;
        private OnlineTurnCoordinator coordinator;
        private int requests;
        private readonly System.Collections.Generic.List<string> exits = new System.Collections.Generic.List<string>();

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            kit = new SessionTestKit();
            client = kit.Join(2);
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "b", null, isHost: false);
            snapshots = new FakeMatchSnapshots { TracksApply = true };
            exits.Clear();
            coordinator = new OnlineTurnCoordinator(null, client, snapshots, exits.Add);
            NetMatchContext.UseTurnCoordinator(coordinator);
            requests = 0;
            kit.Host.Subscribe<CanonRequest>((m, from) => requests++);
        }

        [TearDown] public void TearDown()
        {
            NetMatchContext.End();
            MultiplayerServices.Shutdown();
        }

        private void ApplyFinalMap()
        {
            kit.Host.Broadcast(new MatchFinished
            {
                MatchId = OnlineTurnTestKit.MatchId, WinnerPlayerId = "a", Round = 3,
                Snapshot = new FinalSnapshotDto { PerspectivePlayerId = "a", SchemaHash = new string('a', 64), Sha256 = new byte[32], SaveBytes = new byte[] { 1 } },
            });
            kit.Pump();
            coordinator.OnRestoreCompleted(SnapshotPhase.Settled);
            Assert.That(coordinator.ResultApplied, Is.True);
        }

        [Test] public void HostLeavingAfterTheFinalMapKeepsTheView()
        {
            ApplyFinalMap();
            bool hostLeft = false;
            client.HostLeft += () => hostLeft = true;
            kit.Host.Broadcast(new Disconnect { Reason = DisconnectReason.HostLeft, Text = "The host left" });
            kit.Pump();
            Assert.That(hostLeft, Is.True);
            AssertViewKept();
        }

        [Test] public void HostEndingTheMatchAfterTheFinalMapKeepsTheView()
        {
            ApplyFinalMap();
            kit.Host.Broadcast(new MatchAborted { Reason = AbortReason.HostLeft, Text = "The host left the match." });
            kit.Pump();
            Assert.That(client.State, Is.EqualTo(ClientState.Idle));
            AssertViewKept();
        }

        [Test] public void LostConnectionAfterTheFinalMapKeepsTheView()
        {
            ApplyFinalMap();
            coordinator.Tick(0);
            kit.Net.DropConnection(new NetPeerId(2));
            kit.Pump();
            Assert.That(coordinator.Reconnecting, Is.False, "nothing to return for");
            coordinator.Tick(OnlineTurnCoordinator.ReconnectIntervalMs);
            Assert.That(client.State, Is.EqualTo(ClientState.Lost));
            AssertViewKept();
        }

        [Test] public void ConnectionLostWhileTheFinalMapLoadsReturnsUntilItIsUp()
        {
            kit.Host.Broadcast(new MatchFinished
            {
                MatchId = OnlineTurnTestKit.MatchId, WinnerPlayerId = "a", Round = 3,
                Snapshot = new FinalSnapshotDto { PerspectivePlayerId = "a", SchemaHash = new string('a', 64), Sha256 = new byte[32], SaveBytes = new byte[] { 1 } },
            });
            kit.Pump();
            coordinator.Tick(0);
            kit.Net.DropConnection(new NetPeerId(2));
            kit.Pump();
            Assert.That(coordinator.Reconnecting, Is.True, "the host may still be needed for the result");
            coordinator.OnRestoreCompleted(SnapshotPhase.Settled);
            Assert.That(coordinator.Reconnecting, Is.False, "the map is up: nothing to return for");
            coordinator.Tick(OnlineTurnCoordinator.ReconnectIntervalMs);
            Assert.That(client.State, Is.EqualTo(ClientState.Lost));
            AssertViewKept();
        }

        private void AssertViewKept()
        {
            Assert.That(exits, Is.Empty, "no way back to the menu but the game menu");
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
