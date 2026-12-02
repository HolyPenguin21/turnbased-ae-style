#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S10b: the host numbers canons and answers a client that is behind with its last canon (Loopback sessions).
    public sealed class HostCanonRequestTests
    {
        private SessionTestKit kit;
        private ClientSession client;

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            kit = new SessionTestKit();
            client = kit.Join(2);
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "a", null, isHost: true);
        }

        [TearDown] public void TearDown() => NetMatchContext.End();

        [Test] public void SendsLastPublishedWhenBehind()
        {
            var coordinator = new OnlineTurnCoordinator(kit.Host, null);
            NetMatchContext.UseTurnCoordinator(coordinator);
            for (int i = 0; i < 6; i++) MatchSnapshotService.ReserveCanonSeq();
            MatchSnapshotEnvelope published = MatchSnapshotService.PublishCanon(OnlineTurnTestKit.Envelope(0));
            Assert.That(published.CanonSeq, Is.EqualTo(7));
            var received = new List<long>();
            client.Subscribe<CanonUpdate>((m, from) => received.Add(m.Envelope.CanonSeq));

            client.Send(new CanonRequest { LastKnownSeq = 5 });
            kit.Pump();
            Assert.That(received, Is.EqualTo(new[] { 7L }));

            client.Send(new CanonRequest { LastKnownSeq = 7 });
            kit.Pump();
            Assert.That(received, Is.EqualTo(new[] { 7L }), "an up-to-date client gets nothing");
        }

        [Test] public void NumberingIsTheHostsAndCommitFollowsReserve()
        {
            long reserved = MatchSnapshotService.ReserveCanonSeq();
            Assert.That(MatchSnapshotService.LastPublished, Is.Null, "a reserved number is not a canon yet");
            MatchSnapshotEnvelope later = MatchSnapshotService.PublishCanon(OnlineTurnTestKit.Envelope(0));
            Assert.That(later.CanonSeq, Is.EqualTo(reserved + 1));
            var stale = OnlineTurnTestKit.Envelope(reserved);
            Assert.Throws<InvalidOperationException>(() => MatchSnapshotService.CommitCanon(stale), "older than the canon");
            Assert.Throws<InvalidOperationException>(() => MatchSnapshotService.CommitCanon(OnlineTurnTestKit.Envelope(later.CanonSeq + 1)),
                "never reserved");
            Assert.That(MatchSnapshotService.LastPublished, Is.SameAs(later));

            NetMatchContext.End();
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "b", null, isHost: false);
            Assert.Throws<InvalidOperationException>(() => MatchSnapshotService.ReserveCanonSeq(), "a client never numbers");
        }

        // The host's own human turn start is the only publication of this stage; other turns publish nothing yet (S11a).
        [Test] public void OnlyTheHostsOwnHumanTurnPublishes()
        {
            var coordinator = new OnlineTurnCoordinator(kit.Host, null);
            NetMatchContext.UseTurnCoordinator(coordinator);
            var received = new List<long>();
            client.Subscribe<CanonUpdate>((m, from) => received.Add(m.Envelope.CanonSeq));
            coordinator.OnHumanTurnStarting(new PlayerSetupData { PlayerId = "b", Control = PlayerControl.RemoteHuman });
            coordinator.OnHumanTurnStarting(new PlayerSetupData { PlayerId = "c", Control = PlayerControl.Ai });
            kit.Pump();
            Assert.That(received, Is.Empty);
            Assert.That(MatchSnapshotService.LastPublished, Is.Null);
        }
    }
}
#endif
