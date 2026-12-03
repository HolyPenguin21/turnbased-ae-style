using System.Collections.Generic;
using Game.Players;

namespace Game.Map
{
    // Every player's PlayerRoot, keyed by their PlayerSetupData — mirrors ArmyRegistry/
    // BuildingRegistry. Needed wherever turn/economy logic (GameTurnController,
    // TurnOrderResolver, AI) has a PlayerSetupData and needs that player's live state
    // (resources, bonus initiative tokens) without a scene reference to their PlayerRoot.
    public static class PlayerRootRegistry
    {
        private static readonly Dictionary<PlayerSetupData, PlayerRoot> ByPlayer = new Dictionary<PlayerSetupData, PlayerRoot>();

        public static void Clear()
        {
            ByPlayer.Clear();
        }

        public static void Register(PlayerSetupData player, PlayerRoot root)
        {
            if (player == null || root == null)
                return;
            ByPlayer[player] = root;
        }

        // Every registered root (the neutral one too). Clear only forgets them: their objects live in the scene, which a
        // reload destroys; the online in-place apply (S12) takes them before the reset and destroys them itself.
        internal static PlayerRoot[] Roots()
        {
            var roots = new List<PlayerRoot>();
            foreach (PlayerRoot root in ByPlayer.Values)
                if (root != null && !roots.Contains(root)) roots.Add(root);
            return roots.ToArray();
        }

        public static PlayerRoot FindFor(PlayerSetupData player)
        {
            if (player == null)
                return null;
            return ByPlayer.TryGetValue(player, out PlayerRoot root) ? root : null;
        }
    }
}
