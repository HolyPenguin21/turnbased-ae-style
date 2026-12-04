#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Turns;
using NUnit.Framework;
using static Game.EditorTests.TurnTestKit;
using static Game.EditorTests.OnlineTurnTestKit;

namespace Game.EditorTests
{
    // S14a: the host passes the lease holder's feed on to its viewer — only the holder of the active lease feeds — and
    // runs its own feed in every turn played at the host. Loopback sessions, FakeMatchSnapshots (the coordinator logs:
    // Unity only).
    public sealed class TurnFeedRelayTests
    {
        private static readonly NetPeerId HolderPeer = new NetPeerId(2);
        private static readonly NetPeerId ViewerPeer = new NetPeerId(3);

        private SessionTestKit kit;
        private ClientSession holder, viewer;
        private OnlineTurnCoordinator coordinator;
        private List<PlayerSetupData> previousPlayers;
        private readonly List<INetMessage> toHolder = new List<INetMessage>();
        private readonly List<INetMessage> toViewer = new List<INetMessage>();
        private PlayerSetupData a, b, c;

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            previousPlayers = GameSession.Players;
            LocalSeat.Reset();
            a = Player("a", PlayerControl.LocalHuman); b = Player("b", PlayerControl.RemoteHuman); c = Player("c", PlayerControl.RemoteHuman);
            GameSession.Players = new List<PlayerSetupData> { a, b, c };
            kit = new SessionTestKit();
            holder = kit.Join(HolderPeer.Value);
            viewer = kit.Join(ViewerPeer.Value);
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "a", new Dictionary<string, NetPeerId>
                { { "a", SessionTestKit.HostPeer }, { "b", HolderPeer }, { "c", ViewerPeer } }, isHost: true);
            var snapshots = new FakeMatchSnapshots
            {
                Decode = e => new StubRestoreSource
                {
                    MatchId = e.MatchId, Players = new List<PlayerSetupData> { Human("a"), Human("b"), Human("c") },
                    Turn = new GameTurnState { Round = 2, PlayerOrder = new[] { "a", "b", "c" }, CurrentPlayerIndex = 1 },
                },
            };
            coordinator = new OnlineTurnCoordinator(kit.Host, null, snapshots);
            NetMatchContext.UseTurnCoordinator(coordinator);
            Record(holder, toHolder);
            Record(viewer, toViewer);
        }

        [TearDown] public void TearDown()
        {
            toHolder.Clear();
            toViewer.Clear();
            NetMatchContext.End();
            MultiplayerServices.Shutdown();
            GameSession.Players = previousPlayers;
            LocalSeat.Reset();
        }

        private static FeedBatch Batch(string viewerId) => new FeedBatch
        {
            ViewerPlayerId = viewerId, CanonSeq = 1,
            Events = new[] { new FeedEventDto { Kind = FeedEventKind.Notice, Text = "x" } },
        };

        private void Send(ClientSession from, INetMessage m)
        {
            from.Send(m);
            kit.Pump();
        }

        [Test] public void OnlyTheLeaseHolderFeedsAndEachBatchReachesItsViewerOnly()
        {
            Send(holder, Batch("c"));
            Assert.That(Of<FeedBatch>(toViewer), Is.Empty, "no lease: nobody feeds");

            coordinator.GrantLease("b", MatchSnapshotService.PublishCanon(OnlineTurnTestKit.Envelope(0, "b", SnapshotPhase.AwaitingConfirmation)));
            kit.Pump();

            Send(holder, Batch("c"));
            Assert.That(Of<FeedBatch>(toViewer).Single().ViewerPlayerId, Is.EqualTo("c"));

            Send(viewer, Batch("b"));
            Send(holder, Batch("a"));
            Send(holder, Batch("b"));
            Assert.That(Of<FeedBatch>(toHolder), Is.Empty, "a non-holder's batch and the holder's own are not passed on");
            Assert.That(Of<FeedBatch>(toViewer).Count, Is.EqualTo(1), "the host's own batch stays at the host");
        }

        [Test] public void TheHostFeedsEveryTurnPlayedAtTheHost()
        {
            coordinator.OnTurnStarted(a);
            Assert.That(coordinator.Feed.IsRunning, Is.True, "the host's own turn");
            coordinator.OnTurnStarted(b);
            Assert.That(coordinator.Feed.IsRunning, Is.False, "a remote human's turn is fed by its lease holder");
            coordinator.OnTurnStarted(null);
            Assert.That(coordinator.Feed.IsRunning, Is.True, "the neutral turn");
            coordinator.Dispose();
            Assert.That(coordinator.Feed.IsRunning, Is.False);
        }
    }
}
#endif
