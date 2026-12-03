#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Game.Multiplayer;
using Game.Net;
using Game.Turns;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.EditorTests
{
    // S10b: a client's coordinator over Loopback sessions; the apply records canons instead of reloading the scene.
    public sealed class ClientRestoreFailureTests
    {
        private SessionTestKit kit;
        private ClientSession client;
        private OnlineTurnCoordinator coordinator;
        private readonly List<long> applied = new List<long>();

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            kit = new SessionTestKit();
            client = kit.Join(2);
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "b", null, isHost: false);
            applied.Clear();
            coordinator = new OnlineTurnCoordinator(null, client, new FakeMatchSnapshots((e, mayAct) => applied.Add(e.CanonSeq)));
            NetMatchContext.UseTurnCoordinator(coordinator);
        }

        [TearDown] public void TearDown()
        {
            NetMatchContext.End();
            MultiplayerServices.Shutdown();
        }

        private bool Fail(string text)
        {
            LogAssert.Expect(LogType.Exception, new Regex(text));
            return coordinator.OnRestoreFailed(new InvalidOperationException(text));
        }

        [Test] public void RequestsCanonThenAborts()
        {
            var requests = new List<long>();
            kit.Host.Subscribe<CanonRequest>((m, from) => requests.Add(m.LastKnownSeq));
            MatchSnapshotService.BeginApply(4);
            Assert.That(Fail("first failure"), Is.True);
            kit.Pump();
            Assert.That(requests, Is.EqualTo(new[] { 0L }));
            Assert.That(MatchSnapshotService.IsApplying, Is.False);
            Assert.That(NetMatchContext.IsOnline, Is.True, "the match goes on after a failure that was taken over");
            Assert.That(NetMatchContext.EndsWithSession, Is.True, "no reload in flight: an exit through the menu ends the online match");
            Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.Zero);

            Assert.That(Fail("second failure"), Is.True);
            kit.Pump();
            Assert.That(requests.Count, Is.EqualTo(2));

            MatchSnapshotService.BeginApply(4);
            Assert.That(NetMatchContext.EndsWithSession, Is.False, "an apply in flight keeps the match across the reload");
            Assert.That(Fail("third failure"), Is.False, "three failures in a row: the client leaves the match");
            Assert.That(NetMatchContext.EndsWithSession, Is.True);
        }

        [Test] public void SuccessResetsTheFailureCount()
        {
            Assert.That(Fail("first failure"), Is.True);
            Assert.That(Fail("second failure"), Is.True);
            MatchSnapshotService.BeginApply(5);
            coordinator.OnRestoreCompleted(SnapshotPhase.AwaitingConfirmation);
            Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.EqualTo(5));
            Assert.That(Fail("after a success"), Is.True);
            Assert.That(Fail("again"), Is.True);
        }

        // A CanonApplied listener that throws (S14b clears its ghosts there) neither undoes the completed restore nor
        // keeps the other listeners or the waiting canon from running.
        [Test] public void ListenerErrorKeepsTheRestore()
        {
            var heard = new List<long>();
            Action<long> broken = seq => throw new InvalidOperationException("listener broke");
            Action<long> next = heard.Add;
            MatchSnapshotService.CanonApplied += broken;
            MatchSnapshotService.CanonApplied += next;
            try
            {
                MatchSnapshotService.BeginApply(5);
                kit.Host.Broadcast(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(6).ToDto() });
                kit.Pump();
                LogAssert.Expect(LogType.Exception, new Regex("listener broke"));
                coordinator.OnRestoreCompleted(SnapshotPhase.AwaitingConfirmation);
                Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.EqualTo(5));
                Assert.That(heard, Is.EqualTo(new[] { 5L }));
                Assert.That(applied, Is.EqualTo(new[] { 6L }));
            }
            finally
            {
                MatchSnapshotService.CanonApplied -= broken;
                MatchSnapshotService.CanonApplied -= next;
            }
        }

        [Test] public void CanonDeferredWhileApplying()
        {
            MatchSnapshotService.BeginApply(4);
            kit.Host.Broadcast(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(5).ToDto() });
            kit.Host.Broadcast(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(6).ToDto() });
            kit.Pump();
            Assert.That(applied, Is.Empty, "nothing is applied while another canon is being applied");
            coordinator.OnRestoreCompleted(SnapshotPhase.AwaitingConfirmation);
            Assert.That(applied, Is.EqualTo(new[] { 6L }), "only the newest waiting canon");
            Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.EqualTo(4));

            kit.Host.Broadcast(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(7).ToDto() });
            kit.Pump();
            Assert.That(applied, Is.EqualTo(new[] { 6L, 7L }), "no apply running: at once");
        }

        [Test] public void FailedApplyTakesTheWaitingCanonInsteadOfAsking()
        {
            var requests = new List<long>();
            kit.Host.Subscribe<CanonRequest>((m, from) => requests.Add(m.LastKnownSeq));
            MatchSnapshotService.BeginApply(4);
            kit.Host.Broadcast(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(5).ToDto() });
            kit.Pump();
            Assert.That(Fail("restore broke"), Is.True);
            kit.Pump();
            Assert.That(applied, Is.EqualTo(new[] { 5L }));
            Assert.That(requests, Is.Empty);
        }

        [Test] public void DisposedCoordinatorIsIdle()
        {
            NetMatchContext.End();
            kit.Host.Broadcast(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(5).ToDto() });
            kit.Pump();
            Assert.That(applied, Is.Empty);
        }
    }
}
#endif
