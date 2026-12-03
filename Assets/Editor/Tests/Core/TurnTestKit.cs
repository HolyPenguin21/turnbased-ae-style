#if UNITY_INCLUDE_TESTS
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

        // A settled turn of a two-or-more player match: every player in the order has one completed turn and saw the
        // greeting. order must list every player of GameSession.Players.
        public static GameTurnState TurnState(string[] order, int currentIndex, int round = 2) => new GameTurnState
        {
            Round = round, PlayerOrder = order, CurrentPlayerIndex = currentIndex,
            Completed = System.Array.ConvertAll(order, id => new PlayerTurnCount { PlayerId = id, CompletedTurns = 1 }),
            GreetingsShown = order, PendingMessages = System.Array.Empty<PlayerTurnMessages>(),
        };

        // The unconfigured reward UI keeps the controller from attaching a live profile writer.
        public static GameTurnController BareController(string name)
        {
            var go = new GameObject(name);
            go.AddComponent<Game.UI.CollectionRewardUI>();
            return go.AddComponent<GameTurnController>();
        }
    }
}
#endif
