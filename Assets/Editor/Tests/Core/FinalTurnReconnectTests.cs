#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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
    // S11b: after the end of the match the host repeats its one MatchFinished (a return, a CanonRequest, the holder's
    // retry) and answers only a known submission; a client takes one result, applies its final map once and tries again
    // only after a failed apply. Loopback sessions, fake snapshots; the host's controller is real (engine-bound: Unity only).
    public sealed class FinalTurnReconnectTests
    {
        private const BindingFlags InstanceMethod = BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly NetPeerId HolderPeer = new NetPeerId(2);
        private static readonly NetPeerId ReturningPeer = new NetPeerId(3);

        private SessionTestKit kit;
        private ClientSession holder, returning;
        private FakeMatchSnapshots snapshots;
        private OnlineTurnCoordinator coordinator;
        private List<PlayerSetupData> previousPlayers;
        private Game.Campaign.CompletedMatchResult? previousResult;
        private bool previousReveal;
        private readonly List<GameObject> objects = new List<GameObject>();
        private readonly List<INetMessage> toHolder = new List<INetMessage>();
        private readonly List<INetMessage> toReturning = new List<INetMessage>();
        private readonly List<CanonRequest> requests = new List<CanonRequest>();
        private PlayerSetupData a, b, c;
        private FinalSnapshotDto finalMap;

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            previousPlayers = GameSession.Players;
            previousResult = GameSession.FinalResult;
            previousReveal = VisionSystem.ShowFinishedMatch;
            typeof(GameSession).GetProperty(nameof(GameSession.FinalResult)).SetValue(null, null);
            VisionSystem.ShowFinishedMatch = false;
            LocalSeat.Reset();
            a = Human("a"); b = Human("b"); c = Human("c");
            a.Control = PlayerControl.LocalHuman; b.Control = PlayerControl.RemoteHuman; c.Control = PlayerControl.RemoteHuman;
            c.IsEliminated = true;   // fell earlier; still connected, watching
            GameSession.Players = new List<PlayerSetupData> { a, b, c };
            kit = new SessionTestKit();
            holder = kit.Join(HolderPeer.Value);
            returning = kit.Join(ReturningPeer.Value);
            finalMap = new FinalSnapshotDto { PerspectivePlayerId = "a", SchemaHash = new string('a', 64), Sha256 = new byte[32], SaveBytes = new byte[] { 4, 2 } };
            requests.Clear();
            kit.Host.Subscribe<CanonRequest>((m, from) => requests.Add(m));
        }

        [TearDown] public void TearDown()
        {
            foreach (GameObject go in objects) if (go != null) Object.DestroyImmediate(go);
            objects.Clear();
            toHolder.Clear();
            toReturning.Clear();
            coordinator?.Dispose();
            coordinator = null;
            NetMatchContext.End();
            MultiplayerServices.Shutdown();
            GameSession.Players = previousPlayers;
            LocalSeat.Reset();
            VisionSystem.CurrentViewer = null;
            typeof(GameSession).GetProperty(nameof(GameSession.FinalResult)).SetValue(null, previousResult);
            VisionSystem.ShowFinishedMatch = previousReveal;
        }

        private static List<T> Of<T>(List<INetMessage> messages) => messages.OfType<T>().ToList();

        private static void Record(ClientSession session, List<INetMessage> into)
        {
            session.Subscribe<LeaseGranted>((m, from) => into.Add(m));
            session.Subscribe<TurnAccepted>((m, from) => into.Add(m));
            session.Subscribe<TurnRejected>((m, from) => into.Add(m));
            session.Subscribe<CanonUpdate>((m, from) => into.Add(m));
            session.Subscribe<TurnStarted>((m, from) => into.Add(m));
            session.Subscribe<PlayerEliminated>((m, from) => into.Add(m));
            session.Subscribe<MatchFinished>((m, from) => into.Add(m));
        }

        // ---- Host ----

        private void Host()
        {
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "a", new Dictionary<string, NetPeerId>
                { { "a", SessionTestKit.HostPeer }, { "b", HolderPeer }, { "c", ReturningPeer } }, isHost: true);
            snapshots = new FakeMatchSnapshots((e, mayAct) => a.IsEliminated = true)
            {
                TracksApply = true, Decode = Decode, CaptureFinalWith = perspective => finalMap,
            };
            coordinator = new OnlineTurnCoordinator(kit.Host, null, snapshots);
            NetMatchContext.UseTurnCoordinator(coordinator);
            Record(holder, toHolder);
            Record(returning, toReturning);
        }

        // Round 2, order a → b → c, b's turn. The handed-in turn (Settled) has a eliminated; c fell before.
        private static StubRestoreSource Decode(MatchSnapshotEnvelope e)
        {
            PlayerSetupData da = Human("a"), db = Human("b"), dc = Human("c");
            dc.IsEliminated = true;
            da.IsEliminated = e.Phase == SnapshotPhase.Settled;
            return new StubRestoreSource
            {
                MatchId = e.MatchId, Players = new List<PlayerSetupData> { da, db, dc },
                Turn = new GameTurnState { Round = 2, PlayerOrder = new[] { "a", "b", "c" }, CurrentPlayerIndex = 1 },
            };
        }

        private static TurnSubmitted Final(LeaseRecord lease, string id = "s1") => new TurnSubmitted
        {
            LeaseId = lease.LeaseId, SubmissionId = id, BaseCanonSeq = lease.BaseCanonSeq, Final = true,
            Envelope = OnlineTurnTestKit.Envelope(0, "b", SnapshotPhase.Settled).ToDto(),
        };

        private void Send(ClientSession from, INetMessage m)
        {
            from.Send(m);
            kit.Pump();
        }

        // b's final hand-in ends the match at the host; returns the submission.
        private TurnSubmitted FinishThroughFinalHandIn(out GameTurnController turns)
        {
            Host();
            turns = BareController("host");
            objects.Add(turns.gameObject);
            turns.ResumeGame(TurnState(new[] { "a", "b", "c" }, 1), SnapshotPhase.Settled, mayAct: false);
            turns.TurnAuthority = coordinator;
            coordinator.Attach(turns);
            MatchSnapshotEnvelope start = MatchSnapshotService.PublishCanon(OnlineTurnTestKit.Envelope(0, "b", SnapshotPhase.AwaitingConfirmation));
            coordinator.GrantLease("b", start);
            kit.Pump();
            TurnSubmitted m = Final(coordinator.Journal.Active);
            Send(holder, m);
            coordinator.OnRestoreCompleted(SnapshotPhase.Settled);
            typeof(GameTurnController).GetMethod("LateUpdate", InstanceMethod).Invoke(turns, null);
            kit.Pump();
            Assert.That(coordinator.Finished, Is.Not.Null);
            Assert.That(Of<MatchFinished>(toReturning).Count, Is.EqualTo(1), "the eliminated get the result too");
            return m;
        }

        [Test] public void ReturnAfterFinishGetsFinalSnapshot()
        {
            FinishThroughFinalHandIn(out _);
            toReturning.Clear();
            Assert.That(coordinator.TrySendFinished(ReturningPeer), Is.True);
            kit.Pump();
            MatchFinished again = Of<MatchFinished>(toReturning).Single();
            Assert.That(again.Snapshot.SaveBytes, Is.EqualTo(finalMap.SaveBytes));
            Assert.That(again.WinnerPlayerId, Is.EqualTo("b"));
            Assert.That(Of<CanonUpdate>(toReturning), Is.Empty);
            Assert.That(Of<LeaseGranted>(toReturning), Is.Empty);

            // A CanonRequest from behind the last canon gets the same result, never a canon.
            toReturning.Clear();
            Send(returning, new CanonRequest { LastKnownSeq = 0 });
            Assert.That(Of<MatchFinished>(toReturning).Count, Is.EqualTo(1));
            Assert.That(Of<CanonUpdate>(toReturning), Is.Empty);
            Assert.That(snapshots.FinalCaptures, Is.EqualTo(1), "captured once");
        }

        [Test] public void TrySendFinishedIsFalseWhileTheMatchGoesOn()
        {
            Host();
            Assert.That(coordinator.TrySendFinished(ReturningPeer), Is.False);
        }

        [Test] public void HolderRetryAfterFinish()
        {
            TurnSubmitted m = FinishThroughFinalHandIn(out GameTurnController turns);
            TurnAccepted first = Of<TurnAccepted>(toHolder).Single();
            Assert.That(first.AcceptedCanonSeq, Is.Zero);
            // The answer was lost: the same submission comes again.
            Send(holder, m);
            List<TurnAccepted> accepted = Of<TurnAccepted>(toHolder);
            Assert.That(accepted.Count, Is.EqualTo(2));
            Assert.That(accepted[1].AcceptedCanonSeq, Is.EqualTo(first.AcceptedCanonSeq), "the journal's answer");
            Assert.That(snapshots.Applied.Count, Is.EqualTo(1), "applied once");
            Assert.That(Of<PlayerEliminated>(toReturning).Count, Is.EqualTo(1), "concluded once");
            Assert.That(turns.IsMatchFinished, Is.True);
            Assert.That(coordinator.TrySendFinished(HolderPeer), Is.True);
            kit.Pump();
            Assert.That(Of<MatchFinished>(toHolder).Count, Is.EqualTo(2));
            Assert.That(snapshots.FinalCaptures, Is.EqualTo(1));
        }

        [Test] public void UnknownSubmissionAfterFinishIgnored()
        {
            TurnSubmitted m = FinishThroughFinalHandIn(out _);
            int answers = Of<TurnAccepted>(toHolder).Count + Of<TurnRejected>(toHolder).Count;
            var unknown = Final(new LeaseRecord { LeaseId = m.LeaseId, BaseCanonSeq = m.BaseCanonSeq }, "s2");
            Send(holder, unknown);
            Assert.That(Of<TurnAccepted>(toHolder).Count + Of<TurnRejected>(toHolder).Count, Is.EqualTo(answers), "no answer");
            Assert.That(snapshots.Applied.Count, Is.EqualTo(1), "nothing applied");
            Assert.That(snapshots.HostRestores, Is.Empty, "no rollback");
            Assert.That(Of<LeaseGranted>(toHolder).Count, Is.EqualTo(1), "no new lease");
        }

        // ---- Client ----

        private void Client()
        {
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "b", null, isHost: false);
            snapshots = new FakeMatchSnapshots { TracksApply = true, CaptureWith = (phase, h) => OnlineTurnTestKit.Envelope(0, h, phase) };
            coordinator = new OnlineTurnCoordinator(null, holder, snapshots);
            NetMatchContext.UseTurnCoordinator(coordinator);
        }

        private void Lease(string id, long seq)
        {
            kit.Host.SendTo(HolderPeer, new LeaseGranted
            {
                LeaseId = id, BaseCanonSeq = seq, Envelope = OnlineTurnTestKit.Envelope(seq, "b", SnapshotPhase.AwaitingConfirmation).ToDto(),
            });
            kit.Pump();
        }

        private MatchFinished Result(byte sha = 0) => new MatchFinished
        {
            MatchId = OnlineTurnTestKit.MatchId, WinnerPlayerId = "b", Round = 2,
            Snapshot = new FinalSnapshotDto { PerspectivePlayerId = "a", SchemaHash = finalMap.SchemaHash,
                Sha256 = Enumerable.Repeat(sha, 32).ToArray(), SaveBytes = finalMap.SaveBytes },
        };

        private void Deliver(INetMessage m)
        {
            kit.Host.SendTo(HolderPeer, m);
            kit.Pump();
        }

        [Test] public void ClientShowsResultOnce()
        {
            Client();
            Lease("L1", 5);
            coordinator.OnRestoreCompleted(SnapshotPhase.AwaitingConfirmation);
            Assert.That(coordinator.TrySubmitLocalTurn(b, out _), Is.True);
            Assert.That(coordinator.PendingSubmission, Is.Not.Null);
            Deliver(Result());
            Deliver(Result());
            Assert.That(snapshots.FinalsApplied.Count, Is.EqualTo(1), "one apply for two deliveries");
            Assert.That(coordinator.PendingSubmission, Is.Null);
            Assert.That(coordinator.ClientLease, Is.Null);
            Assert.That(coordinator.IsLeaseHolderClient, Is.False);
            coordinator.OnRestoreCompleted(SnapshotPhase.Settled);
            Assert.That(coordinator.ResultApplied, Is.True);
            Deliver(Result());
            Assert.That(snapshots.FinalsApplied.Count, Is.EqualTo(1), "applied stays applied");

            // Nothing of the match is taken after its result.
            Deliver(new CanonUpdate { Envelope = OnlineTurnTestKit.Envelope(9).ToDto() });
            Lease("L2", 10);
            Assert.That(snapshots.Applied.Count, Is.EqualTo(1), "only the first lease");
            Assert.That(coordinator.ClientLease, Is.Null);
        }

        [Test] public void AnotherResultForTheSameMatchIsIgnored()
        {
            Client();
            Deliver(Result());
            LogAssert.Expect(LogType.Error, new Regex("Another result for the same match"));
            Deliver(Result(sha: 1));
            Assert.That(snapshots.FinalsApplied.Count, Is.EqualTo(1));
            Assert.That(coordinator.Result.Snapshot.Sha256[0], Is.Zero);
        }

        [Test] public void InvalidResultIsNotTaken()
        {
            Client();
            snapshots.FinalValid = m => false;
            LogAssert.Expect(LogType.Warning, new Regex("Match result rejected"));
            Deliver(Result());
            Assert.That(coordinator.Result, Is.Null);
            Assert.That(snapshots.FinalsApplied, Is.Empty);
        }

        [Test] public void ResultWaitsForTheApplyInProgress()
        {
            Client();
            Lease("L1", 5);
            Assert.That(MatchSnapshotService.IsApplying, Is.True);
            Deliver(Result());
            Assert.That(snapshots.FinalsApplied, Is.Empty, "after the lease's world");
            coordinator.OnRestoreCompleted(SnapshotPhase.AwaitingConfirmation);
            Assert.That(snapshots.FinalsApplied.Count, Is.EqualTo(1));
            Assert.That(coordinator.ClientLease, Is.Null, "the result ended the lease");
        }

        // A failed final map keeps the commands closed; the host's repeat (asked by CanonRequest) is applied again.
        [Test] public void FailedFinalMapIsRetried()
        {
            Client();
            a.Control = PlayerControl.RemoteHuman; b.Control = PlayerControl.LocalHuman;
            GameTurnController turns = BareController("client");
            objects.Add(turns.gameObject);
            turns.ResumeGame(TurnState(new[] { "a", "b", "c" }, 0), SnapshotPhase.Settled, mayAct: false);
            turns.TurnAuthority = coordinator;
            coordinator.Attach(turns);
            Deliver(Result());
            Assert.That(turns.InputBlocked, Is.True);
            Assert.That(OnlineTurnTestKit.FailRestore(coordinator, "final map broke"), Is.True, "the scene does not go to the menu");
            kit.Pump();
            Assert.That(requests.Count, Is.EqualTo(1), "the result is asked for again");
            Assert.That(turns.InputBlocked, Is.True, "no commands after the failure");
            Assert.That(coordinator.ResultApplied, Is.False);
            Deliver(Result());
            Assert.That(snapshots.FinalsApplied.Count, Is.EqualTo(2), "the repeat after a failure is applied");
            coordinator.OnRestoreCompleted(SnapshotPhase.Settled);
            Assert.That(coordinator.ResultApplied, Is.True);
        }
    }
}
#endif
