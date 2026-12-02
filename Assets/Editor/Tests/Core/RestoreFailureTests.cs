#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using Game.Core;
using Game.Multiplayer;
using Game.Players;
using Game.Setup;
using Game.Turns;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.EditorTests
{
    // S10b: a failed restore goes to the online turn authority; the scene clears the match only when nobody takes it.
    public sealed class RestoreFailureTests
    {
        private Scene scene;
        private List<PlayerSetupData> previousPlayers;

        [SetUp] public void SetUp()
        {
            previousPlayers = GameSession.Players;
            NetMatchContext.End();
            GameSession.SetupError = null;
            scene = IsolatedTestScene.Open();
        }

        [TearDown] public void TearDown()
        {
            GameSession.SetupError = null;
            GameSession.Players = previousPlayers;
            NetMatchContext.End();
            IsolatedTestScene.Close(scene);
        }

        private static GameTurnController Controller(ITurnAuthority authority)
        {
            var go = new GameObject("restore failure test");
            go.AddComponent<Game.UI.CollectionRewardUI>();
            var turns = go.AddComponent<GameTurnController>();
            turns.TurnAuthority = authority;
            return turns;
        }

        [Test] public void OnlineFailureHandedOff()
        {
            var authority = new RecordingTurnAuthority { TakesFailures = true };
            var turns = Controller(authority);
            MatchSessionStage before = GameSession.Stage;
            var error = new InvalidOperationException("restore broke");
            Assert.That(MatchSceneAssembly.FailReconstructionOrHandOff(error, turns), Is.True);
            Assert.That(authority.Failures, Is.EqualTo(new[] { error }));
            Assert.That(GameSession.SetupError, Is.Null);
            Assert.That(GameSession.Stage, Is.EqualTo(before));
            Assert.That(GameSession.Stage, Is.Not.EqualTo(MatchSessionStage.Exiting));
        }

        [Test] public void AuthorityDeclinesOrOffline()
        {
            var authority = new RecordingTurnAuthority { TakesFailures = false };
            Assert.That(MatchSceneAssembly.FailReconstructionOrHandOff(new InvalidOperationException("declined"), Controller(authority)), Is.False);
            Assert.That(authority.Failures.Count, Is.EqualTo(1));
            Assert.That(GameSession.SetupError, Is.EqualTo("Could not restore the saved match: declined"));

            GameSession.SetupError = null;
            Assert.That(MatchSceneAssembly.FailReconstructionOrHandOff(new InvalidOperationException("offline"), Controller(null)), Is.False);
            Assert.That(GameSession.SetupError, Is.EqualTo("Could not restore the saved match: offline"));
        }
    }
}
#endif
