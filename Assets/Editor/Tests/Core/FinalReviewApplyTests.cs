#if UNITY_INCLUDE_TESTS
using System.Reflection;
using Game.Core;
using Game.Map;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S11b: the host's finished map applied at a client through the real scene owner (CitadelSetupController →
    // MatchRestoreCoordinator → ResumeFinished). The loser's own memory still holds the building the host's world has
    // lost; after the final map the world is the host's, the match is finished and nothing starts (no turn, no AI, no
    // lease). A failed apply and its retry: FinalTurnReconnectTests.FailedFinalMapIsRetried. Native fixture: MatchSaveTestWorld.
    public sealed class FinalReviewApplyTests : MatchSaveTestWorld
    {
        [TearDown] public void EndOnlineMatch()
        {
            TurnAuthoritySlot.Clear();
            NetMatchContext.End();
            VisionSystem.ShowFinishedMatch = false;
        }

        [Test] public void FinalMapReplacesTheObserversWorldWithoutStartingATurn()
        {
            CaptureFile();
            PlayerSetupData host = AddLocalViewerForRemoteTurn();
            // The host's world at the end: the remote loser's building is gone (its own memory still shows it), the AI and
            // the loser are out.
            using (MatchRestoreScope.Begin()) BuildingRegistry.Unregister(Hidden);
            Assert.That(HumanVisualMemory.CaptureState(_ => "memory").Players, Is.Not.Empty, "the remembered building");
            outgoingHuman.IsEliminated = true;
            outgoingAi.IsEliminated = true;
            FinishOutgoingMatch();
            FinalSnapshotDto map = MatchSnapshotService.CaptureFinal(host, config, outgoingMap, outgoingTurns, outgoingSelection);
            var result = new MatchFinished { MatchId = GameSession.MatchId, WinnerPlayerId = "host", Round = 7, Snapshot = map };

            // The loser's machine.
            NetMatchContext.Begin(GameSession.MatchId, "human", null, isHost: false);
            Assert.That(MatchSnapshotService.TryAcceptFinal(result, config, out IMatchRestoreSource source, out string error),
                Is.EqualTo(MatchSnapshotService.AcceptResult.Accepted), error);
            var authority = new RecordingTurnAuthority();
            TurnAuthoritySlot.Set(authority);
            Assert.That(GameSession.TryPrepareRestore(source, config, out error, SnapshotPhase.Settled, mayAct: false,
                MatchSaveValidation.FinalReview), Is.True, error);
            CitadelSetupController setup = PrepareScene(source, out _, out GameTurnController turns, out _);
            turns.TurnAuthority = authority;
            int starts = 0;
            turns.TurnStarted += _ => starts++;
            Assert.That(RestoreThroughSceneOwner(setup), Is.True, GameSession.SetupError);

            Assert.That(GameSession.PendingRestore, Is.Null);
            Assert.That(authority.CompletedPhase, Is.EqualTo(SnapshotPhase.Settled), "the restore completed");
            Assert.That(authority.Failures, Is.Empty);
            Assert.That(turns.IsMatchFinished, Is.True);
            Assert.That(GameSession.FinalResult.HasValue, Is.True, "movement, aviation and battles see the end (FinalResult)");
            Assert.That(GameSession.FinalResult.Value.Draw, Is.False);
            Assert.That(turns.CurrentPlayer, Is.Null);
            Assert.That(starts, Is.Zero, "no turn starts");
            Assert.That(authority.TurnsStarted, Is.Empty, "no turn, no AI, no lease");
            Assert.That(turns.TurnNumber, Is.EqualTo(7));
            Assert.That(turns.CanSaveMatch(out _), Is.False, "a finished map is never saved");
            Assert.That(BuildingRegistry.FindAt(Hidden), Is.Null, "the host's world: the building is gone");
            Assert.That(VisionSystem.CurrentViewer.PlayerId, Is.EqualTo("human"), "the view stays this machine's player");
            Assert.That(GameSession.Players.Find(p => p.PlayerId == "host").IsEliminated, Is.False);

            typeof(GameTurnController).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(turns, null);
            Assert.That(turns.IsPostMatchInspection, Is.True, "the whole map is open");
            Assert.That(VisionSystem.RevealAllForPresentation, Is.True);
            Assert.That(authority.Winners.Count, Is.EqualTo(1), "presented once (a client's coordinator ignores it)");
            Assert.That(authority.Winners[0].PlayerId, Is.EqualTo("host"));
        }
    }
}
#endif
