using System.Collections.Generic;
using Game.Players;

namespace Game.Multiplayer
{
    // Online roles from the roster: the local player's human is LocalHuman, every other human RemoteHuman.
    // AI players are left as they are.
    public static class OnlineControlMapper
    {
        public static void Apply(IEnumerable<PlayerSetupData> players, string localPlayerId)
        {
            if (players == null) return;
            foreach (PlayerSetupData p in players)
                if (p != null && p.IsHuman)
                    p.Control = p.PlayerId == localPlayerId ? PlayerControl.LocalHuman : PlayerControl.RemoteHuman;
        }
    }
}
