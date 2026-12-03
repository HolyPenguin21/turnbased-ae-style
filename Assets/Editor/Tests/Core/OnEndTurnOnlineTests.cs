#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Reflection;
using Game.Core;
using Game.Map;
using Game.Players;
using Game.Turns;
using NUnit.Framework;
using UnityEngine;
using static Game.EditorTests.TurnTestKit;

namespace Game.EditorTests
{
    // S11a: End Turn of an online client hands the turn to the authority instead of ending it (a real GameTurnController
    // without a scene, as HotseatTurnFlowTests; engine-bound: runs inside Unity).
    public sealed class OnEndTurnOnlineTests
    {
        private const BindingFlags InstanceMethod = BindingFlags.NonPublic | BindingFlags.Instance;
        private List<PlayerSetupData> previousPlayers;
        private GameObject go;
        private PlayerSetupData a, b;
        private RecordingTurnAuthority authority;

        [SetUp] public void SetUp()
        {
            previousPlayers = GameSession.Players;
            LocalSeat.Reset();
            a = Human("a"); b = Human("b");
            a.Control = PlayerControl.LocalHuman; b.Control = PlayerControl.RemoteHuman;
            GameSession.Players = new List<PlayerSetupData> { a, b };
            authority = new RecordingTurnAuthority();
        }

        [TearDown] public void TearDown()
        {
            if (go != null) UnityEngine.Object.DestroyImmediate(go);
            GameSession.Players = previousPlayers; LocalSeat.Reset(); VisionSystem.CurrentViewer = null;
        }

        // a (this machine) plays its leased turn: Settled with the right to act → Ready.
        private GameTurnController PlayingController()
        {
            GameTurnController turns = BareController("end turn online test");
            go = turns.gameObject;
            var state = new GameTurnState { Round = 2, PlayerOrder = new[] { "b", "a" }, CurrentPlayerIndex = 1,
                Completed = new[] { new PlayerTurnCount { PlayerId = "a", CompletedTurns = 1 }, new PlayerTurnCount { PlayerId = "b", CompletedTurns = 2 } },
                GreetingsShown = new[] { "a", "b" }, PendingMessages = Array.Empty<PlayerTurnMessages>() };
            turns.ResumeGame(state, SnapshotPhase.Settled, mayAct: true);
            Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.Ready));
            turns.TurnAuthority = authority;
            return turns;
        }

        private static void EndTurn(GameTurnController turns) =>
            typeof(GameTurnController).GetMethod("OnEndTurnClicked", InstanceMethod).Invoke(turns, null);

        [Test] public void HandedInTurnWaitsForTheHost()
        {
            authority.SubmitResult = true;
            GameTurnController turns = PlayingController();
            EndTurn(turns);
            Assert.That(authority.Submissions, Is.EqualTo(1));
            Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.ExternalTurn));
            Assert.That(turns.TurnConfirmed, Is.False);
            Assert.That(turns.CurrentPlayer, Is.SameAs(a), "AdvanceToNextPlayer was not called");
            Assert.That(authority.TurnsStarted, Is.Empty, "no next turn started");
        }

        [Test] public void RefusalKeepsTheTurn()
        {
            authority.SubmitReason = "Finish the battle first.";
            GameTurnController turns = PlayingController();
            EndTurn(turns);
            Assert.That(authority.Submissions, Is.EqualTo(1));
            Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.Ready));
            Assert.That(turns.TurnConfirmed, Is.True);
            Assert.That(turns.CurrentPlayer, Is.SameAs(a));
        }

        [Test] public void ConcludeRemoteTurnNeedsTheRemoteTurn()
        {
            GameTurnController turns = PlayingController();
            Assert.Throws<InvalidOperationException>(() => turns.ConcludeRemoteTurn(a, Array.Empty<string>()), "a local turn");
        }
    }
}
#endif
