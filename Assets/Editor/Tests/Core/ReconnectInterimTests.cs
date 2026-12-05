#if UNITY_INCLUDE_TESTS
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
using static Game.EditorTests.OnlineTurnTestKit;

namespace Game.EditorTests
{
    // S11c: the interim answer to a dropped connection (until S18b). The client keeps everything and returns every
    // ReconnectIntervalMs with its Hello.resume; the host answers the return by the branches of Protocol.md §3.9 (B, A, C)
    // and waits without a timer. A host that leaves or aborts sends a client back to the menu. Loopback sessions, fake
    // snapshots; the test ends each host restore itself, as the scene does. No controller: nothing here needs the engine.
    public sealed class ReconnectInterimTests
    {
        private static readonly NetPeerId HolderPeer = new NetPeerId(2);

        private SessionTestKit kit;
        private ClientSession holder;
        private FakeMatchSnapshots hostSnapshots, clientSnapshots;
        private OnlineTurnCoordinator host, client;
        private List<PlayerSetupData> previousPlayers;
        private readonly List<INetMessage> toHolder = new List<INetMessage>();
        private readonly List<string> exits = new List<string>();
        private PlayerSetupData b;

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            previousPlayers = GameSession.Players;
            LocalSeat.Reset();
            PlayerSetupData a = Human("a");
            b = Human("b");
            a.Control = PlayerControl.LocalHuman; b.Control = PlayerControl.RemoteHuman;
            GameSession.Players = new List<PlayerSetupData> { a, b };
            kit = new SessionTestKit();
            holder = kit.Join(HolderPeer.Value);
            exits.Clear();
        }

        [TearDown] public void TearDown()
        {
            toHolder.Clear();
            client?.Dispose();
            client = null;
            host?.Dispose();
            host = null;
            NetMatchContext.End();
            MultiplayerServices.Shutdown();
            GameSession.Players = previousPlayers;
            LocalSeat.Reset();
            VisionSystem.CurrentViewer = null;
        }

        // The host's side of the match (a's machine): round 2, order a → b, b's turn is a lease.
        private void Host()
        {
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "a",
                new Dictionary<string, NetPeerId> { { "a", SessionTestKit.HostPeer }, { "b", HolderPeer } }, isHost: true);
            hostSnapshots = new FakeMatchSnapshots { TracksApply = true, Decode = Decode };
            host = new OnlineTurnCoordinator(kit.Host, null, hostSnapshots);
            Record(holder, toHolder);
        }

        // b's machine on the same session (the host's context: both coordinators share the process's statics).
        private void HolderCoordinator()
        {
            clientSnapshots = new FakeMatchSnapshots { CaptureWith = (phase, h) => OnlineTurnTestKit.Envelope(0, h, phase) };
            client = new OnlineTurnCoordinator(null, holder, clientSnapshots, exits.Add);
        }

        private static StubRestoreSource Decode(MatchSnapshotEnvelope e) => new StubRestoreSource
        {
            MatchId = e.MatchId, Players = new List<PlayerSetupData> { Human("a"), Human("b") },
            Turn = new GameTurnState { Round = 2, PlayerOrder = new[] { "a", "b" }, CurrentPlayerIndex = 1 },
        };

        private MatchSnapshotEnvelope Grant()
        {
            MatchSnapshotEnvelope start = MatchSnapshotService.PublishCanon(OnlineTurnTestKit.Envelope(0, "b", SnapshotPhase.AwaitingConfirmation));
            host.GrantLease("b", start);
            kit.Pump();
            return start;
        }

        private void Drop()
        {
            kit.Net.DropConnection(HolderPeer);
            kit.Pump();
            Assert.That(holder.State, Is.EqualTo(ClientState.Lost));
        }

        private void Return(ResumeInfo resume)
        {
            holder.Reconnect(resume);
            kit.Pump();
            Assert.That(holder.State, Is.EqualTo(ClientState.Connected));
        }

        // ---- §5 ----

        [Test] public void PendingSubmissionResentAfterReconnect()
        {
            Host();
            HolderCoordinator();
            var returns = new List<ResumeInfo>();
            kit.Host.MemberReturned += (peer, resume) => returns.Add(resume);
            Grant();
            Assert.That(client.ClientLease, Is.Not.Null);
            client.Tick(1_000);
            Assert.That(client.TrySubmitLocalTurn(b, out _), Is.True);
            TurnSubmitted sent = client.PendingSubmission;
            kit.Pump();
            Assert.That(hostSnapshots.Applied.Count, Is.EqualTo(1), "the host applies the turn");

            // The answer is lost with the connection; the client waits ReconnectIntervalMs, then returns with the turn.
            Drop();
            Assert.That(client.Reconnecting, Is.True);
            Assert.That(client.PendingSubmission, Is.SameAs(sent), "nothing is cleared");
            client.Tick(1_000 + OnlineTurnCoordinator.ReconnectIntervalMs - 1);
            Assert.That(holder.State, Is.EqualTo(ClientState.Lost), "not before the interval");
            client.Tick(1_000 + OnlineTurnCoordinator.ReconnectIntervalMs);
            kit.Pump();
            Assert.That(holder.State, Is.EqualTo(ClientState.Connected));
            Assert.That(returns.Single().PendingSubmissionId, Is.EqualTo(sent.SubmissionId));
            Assert.That(returns.Single().ActiveLeaseId, Is.EqualTo(sent.LeaseId));
            Assert.That(client.Reconnecting, Is.False);

            // The repeat waits for the apply in progress; the one answer reaches the holder.
            LogAssert.Expect(LogType.Error, new Regex("No turn controller"));
            host.OnRestoreCompleted(SnapshotPhase.Settled);
            kit.Pump();
            Assert.That(hostSnapshots.Applied.Count, Is.EqualTo(1), "accepted once");
            // To the holder and to the repeat that waited (the same peer): the one recorded answer.
            Assert.That(Of<TurnAccepted>(toHolder).Select(m => m.SubmissionId).Distinct(), Is.EqualTo(new[] { sent.SubmissionId }));
            Assert.That(host.Journal.TryGetSubmission(sent.LeaseId, sent.SubmissionId, out SubmissionState state, out _), Is.True);
            Assert.That(state, Is.EqualTo(SubmissionState.Completed));
            Assert.That(client.PendingSubmission, Is.Null);
            Assert.That(Of<CanonUpdate>(toHolder), Is.Empty, "branch B: no canon");
            Assert.That(Of<LeaseGranted>(toHolder).Count, Is.EqualTo(1), "only the first lease");
        }

        [Test] public void AliveLeaseNotOverwritten()
        {
            Host();
            MatchSnapshotEnvelope start = Grant();
            LeaseRecord lease = host.Journal.Active;
            toHolder.Clear();
            Drop();
            Return(new ResumeInfo { LastAppliedCanonSeq = start.CanonSeq, ActiveLeaseId = lease.LeaseId });
            Assert.That(Of<CanonUpdate>(toHolder), Is.Empty);
            Assert.That(Of<LeaseGranted>(toHolder), Is.Empty);
            Assert.That(hostSnapshots.HostRestores, Is.Empty, "no rollback");
            Assert.That(host.Journal.Active, Is.SameAs(lease));
        }

        // Branch C for the holder: the turn is granted again after the host's rollback; its canon comes only inside the lease
        // (never a CanonUpdate to the holder).
        [Test] public void RestartedHolderGetsANewLeaseAfterTheRollback()
        {
            Host();
            MatchSnapshotEnvelope start = Grant();
            LeaseRecord lease = host.Journal.Active;
            toHolder.Clear();
            Drop();
            Return(default);
            Assert.That(Of<CanonUpdate>(toHolder), Is.Empty, "the lease carries the canon");
            Assert.That(Of<LeaseGranted>(toHolder), Is.Empty, "the lease waits for the host's rollback");
            Assert.That(hostSnapshots.HostRestores.Count, Is.EqualTo(1));

            host.OnRestoreCompleted(SnapshotPhase.AwaitingConfirmation);
            kit.Pump();
            LeaseGranted again = Of<LeaseGranted>(toHolder).Single();
            Assert.That(again.LeaseId, Is.Not.EqualTo(lease.LeaseId));
            Assert.That(again.BaseCanonSeq, Is.EqualTo(hostSnapshots.HostRestores[0].CanonSeq));
            Assert.That(again.BaseCanonSeq, Is.GreaterThan(start.CanonSeq));
        }

        // The regrant's number becomes the canon only after the host's rollback: a holder returning in the middle of it gets
        // no snapshot with that number before its lease, so the lease is never a duplicate at the holder.
        [Test] public void HolderReturningDuringTheRegrantGetsOnlyTheNewerLease()
        {
            Host();
            MatchSnapshotEnvelope start = Grant();
            toHolder.Clear();
            Drop();
            Return(new ResumeInfo { LastAppliedCanonSeq = start.CanonSeq });
            Assert.That(hostSnapshots.HostRestores.Count, Is.EqualTo(1), "the regrant's rollback runs");
            Assert.That(MatchSnapshotService.LastPublished, Is.SameAs(start), "the reserved number is not the canon yet");

            Drop();
            Return(new ResumeInfo { LastAppliedCanonSeq = start.CanonSeq });
            Assert.That(Of<CanonUpdate>(toHolder), Is.Empty, "nothing with the regrant's number before the lease");
            Assert.That(hostSnapshots.HostRestores.Count, Is.EqualTo(1), "the rollback in progress is not repeated");

            host.OnRestoreCompleted(SnapshotPhase.AwaitingConfirmation);
            kit.Pump();
            LeaseGranted lease = Of<LeaseGranted>(toHolder).Single();
            Assert.That(lease.Envelope.CanonSeq, Is.GreaterThan(start.CanonSeq));
            Assert.That(MatchSnapshotService.LastPublished.CanonSeq, Is.EqualTo(lease.Envelope.CanonSeq), "committed with the lease");
            Assert.That(Of<CanonUpdate>(toHolder), Is.Empty);
        }

        // A hand-in of an older lease (its answer and the new lease were lost in the cut) is not branch B: the holder of
        // the active lease gets it again (the repeated hand-in is answered by the journal).
        [Test] public void HolderWithAnOlderHandInGetsTheActiveTurnAgain()
        {
            Host();
            MatchSnapshotEnvelope start = Grant();
            toHolder.Clear();
            Drop();
            Return(new ResumeInfo { LastAppliedCanonSeq = start.CanonSeq, ActiveLeaseId = "older", PendingSubmissionId = "s0" });
            Assert.That(hostSnapshots.HostRestores.Count, Is.EqualTo(1));
            host.OnRestoreCompleted(SnapshotPhase.AwaitingConfirmation);
            kit.Pump();
            Assert.That(Of<LeaseGranted>(toHolder).Single().LeaseId, Is.EqualTo(host.Journal.Active.LeaseId));
            Assert.That(Of<CanonUpdate>(toHolder), Is.Empty);
        }

        // A returning player with an old hand-in and no lease now still gets the canon it missed.
        [Test] public void NonHolderWithAnOldHandInGetsTheCanonWhenBehind()
        {
            Host();
            MatchSnapshotEnvelope canon = MatchSnapshotService.PublishCanon(OnlineTurnTestKit.Envelope(0));
            Drop();
            Return(new ResumeInfo { LastAppliedCanonSeq = 0, ActiveLeaseId = "older", PendingSubmissionId = "s0" });
            Assert.That(Of<CanonUpdate>(toHolder).Single().Envelope.CanonSeq, Is.EqualTo(canon.CanonSeq));
            Assert.That(Of<LeaseGranted>(toHolder), Is.Empty);
        }

        // A non-holder that is up to date gets nothing; one that is behind gets the last canon, never a lease.
        [Test] public void NonHolderGetsCanonOnlyWhenBehind()
        {
            Host();
            MatchSnapshotEnvelope start = Grant();
            host.Journal.Close(host.Journal.Active.LeaseId);
            toHolder.Clear();
            Drop();
            Return(new ResumeInfo { LastAppliedCanonSeq = start.CanonSeq });
            Assert.That(Of<CanonUpdate>(toHolder), Is.Empty);
            Drop();
            Return(new ResumeInfo { LastAppliedCanonSeq = start.CanonSeq - 1 });
            Assert.That(Of<CanonUpdate>(toHolder).Single().Envelope.CanonSeq, Is.EqualTo(start.CanonSeq));
            Assert.That(Of<LeaseGranted>(toHolder), Is.Empty);
        }

        // ---- The client: the host leaves or aborts ----

        private void ClientOnly()
        {
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "b", null, isHost: false);
            HolderCoordinator();
        }

        [Test] public void HostLeavingSendsTheClientToTheMenu()
        {
            ClientOnly();
            kit.Host.Broadcast(new MatchAborted { Reason = AbortReason.HostLeft, Text = "bye" });
            kit.Pump();
            Assert.That(exits, Is.EqualTo(new[] { OnlineSetupAuthority.HostLeftText }));
            Assert.That(holder.State, Is.EqualTo(ClientState.Idle), "not a lost connection");
            Assert.That(client.Reconnecting, Is.False);
            Assert.That(NetMatchContext.EndsWithSession, Is.True);
        }

        // The host's Abort (its own canon did not come back, S10b/S11a) closes its transport: without this the client
        // would only see a lost connection and wait for a host that is gone.
        [Test] public void AbortWithErrorSendsTheClientToTheMenuWithItsText()
        {
            ClientOnly();
            MultiplayerServices.BroadcastMatchError(kit.Host, OnlineTurnCoordinator.HostRestoreFailedText);
            kit.Pump();
            Assert.That(exits, Is.EqualTo(new[] { OnlineTurnCoordinator.HostRestoreFailedText }));
        }

        // The curtain takes one scene request at a time: while a reload for a canon is under way the way to the menu
        // would be dropped. The exit waits for the load (and takes nothing from the session meanwhile), then runs on Tick.
        // Edit mode: the curtain's load never runs, so it stays "loading" until the test removes it.
        [Test] public void EndDuringASceneLoadWaitsForIt()
        {
            ClientOnly();
            GameObject curtain = Game.UI.SceneLoadCurtain.Show().gameObject;
            try
            {
                Game.UI.SceneLoadCurtain.LoadScene(SceneNames.Game);
                Assert.That(Game.UI.SceneLoadCurtain.IsLoading, Is.True);
                MultiplayerServices.BroadcastMatchError(kit.Host, OnlineTurnCoordinator.HostRestoreFailedText);
                kit.Pump();
                client.Tick(10);
                Assert.That(exits, Is.Empty, "not while the scene loads");
                kit.Host.SendTo(HolderPeer, new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(5).ToDto() });
                kit.Pump();
                Assert.That(clientSnapshots.Applied, Is.Empty, "nothing is taken meanwhile");
                kit.Net.DropConnection(HolderPeer);
                kit.Pump();
                Assert.That(client.Reconnecting, Is.False, "the match is ending: no return");
            }
            finally { Object.DestroyImmediate(curtain); }
            client.Tick(20);
            Assert.That(exits, Is.EqualTo(new[] { OnlineTurnCoordinator.HostRestoreFailedText }));
        }

        // S12: an in-place apply is a synchronous call on the scene; an exit that ran inside it (an answer heard during
        // the restore) would leave a half-built world under the menu. The exit waits for the apply as for a load.
        [Test] public void EndDuringAnInPlaceApplyWaitsForIt()
        {
            ClientOnly();
            MatchSnapshotService.EnterInPlace();
            try
            {
                Assert.That(MatchSnapshotService.IsApplyingInPlace, Is.True);
                MultiplayerServices.BroadcastMatchError(kit.Host, OnlineTurnCoordinator.HostRestoreFailedText);
                kit.Pump();
                client.Tick(10);
                Assert.That(exits, Is.Empty, "not while the snapshot is applied in place");
            }
            finally { MatchSnapshotService.LeaveInPlace(); }
            client.Tick(20);
            Assert.That(exits, Is.EqualTo(new[] { OnlineTurnCoordinator.HostRestoreFailedText }));
        }

        [Test] public void LostConnectionKeepsTheMatch()
        {
            ClientOnly();
            client.Tick(0);
            Drop();
            Assert.That(exits, Is.Empty);
            Assert.That(client.Reconnecting, Is.True);
            Assert.That(client.IsDisposed, Is.False);
        }
    }
}
#endif
