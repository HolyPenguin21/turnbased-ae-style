using System;
using System.Collections.Generic;
using Game.Core;
using Game.Net;
using Game.Players;

namespace Game.Multiplayer
{
    // This machine's role in the running online match: host or client, which player is local, which network peer
    // drives each human. Lives with the network session, not with the scene: a reload for a canon (S10b) keeps it,
    // GameSession.ClearMatch ends it while EndsWithSession is set. Offline it stays empty (IsOnline == false).
    public static class NetMatchContext
    {
        private static readonly Dictionary<string, NetPeerId> peersByPlayer =
            new Dictionary<string, NetPeerId>(StringComparer.Ordinal);

        public static bool IsOnline { get; private set; }
        public static bool IsHost { get; private set; }
        public static string MatchId { get; private set; }
        public static string LocalPlayerId { get; private set; }

        // Looked up in GameSession.Players each time: a scene reload replaces the player objects.
        public static PlayerSetupData LocalPlayer => FindPlayer(LocalPlayerId);

        // False only while a scene reload for a canon must keep the online match (S10b); End resets it to true.
        public static bool EndsWithSession { get; set; } = true;

        public static NetPeerId PeerOf(PlayerSetupData player) =>
            player?.PlayerId != null && peersByPlayer.TryGetValue(player.PlayerId, out NetPeerId peer) ? peer : NetPeerId.None;

        public static PlayerSetupData PlayerOf(NetPeerId peer)
        {
            if (!peer.IsValid) return null;
            foreach (KeyValuePair<string, NetPeerId> pair in peersByPlayer)
                if (pair.Value == peer) return FindPlayer(pair.Key);
            return null;
        }

        public static void Begin(string matchId, string localPlayerId,
            IReadOnlyDictionary<string, NetPeerId> peersByPlayerId, bool isHost)
        {
            if (string.IsNullOrEmpty(localPlayerId)) throw new ArgumentException("The local player id is required.", nameof(localPlayerId));
            peersByPlayer.Clear();
            if (peersByPlayerId != null)
                foreach (KeyValuePair<string, NetPeerId> pair in peersByPlayerId)
                    if (pair.Key != null) peersByPlayer[pair.Key] = pair.Value;
            MatchId = matchId;
            LocalPlayerId = localPlayerId;
            IsHost = isHost;
            IsOnline = true;
        }

        public static void End()
        {
            peersByPlayer.Clear();
            IsOnline = false;
            IsHost = false;
            MatchId = null;
            LocalPlayerId = null;
            EndsWithSession = true;
        }

        private static PlayerSetupData FindPlayer(string playerId)
        {
            if (playerId == null || GameSession.Players == null) return null;
            foreach (PlayerSetupData p in GameSession.Players)
                if (p != null && string.Equals(p.PlayerId, playerId, StringComparison.Ordinal)) return p;
            return null;
        }
    }
}
