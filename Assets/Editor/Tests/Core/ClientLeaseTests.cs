#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Turns;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.EditorTests
{
    // S11a: a client's lease over Loopback sessions — the lease is applied with the right to act, End Turn hands the turn
    // in once, the host's answer clears it; a lease that comes during another apply waits like a canon.
    public sealed class ClientLeaseTests
    {
        private SessionTestKit kit;
        private ClientSession client;
        private FakeMatchSnapshots snapshots;
        private OnlineTurnCoordinator coordinator;
        private readonly List<(long Seq, bool MayAct)> applied = new List<(long, bool)>();
        private readonly List<TurnSubmitted> submitted = new List<TurnSubmitted>();
        private readonly PlayerSetupData b = new PlayerSetupData { PlayerId = "b", Control = PlayerControl.LocalHuman };

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            kit = new SessionTestKit();
            client = kit.Join(2);
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "b", null, isHost: false);
            applied.Clear();
            submitted.Clear();
            snapshots = new FakeMatchSnapshots((e, mayAct) => applied.Add((e.CanonSeq, mayAct)))
            {
                CaptureWith = (phase, holder) => OnlineTurnTestKit.Envelope(0, holder, phase),
            };
            coordinator = new OnlineTurnCoordinator(null, client, snapshots);
            NetMatchContext.UseTurnCoordinator(coordinator);
            kit.Host.Subscribe<TurnSubmitted>((m, from) => submitted.Add(m));
        }

        [TearDown] public void TearDown()
        {
            NetMatchContext.End();
            MultiplayerServices.Shutdown();
        }

        private void Lease(string id, long seq)
        {
            kit.Host.Broadcast(new LeaseGranted
            {
                LeaseId = id, BaseCanonSeq = seq, Envelope = OnlineTurnTestKit.Envelope(seq, "b", SnapshotPhase.AwaitingConfirmation).ToDto(),
            });
            kit.Pump();
        }

        // A client never ends a turn in its own world: without a lease End Turn is refused and it waits for the host.
        [Test] public void WithoutALeaseTheClientWaitsForTheHost()
        {
            Assert.That(coordinator.TrySubmitLocalTurn(b, out string reason), Is.False);
            Assert.That(reason, Is.EqualTo(OnlineSetupAuthority.WaitingForHostText));
            kit.Pump();
            Assert.That(submitted, Is.Empty);
        }

        [Test] public void LeaseIsAppliedWithTheRightToAct()
        {
            Lease("L1", 5);
            Assert.That(applied, Is.EqualTo(new[] { (5L, true) }));
            Assert.That(coordinator.ClientLease.LeaseId, Is.EqualTo("L1"));
            kit.Host.Broadcast(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(6).ToDto() });
            kit.Pump();
            Assert.That(applied[1], Is.EqualTo((6L, false)), "a canon never gives the right");
            Assert.That(coordinator.ClientLease, Is.Null, "and replaces the lease's world");
        }

        [Test] public void EndTurnHandsInOnceAndTheAnswerClearsIt()
        {
            Lease("L1", 5);
            Assert.That(coordinator.TrySubmitLocalTurn(b, out string reason), Is.True);
            Assert.That(reason, Is.Null);
            Assert.That(coordinator.TrySubmitLocalTurn(b, out _), Is.True, "already handed in");
            kit.Pump();
            TurnSubmitted m = submitted[0];
            Assert.That(submitted.Count, Is.EqualTo(1));
            Assert.That(m.LeaseId, Is.EqualTo("L1"));
            Assert.That(m.BaseCanonSeq, Is.EqualTo(5));
            Assert.That(m.Final, Is.False);
            Assert.That(m.Envelope.Phase, Is.EqualTo(SnapshotPhaseByte.Settled));
            Assert.That(m.Envelope.CanonSeq, Is.Zero, "a client never numbers");
            Assert.That(m.Envelope.PerspectivePlayerId, Is.EqualTo("b"));

            kit.Host.Broadcast(new TurnAccepted { LeaseId = "L1", SubmissionId = "other", AcceptedCanonSeq = 6 });
            kit.Pump();
            Assert.That(coordinator.PendingSubmission, Is.Not.Null, "another submission's answer is not ours");
            kit.Host.Broadcast(new TurnAccepted { LeaseId = "L1", SubmissionId = m.SubmissionId, AcceptedCanonSeq = 6 });
            kit.Pump();
            Assert.That(coordinator.PendingSubmission, Is.Null);
            Assert.That(coordinator.ClientLease, Is.Null);
            Assert.That(coordinator.TrySubmitLocalTurn(b, out reason), Is.False, "no lease any more");
            Assert.That(reason, Is.EqualTo(OnlineSetupAuthority.WaitingForHostText), "and the turn is not ended here");
        }

        [Test] public void RejectionWaitsForTheNewLease()
        {
            Lease("L1", 5);
            coordinator.TrySubmitLocalTurn(b, out _);
            kit.Pump();
            LogAssert.Expect(LogType.Warning, new Regex("Turn rejected"));
            kit.Host.Broadcast(new TurnRejected { LeaseId = "L1", SubmissionId = submitted[0].SubmissionId, Reason = LeaseRejectReason.WrongBase });
            kit.Pump();
            Assert.That(coordinator.PendingSubmission, Is.Null);
            Lease("L2", 7);
            Assert.That(coordinator.ClientLease.LeaseId, Is.EqualTo("L2"));
            Assert.That(coordinator.TrySubmitLocalTurn(b, out _), Is.True);
            kit.Pump();
            Assert.That(submitted[1].LeaseId, Is.EqualTo("L2"));
            Assert.That(submitted[1].SubmissionId, Is.Not.EqualTo(submitted[0].SubmissionId));
        }

        [Test] public void LeaseWaitsWhileApplyingAndWinsOverAnEqualCanon()
        {
            MatchSnapshotService.BeginApply(4);
            kit.Host.Broadcast(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(5).ToDto() });
            kit.Pump();
            Lease("L1", 5);
            kit.Host.Broadcast(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(5).ToDto() });
            kit.Pump();
            Assert.That(applied, Is.Empty);
            Assert.That(coordinator.ClientLease, Is.Null, "the lease is taken when it is applied");
            coordinator.OnRestoreCompleted(SnapshotPhase.AwaitingConfirmation);
            Assert.That(applied, Is.EqualTo(new[] { (5L, true) }));
            Assert.That(coordinator.ClientLease.LeaseId, Is.EqualTo("L1"));
        }

        // Protocol.md §5: a snapshot not newer than the applied one is dropped before anything changes — the lease, the
        // handed-in turn and the right to hand in stay (a stale CanonUpdate would take the lease, a repeated LeaseGranted
        // would clear the hand-in).
        [Test] public void StaleSnapshotChangesNothing()
        {
            snapshots.TracksApply = true;
            Lease("L1", 5);
            coordinator.OnRestoreCompleted(SnapshotPhase.AwaitingConfirmation);
            Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.EqualTo(5));
            Assert.That(coordinator.TrySubmitLocalTurn(b, out _), Is.True);
            TurnSubmitted pending = coordinator.PendingSubmission;

            kit.Host.Broadcast(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(5).ToDto() });
            kit.Pump();
            Lease("L1b", 5);
            Lease("L0", 4);
            Assert.That(coordinator.ClientLease.LeaseId, Is.EqualTo("L1"), "the lease stays");
            Assert.That(coordinator.PendingSubmission, Is.SameAs(pending), "the hand-in stays");
            Assert.That(applied, Is.EqualTo(new[] { (5L, true) }), "nothing else applied");
            Assert.That(snapshots.IgnoredDuplicates, Is.Empty, "dropped on receipt, not at the apply");
        }

        // A snapshot that is not newer than the one being applied is not deferred, and a deferred one is checked again.
        [Test] public void SnapshotNotNewerThanTheApplyInProgressIsDropped()
        {
            MatchSnapshotService.BeginApply(6);
            kit.Host.Broadcast(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(6).ToDto() });
            kit.Pump();
            Lease("L1", 6);
            coordinator.OnRestoreCompleted(SnapshotPhase.Settled);
            Assert.That(applied, Is.Empty);
            Assert.That(coordinator.ClientLease, Is.Null);
        }

        [Test] public void FailedRestoreDropsTheLease()
        {
            Lease("L1", 5);
            Assert.That(OnlineTurnTestKit.FailRestore(coordinator, "lease world broke"), Is.True);
            Assert.That(coordinator.ClientLease, Is.Null);
            Assert.That(coordinator.TrySubmitLocalTurn(b, out _), Is.False);
        }
    }
}
#endif
