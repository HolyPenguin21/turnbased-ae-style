#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Core;
using Game.Map;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Turns;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using static Game.EditorTests.TurnTestKit;

namespace Game.EditorTests
{
    // S11a: the host grants a remote human's turn as a lease and accepts the handed-in turn in one idempotent operation
    // (Protocol.md §3.4 "Завершение аренды"). Loopback sessions; the snapshots are FakeMatchSnapshots with the S10a
    // duplicate filter and the S10b apply numbers, the test ends each restore itself (OnRestoreCompleted / OnRestoreFailed),
    // as the scene does. Tests that conclude a turn run a real GameTurnController without a scene (engine-bound: Unity only).
    public sealed class TurnSubmissionIdempotencyTests
    {
        private static readonly NetPeerId HolderPeer = new NetPeerId(2);
        private static readonly NetPeerId StrangerPeer = new NetPeerId(3);

        private SessionTestKit kit;
        private ClientSession holder, stranger;
        private FakeMatchSnapshots snapshots;
        private OnlineTurnCoordinator coordinator;
        private List<PlayerSetupData> previousPlayers;
        private readonly List<GameObject> objects = new List<GameObject>();
        private readonly List<INetMessage> toHolder = new List<INetMessage>();
        private readonly List<INetMessage> toStranger = new List<INetMessage>();
        private PlayerSetupData a, b;
        private int submissionRound = 2;

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            previousPlayers = GameSession.Players;
            LocalSeat.Reset();
            a = Human("a"); b = Human("b");
            a.Control = PlayerControl.LocalHuman; b.Control = PlayerControl.RemoteHuman;
            GameSession.Players = new List<PlayerSetupData> { a, b };
            kit = new SessionTestKit();
            holder = kit.Join(HolderPeer.Value);
            stranger = kit.Join(StrangerPeer.Value);
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "a",
                new Dictionary<string, NetPeerId> { { "a", SessionTestKit.HostPeer }, { "b", HolderPeer } }, isHost: true);
            snapshots = new FakeMatchSnapshots { TracksApply = true, Decode = Decode };
            coordinator = new OnlineTurnCoordinator(kit.Host, null, snapshots);
            NetMatchContext.UseTurnCoordinator(coordinator);
            Record(holder, toHolder);
            Record(stranger, toStranger);
            submissionRound = 2;
        }

        [TearDown] public void TearDown()
        {
            foreach (GameObject go in objects) if (go != null) UnityEngine.Object.DestroyImmediate(go);
            objects.Clear();
            toHolder.Clear();
            toStranger.Clear();
            NetMatchContext.End();
            MultiplayerServices.Shutdown();
            GameSession.Players = previousPlayers;
            LocalSeat.Reset();
            VisionSystem.CurrentViewer = null;
        }

        private static void Record(ClientSession client, List<INetMessage> into)
        {
            client.Subscribe<LeaseGranted>((m, from) => into.Add(m));
            client.Subscribe<TurnAccepted>((m, from) => into.Add(m));
            client.Subscribe<TurnRejected>((m, from) => into.Add(m));
            client.Subscribe<CanonUpdate>((m, from) => into.Add(m));
            client.Subscribe<TurnStarted>((m, from) => into.Add(m));
            client.Subscribe<MatchAborted>((m, from) => into.Add(m));
        }

        private static List<T> Of<T>(List<INetMessage> messages) => messages.OfType<T>().ToList();

        // Round 2, order a → b; the handed-in turn is b's (index 1). A submission decodes to submissionRound.
        private StubRestoreSource Decode(MatchSnapshotEnvelope e) => new StubRestoreSource
        {
            MatchId = e.MatchId, Players = new List<PlayerSetupData> { Human("a"), Human("b") },
            Turn = new GameTurnState { Round = e.Phase == SnapshotPhase.Settled ? submissionRound : 2, PlayerOrder = new[] { "a", "b" }, CurrentPlayerIndex = 1 },
        };

        // b's turn starts: the host publishes its start canon as b's lease.
        private MatchSnapshotEnvelope Grant()
        {
            MatchSnapshotEnvelope start = MatchSnapshotService.PublishCanon(OnlineTurnTestKit.Envelope(0, "b", SnapshotPhase.AwaitingConfirmation));
            coordinator.GrantLease("b", start);
            kit.Pump();
            return start;
        }

        private static TurnSubmitted Submission(LeaseRecord lease, string id = "s1", long? baseSeq = null) => new TurnSubmitted
        {
            LeaseId = lease.LeaseId, SubmissionId = id, BaseCanonSeq = baseSeq ?? lease.BaseCanonSeq,
            Envelope = OnlineTurnTestKit.Envelope(0, "b", SnapshotPhase.Settled).ToDto(),
        };

        private void Send(ClientSession from, INetMessage m)
        {
            from.Send(m);
            kit.Pump();
        }

        private void Complete()
        {
            coordinator.OnRestoreCompleted(SnapshotPhase.Settled);
            kit.Pump();
        }

        private bool Fail(string text)
        {
            bool taken = OnlineTurnTestKit.FailRestore(coordinator, text);
            kit.Pump();
            return taken;
        }

        // The host's scene during b's turn: b is current, the host watches (as after the restore of b's snapshot).
        private GameTurnController RemoteTurnController(string name = "remote turn")
        {
            GameTurnController turns = HostController(name, currentIndex: 1, mayAct: false);
            Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.ExternalTurn));
            return turns;
        }

        // A host scene bound to the coordinator, resumed on the given turn of the order a → b.
        private GameTurnController HostController(string name, int currentIndex, bool mayAct)
        {
            GameTurnController turns = BareController(name);
            objects.Add(turns.gameObject);
            turns.ResumeGame(TurnState(new[] { "a", "b" }, currentIndex), SnapshotPhase.Settled, mayAct);
            turns.TurnAuthority = coordinator;
            coordinator.Attach(turns);
            return turns;
        }

        private SubmissionState StateOf(TurnSubmitted m)
        {
            Assert.That(coordinator.Journal.TryGetSubmission(m.LeaseId, m.SubmissionId, out SubmissionState state, out _), Is.True);
            return state;
        }

        [Test] public void GrantSendsTheLeaseToTheHolderAndTheCanonToTheOthers()
        {
            MatchSnapshotEnvelope start = Grant();
            LeaseRecord lease = coordinator.Journal.Active;
            Assert.That(lease.PlayerId, Is.EqualTo("b"));
            Assert.That(lease.BaseCanonSeq, Is.EqualTo(start.CanonSeq));
            Assert.That(lease.PlayerOrder, Is.EqualTo(new[] { "a", "b" }));
            Assert.That(lease.PlayerIds, Is.EquivalentTo(new[] { "a", "b" }));
            Assert.That(lease.EliminatedBefore, Is.Empty);
            List<LeaseGranted> granted = Of<LeaseGranted>(toHolder);
            Assert.That(granted.Count, Is.EqualTo(1));
            Assert.That(granted[0].LeaseId, Is.EqualTo(lease.LeaseId));
            Assert.That(granted[0].Envelope.CanonSeq, Is.EqualTo(start.CanonSeq));
            Assert.That(Of<CanonUpdate>(toHolder), Is.Empty, "the holder gets its canon inside the lease");
            Assert.That(Of<CanonUpdate>(toStranger).Single().Envelope.CanonSeq, Is.EqualTo(start.CanonSeq));
            Assert.That(Of<LeaseGranted>(toStranger), Is.Empty);
        }

        [Test] public void AcceptedOnlyAfterRestore()
        {
            Grant();
            LeaseRecord lease = coordinator.Journal.Active;
            RemoteTurnController();
            TurnSubmitted m = Submission(lease);
            Send(holder, m);
            Assert.That(snapshots.Applied.Count, Is.EqualTo(1));
            Assert.That(StateOf(m), Is.EqualTo(SubmissionState.Applying));
            Assert.That(Of<TurnAccepted>(toHolder), Is.Empty, "no TurnAccepted before the host's restore");
            Complete();
            TurnAccepted accepted = Of<TurnAccepted>(toHolder).Single();
            Assert.That(accepted.SubmissionId, Is.EqualTo("s1"));
            Assert.That(accepted.AcceptedCanonSeq, Is.EqualTo(snapshots.Applied[0].CanonSeq));
            Assert.That(StateOf(m), Is.EqualTo(SubmissionState.Completed));
        }

        [Test] public void LastPublishedUnchangedUntilRestore()
        {
            MatchSnapshotEnvelope start = Grant();
            RemoteTurnController();
            Send(holder, Submission(coordinator.Journal.Active));
            MatchSnapshotEnvelope submitted = snapshots.Applied.Single();
            Assert.That(submitted.CanonSeq, Is.GreaterThan(start.CanonSeq), "the number is reserved");
            Assert.That(MatchSnapshotService.LastPublished, Is.SameAs(start), "still the start canon while applying");
            Complete();
            Assert.That(MatchSnapshotService.LastPublished, Is.SameAs(submitted));
        }

        [Test] public void ApplyFailureNeverPublishesTheSubmission()
        {
            MatchSnapshotEnvelope start = Grant();
            Send(holder, Submission(coordinator.Journal.Active));
            MatchSnapshotEnvelope submitted = snapshots.Applied.Single();
            Assert.That(Fail("apply broke"), Is.True);
            Assert.That(MatchSnapshotService.LastPublished, Is.Not.SameAs(submitted));
            Assert.That(MatchSnapshotService.LastPublished.SaveBytes, Is.SameAs(start.SaveBytes),
                "the canon is the start canon again (its regrant copy)");
        }

        [Test] public void DuplicateAfterAcceptanceGetsTheSameAnswer()
        {
            Grant();
            GameTurnController turns = RemoteTurnController();
            TurnSubmitted m = Submission(coordinator.Journal.Active);
            Send(holder, m);
            Complete();
            int starts = Of<TurnStarted>(toHolder).Count;
            Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.NeutralTurn), "concluded and advanced");
            Assert.That(starts, Is.EqualTo(1), "one turn start after the accepted turn");

            // The answer was lost; the same submission comes again.
            Send(holder, m);
            List<TurnAccepted> accepted = Of<TurnAccepted>(toHolder);
            Assert.That(accepted.Count, Is.EqualTo(2));
            Assert.That(accepted[1].AcceptedCanonSeq, Is.EqualTo(accepted[0].AcceptedCanonSeq));
            Assert.That(snapshots.Applied.Count, Is.EqualTo(1), "applied once");
            Assert.That(Of<TurnStarted>(toHolder).Count, Is.EqualTo(starts), "concluded once");
        }

        // The next turn's own error (here: the controller is not on the remote turn) is logged as offline; it is not a
        // failed restore — the accepted turn stays accepted and the match goes on.
        [Test] public void ErrorAfterAcceptanceDoesNotAbort()
        {
            Grant();
            HostController("not on the remote turn", currentIndex: 0, mayAct: true);
            TurnSubmitted m = Submission(coordinator.Journal.Active);
            Send(holder, m);
            LogAssert.Expect(LogType.Exception, new Regex("Not the remote turn"));
            Complete();
            Assert.That(Of<TurnAccepted>(toHolder).Count, Is.EqualTo(1));
            Assert.That(StateOf(m), Is.EqualTo(SubmissionState.Completed));
            Assert.That(coordinator.Journal.Active, Is.Null);
            Assert.That(Of<MatchAborted>(toStranger), Is.Empty, "not aborted");
            Assert.That(coordinator.IsDisposed, Is.False);
        }

        [Test] public void JournalKeepsAnswerAfterClose()
        {
            Grant();
            RemoteTurnController();
            TurnSubmitted m = Submission(coordinator.Journal.Active);
            Send(holder, m);
            Complete();
            Assert.That(coordinator.Journal.Active, Is.Null, "the lease is closed");
            Send(holder, m);
            Assert.That(Of<TurnAccepted>(toHolder).Count, Is.EqualTo(2));
            Assert.That(Of<LeaseGranted>(toHolder).Count, Is.EqualTo(1), "no new lease");
            Assert.That(StateOf(m), Is.EqualTo(SubmissionState.Completed));
        }

        [Test] public void ApplyingDuplicateWaits()
        {
            Grant();
            RemoteTurnController();
            TurnSubmitted m = Submission(coordinator.Journal.Active);
            Send(holder, m);
            Send(holder, m);
            Assert.That(Of<TurnAccepted>(toHolder), Is.Empty, "a repeat while Applying waits");
            Assert.That(Of<TurnRejected>(toHolder), Is.Empty);
            Assert.That(snapshots.Applied.Count, Is.EqualTo(1));
            Complete();
            List<TurnAccepted> accepted = Of<TurnAccepted>(toHolder);
            Assert.That(accepted.Count, Is.EqualTo(2), "the submission and its repeat");
            Assert.That(accepted.Select(x => x.AcceptedCanonSeq).Distinct().Count(), Is.EqualTo(1));
        }

        [Test] public void RejectedGivesNewLease()
        {
            MatchSnapshotEnvelope start = Grant();
            LeaseRecord first = coordinator.Journal.Active;
            Send(holder, Submission(first, baseSeq: first.BaseCanonSeq - 1));
            Assert.That(Of<TurnRejected>(toHolder).Single().Reason, Is.EqualTo(LeaseRejectReason.WrongBase));
            Assert.That(snapshots.Applied, Is.Empty);
            Assert.That(snapshots.HostRestores.Count, Is.EqualTo(1), "the host returns its world to the start canon");
            LeaseRecord next = coordinator.Journal.Active;
            Assert.That(next.LeaseId, Is.Not.EqualTo(first.LeaseId));
            Assert.That(next.StartCanon.CanonSeq, Is.EqualTo(next.BaseCanonSeq));
            Assert.That(next.BaseCanonSeq, Is.GreaterThan(start.CanonSeq));
            Complete();
            LeaseGranted again = Of<LeaseGranted>(toHolder).Last();
            Assert.That(again.LeaseId, Is.EqualTo(next.LeaseId));
            Assert.That(again.Envelope.CanonSeq, Is.GreaterThan(start.CanonSeq));
        }

        [Test] public void RegrantLeaseSentAfterHostRestore()
        {
            Grant();
            toHolder.Clear();
            Send(holder, Submission(coordinator.Journal.Active, baseSeq: 0));
            Assert.That(Of<TurnRejected>(toHolder).Count, Is.EqualTo(1));
            Assert.That(Of<LeaseGranted>(toHolder), Is.Empty, "not before the host's restore");
            Complete();
            LeaseGranted granted = Of<LeaseGranted>(toHolder).Single();
            Assert.That(granted.LeaseId, Is.EqualTo(coordinator.Journal.Active.LeaseId));
            Assert.That(granted.Envelope.CanonSeq, Is.EqualTo(coordinator.Journal.Active.BaseCanonSeq));
        }

        [Test] public void StateMismatchRejects()
        {
            Grant();
            submissionRound = 3;
            Send(holder, Submission(coordinator.Journal.Active));
            Assert.That(Of<TurnRejected>(toHolder).Single().Reason, Is.EqualTo(LeaseRejectReason.StateMismatch));
            snapshots.Decode = e => null;
            Complete();
            Send(holder, Submission(coordinator.Journal.Active, "s2"));
            Assert.That(Of<TurnRejected>(toHolder).Last().Reason, Is.EqualTo(LeaseRejectReason.DecodeFailed));
        }

        [Test] public void ApplyFailedAfterRegrantRestoresHost()
        {
            Grant();
            Send(holder, Submission(coordinator.Journal.Active, "s0", baseSeq: 0));
            MatchSnapshotEnvelope e2 = snapshots.HostRestores.Single();
            Complete();
            Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.EqualTo(e2.CanonSeq), "the host applied e2");
            LeaseRecord second = coordinator.Journal.Active;

            TurnSubmitted m = Submission(second, "s1");
            Send(holder, m);
            Assert.That(snapshots.Applied.Count, Is.EqualTo(1));
            Assert.That(Fail("scene restore broke"), Is.True, "the scene does not go to the menu");
            Assert.That(Of<TurnRejected>(toHolder).Last().Reason, Is.EqualTo(LeaseRejectReason.ApplyFailed));
            Assert.That(snapshots.HostRestores.Count, Is.EqualTo(2), "the host's rollback ran");
            Assert.That(MatchSnapshotService.IsApplying, Is.True);
            int leases = Of<LeaseGranted>(toHolder).Count;
            Complete();
            Assert.That(Of<LeaseGranted>(toHolder).Count, Is.EqualTo(leases + 1), "a new lease after the rollback");
            Assert.That(snapshots.IgnoredDuplicates, Is.Empty);
        }

        [Test] public void SceneRestoreFailureLeavesApplying()
        {
            Grant();
            TurnSubmitted m = Submission(coordinator.Journal.Active);
            Send(holder, m);
            Assert.That(Fail("scene restore broke"), Is.True);
            Assert.That(StateOf(m), Is.EqualTo(SubmissionState.Rejected));
            TurnRejected rejected = Of<TurnRejected>(toHolder).Single();
            Assert.That(rejected.Reason, Is.EqualTo(LeaseRejectReason.ApplyFailed));
            Complete();
            Assert.That(Of<LeaseGranted>(toHolder).Count, Is.EqualTo(2), "the first lease and the regrant");

            Send(holder, m);
            Assert.That(Of<TurnRejected>(toHolder).Count, Is.EqualTo(2));
            Assert.That(Of<TurnRejected>(toHolder).Last().Reason, Is.EqualTo(LeaseRejectReason.ApplyFailed), "the same answer");
            Assert.That(snapshots.Applied.Count, Is.EqualTo(1), "not applied again");
            Assert.That(snapshots.HostRestores.Count, Is.EqualTo(1), "no second regrant");
        }

        [Test] public void RollbackFailureAborts()
        {
            Grant();
            Send(holder, Submission(coordinator.Journal.Active, baseSeq: 0));
            Assert.That(coordinator.HostRestore.Kind, Is.EqualTo(HostRestoreKind.Regrant));
            Assert.That(Fail("rollback broke"), Is.False);
            MatchAborted aborted = Of<MatchAborted>(toHolder).Single();
            Assert.That(aborted.Reason, Is.EqualTo(AbortReason.Error));
            Assert.That(NetMatchContext.EndsWithSession, Is.True);
        }

        [Test] public void StateSurvivesControllerSwap()
        {
            Grant();
            GameTurnController first = RemoteTurnController("controller A");
            TurnSubmitted m = Submission(coordinator.Journal.Active);
            Send(holder, m);
            coordinator.Detach(first);
            GameTurnController second = RemoteTurnController("controller B");
            Complete();
            Assert.That(second.Phase, Is.EqualTo(StrategicTurnPhase.NeutralTurn), "concluded and advanced on the new controller");
            Assert.That(first.Phase, Is.EqualTo(StrategicTurnPhase.ExternalTurn), "the old one is untouched");
            Assert.That(StateOf(m), Is.EqualTo(SubmissionState.Completed));
        }

        [Test] public void HolderCanonRequestRegrants()
        {
            Grant();
            LeaseRecord first = coordinator.Journal.Active;
            toHolder.Clear();
            Send(holder, new CanonRequest { LastKnownSeq = 0 });
            Assert.That(snapshots.HostRestores.Count, Is.EqualTo(1));
            Assert.That(Of<LeaseGranted>(toHolder), Is.Empty);
            Complete();
            Assert.That(Of<LeaseGranted>(toHolder).Single().LeaseId, Is.Not.EqualTo(first.LeaseId));
            Assert.That(Of<CanonUpdate>(toHolder), Is.Empty, "the lease carries the canon");

            Send(stranger, new CanonRequest { LastKnownSeq = 0 });
            Assert.That(Of<CanonUpdate>(toStranger).Last().Envelope.CanonSeq, Is.EqualTo(MatchSnapshotService.LastPublished.CanonSeq),
                "the others: as S10b");
            Assert.That(snapshots.HostRestores.Count, Is.EqualTo(1));
        }

        [Test] public void StaleSubmissionDoesNotRegrant()
        {
            Grant();
            LeaseRecord first = coordinator.Journal.Active;
            Send(holder, new CanonRequest { LastKnownSeq = 0 });
            Complete();
            LeaseRecord second = coordinator.Journal.Active;
            int leases = Of<LeaseGranted>(toHolder).Count;

            TurnSubmitted stale = Submission(first, "old");
            Send(holder, stale);
            Assert.That(Of<TurnRejected>(toHolder).Single().Reason, Is.EqualTo(LeaseRejectReason.WrongLease));
            Send(stranger, Submission(second, "foreign"));
            Assert.That(Of<TurnRejected>(toStranger).Single().Reason, Is.EqualTo(LeaseRejectReason.WrongSender));

            Assert.That(Of<LeaseGranted>(toHolder).Count, Is.EqualTo(leases), "no new lease");
            Assert.That(coordinator.Journal.Active, Is.SameAs(second));
            Assert.That(snapshots.HostRestores.Count, Is.EqualTo(1));
            Assert.That(coordinator.Journal.TryGetSubmission(first.LeaseId, "old", out _, out _), Is.False, "not journaled");
            Assert.That(coordinator.Journal.TryGetSubmission(second.LeaseId, "foreign", out _, out _), Is.False);
        }

        [Test] public void SecondSubmissionWhileApplyingIsRefusedWithoutRegrant()
        {
            Grant();
            LeaseRecord lease = coordinator.Journal.Active;
            Send(holder, Submission(lease, "s1"));
            Send(holder, Submission(lease, "s2"));
            Assert.That(Of<TurnRejected>(toHolder).Single().SubmissionId, Is.EqualTo("s2"));
            Assert.That(snapshots.Applied.Count, Is.EqualTo(1));
            Assert.That(snapshots.HostRestores, Is.Empty);
            Assert.That(coordinator.Journal.Active, Is.SameAs(lease));
        }

        [Test] public void TurnStartCarriesTheLease()
        {
            Grant();
            coordinator.OnTurnStarted(b);
            coordinator.OnTurnStarted(null);
            kit.Pump();
            List<TurnStarted> starts = Of<TurnStarted>(toStranger);
            Assert.That(starts[0].PlayerId, Is.EqualTo("b"));
            Assert.That(starts[0].LeaseId, Is.EqualTo(coordinator.Journal.Active.LeaseId));
            Assert.That(string.IsNullOrEmpty(starts[1].PlayerId), Is.True, "the neutrals");
            Assert.That(string.IsNullOrEmpty(starts[1].LeaseId), Is.True);
        }
    }
}
#endif
