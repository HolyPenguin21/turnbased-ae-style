#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Reflection;
using Game.Core;
using Game.Map;
using Game.Players;
using Game.Progression;
using Game.Turns;
using Game.UI;
using NUnit.Framework;
using UnityEngine;

namespace Game.EditorTests
{
    // Hotseat turn flow on a real GameTurnController (engine-bound: runs inside Unity).
    public sealed class HotseatTurnFlowTests
    {
        private const BindingFlags InstanceMethod = BindingFlags.NonPublic | BindingFlags.Instance;
        private List<PlayerSetupData> previousPlayers;
        private Game.Campaign.CompletedMatchResult? previousResult;
        private bool previousReveal;
        private GameObject go;

        [SetUp]
        public void SetUp()
        {
            previousPlayers = GameSession.Players;
            previousResult = GameSession.FinalResult;
            previousReveal = VisionSystem.ShowFinishedMatch;
            typeof(GameSession).GetProperty(nameof(GameSession.FinalResult)).SetValue(null, null);
            VisionSystem.ShowFinishedMatch = false;
            LocalSeat.Reset();
        }
        [TearDown] public void TearDown()
        {
            if (go != null) UnityEngine.Object.DestroyImmediate(go);
            GameSession.Players = previousPlayers; LocalSeat.Reset(); VisionSystem.CurrentViewer = null;
            typeof(GameSession).GetProperty("RewardsEligible").SetValue(null, false);
            typeof(GameSession).GetProperty(nameof(GameSession.FinalResult)).SetValue(null, previousResult);
            VisionSystem.ShowFinishedMatch = previousReveal;
        }

        private static PlayerSetupData Human(string id) => new PlayerSetupData { PlayerId = id, Nickname = id, IsHuman = true };
        private static PlayerSetupData Ai(string id) => new PlayerSetupData { PlayerId = id, Nickname = id };

        private GameTurnController Controller()
        {
            go = new GameObject("hotseat turn test");
            // Unconfigured reward UI: the controller does not attach a live profile writer.
            go.AddComponent<Game.UI.CollectionRewardUI>();
            return go.AddComponent<GameTurnController>();
        }

        [Test] public void FirstHumanFallingPublishesNothingAndTheOtherHumansWinIsTheReward()
        {
            var a = Human("a"); var b = Human("b"); var c = Ai("c");
            GameSession.Players = new List<PlayerSetupData> { a, b, c };
            typeof(GameSession).GetProperty("RewardsEligible").SetValue(null, true);
            var turns = Controller();
            var results = new List<ParticipantResult>();
            turns.ParticipantFinished += r => results.Add(r);
            var eliminate = typeof(GameTurnController).GetMethod("EliminatePlayer", BindingFlags.NonPublic | BindingFlags.Instance);

            eliminate.Invoke(turns, new object[] { a });
            Assert.That(results, Is.Empty);
            Assert.That(turns.Phase, Is.Not.EqualTo(StrategicTurnPhase.Finished));
            Assert.That(VisionSystem.ShowFinishedMatch, Is.False);

            eliminate.Invoke(turns, new object[] { c });
            Assert.That(turns.IsMatchFinished, Is.True);
            Assert.That(turns.IsPostMatchInspection, Is.False);
            typeof(GameTurnController).GetMethod("LateUpdate", InstanceMethod).Invoke(turns, null);
            Assert.That(turns.IsPostMatchInspection, Is.True);
            Assert.That(turns.CanInspectMapReadOnly, Is.True);
            Assert.That(turns.CurrentPlayer, Is.Null);
            Assert.That(turns.CanSaveMatch(out _), Is.False);
            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(results[0].Player, Is.SameAs(b));
            Assert.That(results[0].Outcome, Is.EqualTo(MatchOutcome.Victory));
        }

        [Test] public void LastHumanFallingIsTheOnlyDefeat()
        {
            var a = Human("a"); var b = Human("b"); var c = Ai("c"); var d = Ai("d");
            GameSession.Players = new List<PlayerSetupData> { a, b, c, d };
            typeof(GameSession).GetProperty("RewardsEligible").SetValue(null, true);
            var turns = Controller();
            var results = new List<ParticipantResult>();
            turns.ParticipantFinished += r => results.Add(r);
            var eliminate = typeof(GameTurnController).GetMethod("EliminatePlayer", BindingFlags.NonPublic | BindingFlags.Instance);
            eliminate.Invoke(turns, new object[] { a });
            eliminate.Invoke(turns, new object[] { b });
            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(results[0].Player, Is.SameAs(b));
            Assert.That(results[0].Outcome, Is.EqualTo(MatchOutcome.Defeat));
            eliminate.Invoke(turns, new object[] { c });
            typeof(GameTurnController).GetMethod("LateUpdate", InstanceMethod).Invoke(turns, null);
            Assert.That(turns.IsPostMatchInspection, Is.True);
            Assert.That(results.Count, Is.EqualTo(1), "An AI winning after the defeat publishes nothing more.");
        }

        [Test]
        public void FinishWaitsForOpenOverlayAndRestoresMenuWhenTheOverlayCloses()
        {
            var human = Human("human");
            var ai = Ai("ai");
            GameSession.Players = new List<PlayerSetupData> { human, ai };
            var turns = Controller();

            var popupObject = new GameObject("result popup");
            popupObject.transform.SetParent(go.transform);
            var popup = popupObject.AddComponent<PopupPanelUI>();
            var resultPanel = new GameObject("result panel");
            resultPanel.transform.SetParent(popupObject.transform);
            resultPanel.SetActive(false);
            typeof(PopupPanelUI).GetField("panelRoot", InstanceMethod).SetValue(popup, resultPanel);
            typeof(GameTurnController).GetField("popupPanel", InstanceMethod).SetValue(turns, popup);

            var menuObject = new GameObject("game menu");
            menuObject.transform.SetParent(go.transform);
            menuObject.SetActive(false);
            var menu = menuObject.AddComponent<GameMenuPanelUI>();
            var gearObject = new GameObject("gear button", typeof(RectTransform), typeof(UnityEngine.UI.Button));
            gearObject.transform.SetParent(menuObject.transform);
            var gear = gearObject.GetComponent<UnityEngine.UI.Button>();
            typeof(GameMenuPanelUI).GetField("gearButton", InstanceMethod).SetValue(menu, gear);
            menuObject.SetActive(true);
            typeof(GameMenuPanelUI).GetField("turnController", InstanceMethod).SetValue(menu, turns);

            var overlay = go.GetComponent<CollectionRewardUI>();
            UIFocusUtility.SetOverlay(overlay, true);
            try
            {
                typeof(GameTurnController).GetMethod("EliminatePlayer", InstanceMethod).Invoke(turns, new object[] { human });
                typeof(GameTurnController).GetMethod("LateUpdate", InstanceMethod).Invoke(turns, null);

                Assert.That(turns.IsPostMatchInspection, Is.True);
                Assert.That(popup.IsShowing, Is.False);
                Assert.That(UIFocusUtility.IsTop(overlay), Is.True);
                Assert.That(gear.interactable, Is.False);
            }
            finally
            {
                UIFocusUtility.SetOverlay(overlay, false);
            }

            Assert.That(popup.IsShowing, Is.True);
            Assert.That(UIFocusUtility.IsTop(popup), Is.True);
            popup.Hide();
            Assert.That(gear.interactable, Is.True);
        }

        [Test] public void HotseatResumeSeatsTheSavedSecondHumanAndRendersTheirFog()
        {
            var a = Human("a"); var b = Human("b"); var c = Ai("c");
            GameSession.Players = new List<PlayerSetupData> { a, b, c };
            var turns = Controller();
            var state = new GameTurnState { Round = 3, PlayerOrder = new[] { "a", "c", "b" }, CurrentPlayerIndex = 2,
                Completed = new[] { new PlayerTurnCount { PlayerId = "a", CompletedTurns = 3 },
                    new PlayerTurnCount { PlayerId = "b", CompletedTurns = 2 }, new PlayerTurnCount { PlayerId = "c", CompletedTurns = 3 } },
                GreetingsShown = new[] { "a", "b" }, PendingMessages = Array.Empty<PlayerTurnMessages>() };
            turns.ResumeGame(state);
            Assert.That(turns.CurrentPlayer, Is.SameAs(b));
            // No popup panel in this scene: the curtain degrades to an immediate seat.
            Assert.That(LocalSeat.Current, Is.SameAs(b));
            Assert.That(VisionSystem.CurrentViewer, Is.SameAs(b));
            Assert.That(turns.TurnConfirmed, Is.True);
        }
    }
}
#endif
