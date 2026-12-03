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
using static Game.EditorTests.TurnTestKit;

namespace Game.EditorTests
{
    // Hotseat turn flow on a real GameTurnController (engine-bound: runs inside Unity).
    public sealed class HotseatTurnFlowTests
    {
        private const BindingFlags InstanceMethod = BindingFlags.NonPublic | BindingFlags.Instance;
        private TurnFlowGlobals globals;
        private GameObject go;

        [SetUp]
        public void SetUp()
        {
            globals = TurnFlowGlobals.Save();
        }
        [TearDown] public void TearDown()
        {
            if (go != null) UnityEngine.Object.DestroyImmediate(go);
            globals.Restore();
            typeof(GameSession).GetProperty("RewardsEligible").SetValue(null, false);
        }

        private static PlayerSetupData Ai(string id) => new PlayerSetupData { PlayerId = id, Nickname = id };

        private GameTurnController Controller()
        {
            GameTurnController turns = TurnTestKit.BareController("hotseat turn test");
            go = turns.gameObject;
            return turns;
        }

        [Test] public void FirstHumanFallingPublishesNothingAndTheOtherHumansWinIsTheReward()
        {
            var a = Human("a"); var b = Human("b"); var c = Ai("c");
            GameSession.Players = new List<PlayerSetupData> { a, b, c };
            typeof(GameSession).GetProperty("RewardsEligible").SetValue(null, true);
            var turns = Controller();
            var results = new List<ParticipantResult>();
            turns.ParticipantFinished += r => results.Add(r);

            Eliminate(turns, a);
            Assert.That(results, Is.Empty);
            Assert.That(turns.Phase, Is.Not.EqualTo(StrategicTurnPhase.Finished));
            Assert.That(VisionSystem.ShowFinishedMatch, Is.False);

            Eliminate(turns, c);
            Assert.That(turns.IsMatchFinished, Is.True);
            Assert.That(turns.IsPostMatchInspection, Is.False);
            LateUpdate(turns);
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
            Eliminate(turns, a);
            Eliminate(turns, b);
            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(results[0].Player, Is.SameAs(b));
            Assert.That(results[0].Outcome, Is.EqualTo(MatchOutcome.Defeat));
            Eliminate(turns, c);
            LateUpdate(turns);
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
                Eliminate(turns, human);
                LateUpdate(turns);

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
