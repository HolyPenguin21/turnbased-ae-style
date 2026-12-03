#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Game.Core;
using Game.Map;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Turns;
using NUnit.Framework;
using UnityEngine;
using static Game.EditorTests.TurnTestKit;

namespace Game.EditorTests
{
    // S11b, the whole final hand-in over Loopback: the client b destroys a's last citadel in its lease → the turn is handed in
    // by itself with the relaxed check → the host restores it, answers TurnAccepted without a canon number, announces the
    // elimination and, once its world is stable, sends exactly one MatchFinished; no next turn and no canon after it.
    // Two machines in one process: each has its own coordinator, controller and players; GameSession.Players is switched
    // to the machine that runs (the network context is the host's). The snapshots are fakes; the controllers are real
    // (engine-bound: Unity only).
    public sealed class FinalTurnEndToEndTests
    {
        private const BindingFlags InstanceMethod = BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly NetPeerId ClientPeer = new NetPeerId(2);

        private SessionTestKit kit;
        private ClientSession clientSession;
        private FakeMatchSnapshots hostSnapshots, clientSnapshots;
        private OnlineTurnCoordinator hostCoordinator, clientCoordinator;
        private List<PlayerSetupData> previousPlayers, hostPlayers, clientPlayers;
        private Game.Campaign.CompletedMatchResult? previousResult;
        private string previousMatchId;
        private bool previousReveal;
        private readonly List<GameObject> objects = new List<GameObject>();
        private readonly List<INetMessage> toClient = new List<INetMessage>();
        private readonly List<TurnSubmitted> submitted = new List<TurnSubmitted>();
        private FinalSnapshotDto finalMap;

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            previousPlayers = GameSession.Players;
            previousResult = GameSession.FinalResult;
            previousReveal = VisionSystem.ShowFinishedMatch;
            previousMatchId = GameSession.MatchId;
            typeof(GameSession).GetProperty(nameof(GameSession.FinalResult)).SetValue(null, null);
            VisionSystem.ShowFinishedMatch = false;
            SetMatchId(OnlineTurnTestKit.MatchId);   // a running match: the client's capture checks it (HasMatch)
            hostPlayers = Players(local: "a");
            clientPlayers = Players(local: "b");
            kit = new SessionTestKit();
            clientSession = kit.Join(ClientPeer.Value);
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "a",
                new Dictionary<string, NetPeerId> { { "a", SessionTestKit.HostPeer }, { "b", ClientPeer } }, isHost: true);
            finalMap = new FinalSnapshotDto { PerspectivePlayerId = "a", SchemaHash = new string('a', 64), Sha256 = new byte[32], SaveBytes = new byte[] { 7 } };
            // The host restores b's handed-in world: a's citadel is gone in it.
            hostSnapshots = new FakeMatchSnapshots((e, mayAct) => hostPlayers[0].IsEliminated = true)
            {
                TracksApply = true, Decode = Decode, CaptureFinalWith = perspective => finalMap,
            };
            clientSnapshots = new FakeMatchSnapshots { CaptureWith = (phase, holder) => OnlineTurnTestKit.Envelope(0, holder, phase) };
            hostCoordinator = new OnlineTurnCoordinator(kit.Host, null, hostSnapshots);
            clientCoordinator = new OnlineTurnCoordinator(null, clientSession, clientSnapshots);
            NetMatchContext.UseTurnCoordinator(hostCoordinator);
            clientSession.Subscribe<TurnAccepted>((m, from) => toClient.Add(m));
            clientSession.Subscribe<CanonUpdate>((m, from) => toClient.Add(m));
            clientSession.Subscribe<LeaseGranted>((m, from) => toClient.Add(m));
            clientSession.Subscribe<TurnStarted>((m, from) => toClient.Add(m));
            clientSession.Subscribe<PlayerEliminated>((m, from) => toClient.Add(m));
            clientSession.Subscribe<MatchFinished>((m, from) => toClient.Add(m));
            kit.Host.Subscribe<TurnSubmitted>((m, from) => submitted.Add(m));
        }

        [TearDown] public void TearDown()
        {
            foreach (GameObject go in objects) if (go != null) Object.DestroyImmediate(go);
            objects.Clear();
            toClient.Clear();
            submitted.Clear();
            clientCoordinator.Dispose();
            NetMatchContext.End();
            MultiplayerServices.Shutdown();
            GameSession.Players = previousPlayers;
            LocalSeat.Reset();
            VisionSystem.CurrentViewer = null;
            typeof(GameSession).GetProperty(nameof(GameSession.FinalResult)).SetValue(null, previousResult);
            VisionSystem.ShowFinishedMatch = previousReveal;
            SetMatchId(previousMatchId);
        }

        private static void SetMatchId(string id) => typeof(GameSession)
            .GetField("<MatchId>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, id);

        private static List<PlayerSetupData> Players(string local)
        {
            PlayerSetupData a = Human("a"), b = Human("b");
            a.Control = local == "a" ? PlayerControl.LocalHuman : PlayerControl.RemoteHuman;
            b.Control = local == "b" ? PlayerControl.LocalHuman : PlayerControl.RemoteHuman;
            return new List<PlayerSetupData> { a, b };
        }

        private void On(List<PlayerSetupData> machine)
        {
            GameSession.Players = machine;
            LocalSeat.Reset();
        }

        // b's handed-in turn decodes with a eliminated (the relaxed check); its start canon with both alive.
        private static StubRestoreSource Decode(MatchSnapshotEnvelope e)
        {
            List<PlayerSetupData> players = Players(local: "a");
            players[0].IsEliminated = e.Phase == SnapshotPhase.Settled;
            return new StubRestoreSource
            {
                MatchId = e.MatchId, Players = players,
                Turn = new GameTurnState { Round = 2, PlayerOrder = new[] { "a", "b" }, CurrentPlayerIndex = 1 },
            };
        }

        private GameTurnController Controller(string name, OnlineTurnCoordinator coordinator, bool mayAct)
        {
            GameTurnController turns = BareController(name);
            objects.Add(turns.gameObject);
            turns.ResumeGame(TurnState(new[] { "a", "b" }, 1), SnapshotPhase.Settled, mayAct);
            turns.TurnAuthority = coordinator;
            coordinator.Attach(turns);
            return turns;
        }

        private static List<T> Of<T>(List<INetMessage> messages) => messages.OfType<T>().ToList();

        [Test] public void LastCitadelInTheLeaseEndsTheMatchOnce()
        {
            // Host: b's turn starts, its start canon is b's lease.
            On(hostPlayers);
            GameTurnController hostTurns = Controller("host", hostCoordinator, mayAct: false);
            MatchSnapshotEnvelope start = MatchSnapshotService.PublishCanon(OnlineTurnTestKit.Envelope(0, "b", SnapshotPhase.AwaitingConfirmation));
            hostCoordinator.GrantLease("b", start);
            LeaseRecord lease = hostCoordinator.Journal.Active;

            // Client b: the lease is up; b's missile destroys a's last citadel.
            On(clientPlayers);
            kit.Pump();
            Assert.That(clientCoordinator.ClientLease, Is.Not.Null);
            GameTurnController clientTurns = Controller("client", clientCoordinator, mayAct: true);
            Assert.That(clientCoordinator.IsLeaseHolderClient, Is.True);
            typeof(GameTurnController).GetMethod("EliminatePlayer", InstanceMethod).Invoke(clientTurns, new object[] { clientPlayers[0] });
            Assert.That(clientTurns.IsMatchFinished, Is.False, "the client never ends the match itself");
            clientCoordinator.Tick(0);
            kit.Pump();
            Assert.That(clientSnapshots.CaptureValidations, Is.EqualTo(new[] { MatchSaveValidation.FinalTurnSubmission }),
                "captured with the relaxed check (its self-check passes)");
            TurnSubmitted m = submitted.Single();
            Assert.That(m.Final, Is.True);
            Assert.That(m.LeaseId, Is.EqualTo(lease.LeaseId));
            Assert.That(clientTurns.Phase, Is.EqualTo(StrategicTurnPhase.ExternalTurn), "handed in, waiting for the host");
            clientCoordinator.Tick(0);
            kit.Pump();
            Assert.That(submitted.Count, Is.EqualTo(1), "handed in once");

            // Host: the relaxed hand-in is restored and accepted without becoming a canon.
            On(hostPlayers);
            Assert.That(hostSnapshots.Applied.Count, Is.EqualTo(1));
            hostCoordinator.OnRestoreCompleted(SnapshotPhase.Settled);
            kit.Pump();
            Assert.That(hostTurns.IsMatchFinished, Is.True);
            Assert.That(hostTurns.Phase, Is.EqualTo(StrategicTurnPhase.Finished), "AdvanceAfterRemoteTurn was not called");
            Assert.That(hostSnapshots.FinalCaptures, Is.Zero, "the result waits for the stable world");
            typeof(GameTurnController).GetMethod("LateUpdate", InstanceMethod).Invoke(hostTurns, null);
            typeof(GameTurnController).GetMethod("LateUpdate", InstanceMethod).Invoke(hostTurns, null);

            // Client: the answer, the elimination and the one result.
            On(clientPlayers);
            kit.Pump();
            TurnAccepted accepted = Of<TurnAccepted>(toClient).Single();
            Assert.That(accepted.AcceptedCanonSeq, Is.Zero, "a final hand-in is never a canon");
            Assert.That(Of<PlayerEliminated>(toClient).Single().PlayerId, Is.EqualTo("a"));
            MatchFinished finished = Of<MatchFinished>(toClient).Single();
            Assert.That(finished.WinnerPlayerId, Is.EqualTo("b"));
            Assert.That(finished.Snapshot.SaveBytes, Is.EqualTo(finalMap.SaveBytes));
            Assert.That(hostSnapshots.FinalCaptures, Is.EqualTo(1));
            Assert.That(Of<TurnStarted>(toClient), Is.Empty, "no next turn");
            Assert.That(Of<CanonUpdate>(toClient), Is.Empty, "no canon after the final hand-in");
            Assert.That(Of<LeaseGranted>(toClient).Count, Is.EqualTo(1), "only the first lease");
            Assert.That(MatchSnapshotService.LastPublished, Is.SameAs(start), "LastPublished stays the lease's start canon");
            Assert.That(lease.StartCanon.CanonSeq, Is.EqualTo(start.CanonSeq));
            Assert.That(hostCoordinator.Finished.WinnerPlayerId, Is.EqualTo("b"), "the host keeps the one result");
            Assert.That(clientCoordinator.PendingSubmission, Is.Null);
            Assert.That(clientCoordinator.ClientLease, Is.Null);
            Assert.That(clientSnapshots.FinalsApplied.Count, Is.EqualTo(1), "the client applies the final map");
            Assert.That(clientSnapshots.Applied.Count, Is.EqualTo(1), "only the lease's world before it");
        }
    }
}
#endif
