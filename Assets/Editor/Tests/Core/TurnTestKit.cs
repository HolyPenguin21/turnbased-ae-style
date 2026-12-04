#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Reflection;
using Game.Core;
using Game.Map;
using Game.Players;
using Game.Turns;
using UnityEngine;

namespace Game.EditorTests
{
    // Shared pieces of the turn-flow tests that run a real GameTurnController without a scene (hotseat, online resume,
    // restore failure, coordinator lifetime).
    internal static class TurnTestKit
    {
        public static PlayerSetupData Human(string id) => new PlayerSetupData { PlayerId = id, Nickname = id, IsHuman = true };
        public static PlayerSetupData Player(string id, PlayerControl control) =>
            new PlayerSetupData { PlayerId = id, Nickname = id, Control = control };

        // A settled turn of a two-or-more player match: every player in the order has one completed turn and saw the
        // greeting. order must list every player of GameSession.Players.
        public static GameTurnState TurnState(string[] order, int currentIndex, int round = 2) => new GameTurnState
        {
            Round = round, PlayerOrder = order, CurrentPlayerIndex = currentIndex,
            Completed = System.Array.ConvertAll(order, id => new PlayerTurnCount { PlayerId = id, CompletedTurns = 1 }),
            GreetingsShown = order, PendingMessages = System.Array.Empty<PlayerTurnMessages>(),
        };

        private const BindingFlags InstanceMethod = BindingFlags.NonPublic | BindingFlags.Instance;

        // The controller's own elimination entry (a destroyed starting citadel) and its end-of-frame finished presentation.
        public static void Eliminate(GameTurnController turns, PlayerSetupData player) =>
            typeof(GameTurnController).GetMethod("EliminatePlayer", InstanceMethod).Invoke(turns, new object[] { player });
        public static void LateUpdate(GameTurnController turns) =>
            typeof(GameTurnController).GetMethod("LateUpdate", InstanceMethod).Invoke(turns, null);

        // The running match's id (GameSession sets it only when a match starts or is restored).
        public static void SetMatchId(string id) => typeof(GameSession)
            .GetField("<MatchId>k__BackingField", BindingFlags.Static | BindingFlags.NonPublic).SetValue(null, id);

        // The unconfigured reward UI keeps the controller from attaching a live profile writer.
        public static GameTurnController BareController(string name)
        {
            var go = new GameObject(name);
            go.AddComponent<Game.UI.CollectionRewardUI>();
            return go.AddComponent<GameTurnController>();
        }
    }

    // The session globals a turn-flow test changes: the players, the match id and result, the finished view and the seat.
    // Save records them and starts clean (no result, the fog on, the seat reset); Restore puts them back.
    internal sealed class TurnFlowGlobals
    {
        private List<PlayerSetupData> players;
        private Game.Campaign.CompletedMatchResult? result;
        private string matchId;
        private bool reveal;

        public static TurnFlowGlobals Save()
        {
            var saved = new TurnFlowGlobals
            {
                players = GameSession.Players, result = GameSession.FinalResult, matchId = GameSession.MatchId,
                reveal = VisionSystem.ShowFinishedMatch,
            };
            SetResult(null);
            VisionSystem.ShowFinishedMatch = false;
            LocalSeat.Reset();
            return saved;
        }

        public void Restore()
        {
            GameSession.Players = players;
            LocalSeat.Reset();
            VisionSystem.CurrentViewer = null;
            SetResult(result);
            TurnTestKit.SetMatchId(matchId);
            VisionSystem.ShowFinishedMatch = reveal;
        }

        private static void SetResult(Game.Campaign.CompletedMatchResult? value) =>
            typeof(GameSession).GetProperty(nameof(GameSession.FinalResult)).SetValue(null, value);
    }
}
#endif
