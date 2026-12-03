#if UNITY_INCLUDE_TESTS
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
    // S11b: who concludes an elimination online. The host concludes the eliminations a remote turn brought (announced once,
    // then the end of the match); a client holding a lease keeps an elimination in its own world and hands the turn in.
    // A real GameTurnController without a scene and a recording turn authority (engine-bound: Unity only).
    public sealed class RemoteEliminationTests
    {
        private const BindingFlags InstanceMethod = BindingFlags.NonPublic | BindingFlags.Instance;
        private List<PlayerSetupData> previousPlayers;
        private Game.Campaign.CompletedMatchResult? previousResult;
        private bool previousReveal;
        private GameObject go;
        private RecordingTurnAuthority authority;
        private PlayerSetupData a, b, c;

        [SetUp] public void SetUp()
        {
            previousPlayers = GameSession.Players;
            previousResult = GameSession.FinalResult;
            previousReveal = VisionSystem.ShowFinishedMatch;
            typeof(GameSession).GetProperty(nameof(GameSession.FinalResult)).SetValue(null, null);
            VisionSystem.ShowFinishedMatch = false;
            LocalSeat.Reset();
            authority = new RecordingTurnAuthority();
            a = Human("a"); b = Human("b"); c = new PlayerSetupData { PlayerId = "c", Nickname = "c" };
        }

        [TearDown] public void TearDown()
        {
            if (go != null) Object.DestroyImmediate(go);
            GameSession.Players = previousPlayers;
            LocalSeat.Reset();
            VisionSystem.CurrentViewer = null;
            typeof(GameSession).GetProperty(nameof(GameSession.FinalResult)).SetValue(null, previousResult);
            VisionSystem.ShowFinishedMatch = previousReveal;
        }

        // The match a (this machine at the host) → b (remote) → c (AI), resumed on b's turn; mayAct as told.
        private GameTurnController Controller(string local, bool mayAct)
        {
            a.Control = local == "a" ? PlayerControl.LocalHuman : PlayerControl.RemoteHuman;
            b.Control = local == "b" ? PlayerControl.LocalHuman : PlayerControl.RemoteHuman;
            GameSession.Players = new List<PlayerSetupData> { a, b, c };
            GameTurnController turns = BareController("remote elimination");
            go = turns.gameObject;
            turns.ResumeGame(TurnState(new[] { "a", "b", "c" }, 1), SnapshotPhase.Settled, mayAct);
            turns.TurnAuthority = authority;
            return turns;
        }

        private static void Eliminate(GameTurnController turns, PlayerSetupData player) =>
            typeof(GameTurnController).GetMethod("EliminatePlayer", InstanceMethod).Invoke(turns, new object[] { player });

        private static void LateUpdate(GameTurnController turns) =>
            typeof(GameTurnController).GetMethod("LateUpdate", InstanceMethod).Invoke(turns, null);

        [Test] public void HostConcludesNewlyEliminated()
        {
            GameTurnController turns = Controller("a", mayAct: false);
            Assert.That(turns.Phase, Is.EqualTo(StrategicTurnPhase.ExternalTurn));
            c.IsEliminated = true;   // the restored world of b's turn: b destroyed c's citadel
            Assert.That(turns.ConcludeRemoteTurn(b, new string[0]), Is.True, "two still live: the match goes on");
            Assert.That(authority.Eliminated, Is.EqualTo(new[] { c }), "announced once");
            Assert.That(turns.IsMatchFinished, Is.False);
        }

        [Test] public void HostDoesNotAnnounceAnEarlierElimination()
        {
            GameTurnController turns = Controller("a", mayAct: false);
            c.IsEliminated = true;
            Assert.That(turns.ConcludeRemoteTurn(b, new[] { "c" }), Is.True);
            Assert.That(authority.Eliminated, Is.Empty);
        }

        // The last enemy fell in b's turn: the host ends the match; the result goes out once the world is stable.
        [Test] public void HostFinishesWhenOneIsLeft()
        {
            GameTurnController turns = Controller("a", mayAct: false);
            a.IsEliminated = true; c.IsEliminated = true;
            Assert.That(turns.ConcludeRemoteTurn(b, new string[0]), Is.False, "no next turn");
            Assert.That(authority.Eliminated, Is.EquivalentTo(new[] { a, c }));
            Assert.That(turns.IsMatchFinished, Is.True);
            Assert.That(authority.Winners, Is.Empty, "not from inside the restore");
            LateUpdate(turns);
            Assert.That(authority.Winners, Is.EqualTo(new[] { b }));
            LateUpdate(turns);
            Assert.That(authority.Winners.Count, Is.EqualTo(1));
        }

        [Test] public void ClientDoesNotSetGameOver()
        {
            authority.LeaseHolderClient = true;
            GameTurnController turns = Controller("b", mayAct: true);
            Eliminate(turns, c);
            Assert.That(authority.AutoSubmits, Is.Empty, "two still live and the holder stands: the turn goes on");
            Eliminate(turns, a);
            Assert.That(turns.IsMatchFinished, Is.False);
            Assert.That(typeof(GameTurnController).GetField("_gameOver", InstanceMethod).GetValue(turns), Is.False);
            Assert.That(authority.AutoSubmits, Is.EqualTo(new[] { true }));
            Assert.That(authority.Eliminated, Is.Empty, "only the host announces");
            Assert.That(turns.InputBlocked, Is.True, "no new commands until the host answers");
            LateUpdate(turns);
            Assert.That(authority.Winners, Is.Empty, "the client never declares the result");
        }

        [Test] public void ClientHolderFallingHandsInFinal()
        {
            authority.LeaseHolderClient = true;
            GameTurnController turns = Controller("b", mayAct: true);
            Eliminate(turns, b);
            Assert.That(authority.AutoSubmits, Is.EqualTo(new[] { true }), "a and c still live, but the holder fell");
            Assert.That(turns.IsMatchFinished, Is.False);
            Assert.That(authority.Eliminated, Is.Empty);
        }
    }
}
#endif
