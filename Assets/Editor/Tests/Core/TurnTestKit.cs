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
