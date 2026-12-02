#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using Game.Core;
using Game.Map;
using Game.Players;
using Game.Turns;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.EditorTests
{
    // S10b: an online resume shows this machine's player and opens the turn only with the right to act
    // (a real GameTurnController without a scene, as HotseatTurnFlowTests; engine-bound: runs inside Unity).
    public sealed class ResumeOnlineTests
    {
        private const string NotLocalError = "Resume: may act but the current player is not local";
        private List<PlayerSetupData> previousPlayers;
        private GameObject go;
        private PlayerSetupData a, b;

        [SetUp] public void SetUp()
        {
            previousPlayers = GameSession.Players;
            LocalSeat.Reset();
            a = Human("a"); b = Human("b");
            a.Control = PlayerControl.LocalHuman; b.Control = PlayerControl.RemoteHuman;
            GameSession.Players = new List<PlayerSetupData> { a, b };
        }

        [TearDown] public void TearDown()
        {
            if (go != null) UnityEngine.Object.DestroyImmediate(go);
            GameSession.Players = previousPlayers; LocalSeat.Reset(); VisionSystem.CurrentViewer = null;
        }

        private static PlayerSetupData Human(string id) => new PlayerSetupData { PlayerId = id, Nickname = id, IsHuman = true };

        private GameTurnController Controller()
        {
            if (go != null) UnityEngine.Object.DestroyImmediate(go);
            go = new GameObject("online resume test");
            go.AddComponent<Game.UI.CollectionRewardUI>();
            return go.AddComponent<GameTurnController>();
        }

        // Round 2, order b → a; index 0 = b (remote), 1 = a (local).
        private static GameTurnState State(int currentIndex) => new GameTurnState { Round = 2, PlayerOrder = new[] { "b", "a" },
            CurrentPlayerIndex = currentIndex,
            Completed = new[] { new PlayerTurnCount { PlayerId = "a", CompletedTurns = 1 }, new PlayerTurnCount { PlayerId = "b", CompletedTurns = 1 } },
            GreetingsShown = new[] { "a", "b" }, PendingMessages = Array.Empty<PlayerTurnMessages>() };

        [Test] public void SpectatorWhenNoRight()
        {
            var turns = Controller();
            turns.ResumeGame(State(0), SnapshotPhase.Settled, mayAct: false);
            Assert.That(turns.CurrentPlayer, Is.SameAs(b));
            Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.ExternalTurn));
            Assert.That(turns.TurnConfirmed, Is.False);
            Assert.That(VisionSystem.CurrentViewer, Is.SameAs(a));
        }

        [Test] public void LocalWithoutRightIsSpectator()
        {
            var turns = Controller();
            turns.ResumeGame(State(1), SnapshotPhase.Settled, mayAct: false);
            Assert.That(turns.CurrentPlayer, Is.SameAs(a));
            Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.ExternalTurn), "an equal PlayerId gives no right to act");
            Assert.That(turns.TurnConfirmed, Is.False);
            Assert.That(VisionSystem.CurrentViewer, Is.SameAs(a));
        }

        [Test] public void LocalSettledWithRightPlays()
        {
            var turns = Controller();
            turns.ResumeGame(State(1), SnapshotPhase.Settled, mayAct: true);
            Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.Ready));
            Assert.That(turns.TurnConfirmed, Is.True);
            Assert.That(VisionSystem.CurrentViewer, Is.SameAs(a));
        }

        [Test] public void AwaitingWithRightShowsStart()
        {
            var turns = Controller();
            turns.ResumeGame(State(1), SnapshotPhase.AwaitingConfirmation, mayAct: true);
            Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.AwaitingConfirmation));
            Assert.That(turns.TurnConfirmed, Is.False);
            Assert.That(VisionSystem.CurrentViewer, Is.SameAs(a));
        }

        [Test] public void ViewerNeverNull()
        {
            foreach (int current in new[] { 0, 1 })
            foreach (SnapshotPhase phase in new[] { SnapshotPhase.Settled, SnapshotPhase.AwaitingConfirmation })
            foreach (bool mayAct in new[] { false, true })
            {
                var turns = Controller();
                VisionSystem.CurrentViewer = null;
                if (mayAct && current == 0) LogAssert.Expect(LogType.Error, NotLocalError);
                turns.ResumeGame(State(current), phase, mayAct);
                Assert.That(VisionSystem.CurrentViewer, Is.SameAs(a), $"current {current}, {phase}, mayAct {mayAct}");
                if (mayAct && current == 0)
                    Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.ExternalTurn), "a right for another player's turn opens nothing");
            }
        }

        // Offline (no RemoteHuman) the new arguments change nothing: as HotseatTurnFlowTests.HotseatResumeSeats….
        [Test] public void OfflineUnchanged()
        {
            var c = new PlayerSetupData { PlayerId = "c", Nickname = "c" };
            b.Control = PlayerControl.LocalHuman;
            GameSession.Players = new List<PlayerSetupData> { a, b, c };
            var turns = Controller();
            var state = new GameTurnState { Round = 3, PlayerOrder = new[] { "a", "c", "b" }, CurrentPlayerIndex = 2,
                Completed = new[] { new PlayerTurnCount { PlayerId = "a", CompletedTurns = 3 },
                    new PlayerTurnCount { PlayerId = "b", CompletedTurns = 2 }, new PlayerTurnCount { PlayerId = "c", CompletedTurns = 3 } },
                GreetingsShown = new[] { "a", "b" }, PendingMessages = Array.Empty<PlayerTurnMessages>() };
            Assert.That(LocalSeat.IsOnline, Is.False);
            turns.ResumeGame(state, SnapshotPhase.AwaitingConfirmation, mayAct: false);
            Assert.That(turns.CurrentPlayer, Is.SameAs(b));
            Assert.That(LocalSeat.Current, Is.SameAs(b));
            Assert.That(VisionSystem.CurrentViewer, Is.SameAs(b));
            Assert.That(turns.TurnConfirmed, Is.True);
            Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.Ready));
        }
    }
}
#endif
