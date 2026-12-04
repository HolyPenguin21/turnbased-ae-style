using System;
using System.Collections.Generic;
using Game.Core;
using Game.Net;
using Game.Players;
using Game.Turns;

namespace Game.Multiplayer
{
    // This machine's role in the running online match: host or client, which player is local, which network peer
    // drives each human, and the match's turn coordinator. Lives with the network session, not with the scene: applying a
    // canon (in place or by reload, S12) keeps it, GameSession.ClearMatch ends it while EndsWithSession is set. Offline it stays empty.
    public static class NetMatchContext
    {
        private static readonly Dictionary<string, NetPeerId> peersByPlayer =
            new Dictionary<string, NetPeerId>(StringComparer.Ordinal);

        public static bool IsOnline { get; private set; }
        public static bool IsHost { get; private set; }
        public static string MatchId { get; private set; }
        public static string LocalPlayerId { get; private set; }

        // Looked up in GameSession.Players each time: every restore of a snapshot replaces the player objects.
        public static PlayerSetupData LocalPlayer => FindPlayer(LocalPlayerId);

        // False only while an applied canon must keep the online match (S10b; in place or by reload, S12); End resets it to true.
        public static bool EndsWithSession { get; set; } = true;

        // The one turn coordinator of the online match (S10b): OnlineMatchLauncher creates it before the Game scene
        // (UseTurnCoordinator), End disposes it. Applying canons keeps it.
        public static OnlineTurnCoordinator TurnCoordinator { get; private set; }

        // The match's coordinator becomes its turn authority and its decision channel too: the one place they are set
        // (End clears them).
        public static void UseTurnCoordinator(OnlineTurnCoordinator coordinator)
        {
            if (coordinator == null) throw new ArgumentNullException(nameof(coordinator));
            TurnCoordinator = coordinator;
            TurnAuthoritySlot.Set(coordinator);
            PlayerDecisionRouter.Remote = coordinator.Decisions;
        }

        public static NetPeerId PeerOf(PlayerSetupData player) => PeerOf(player?.PlayerId);

        // By id: the connection does not depend on the player objects a restore replaces.
        public static NetPeerId PeerOf(string playerId) =>
            playerId != null && peersByPlayer.TryGetValue(playerId, out NetPeerId peer) ? peer : NetPeerId.None;

        public static PlayerSetupData PlayerOf(NetPeerId peer) => FindPlayer(PlayerIdOf(peer));

        // The player a connection drives, by id only (no player object of the world needed).
        public static string PlayerIdOf(NetPeerId peer)
        {
            if (!peer.IsValid) return null;
            foreach (KeyValuePair<string, NetPeerId> pair in peersByPlayer)
                if (pair.Value == peer) return pair.Key;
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
            OnlineTurnCoordinator coordinator = TurnCoordinator;
            TurnCoordinator = null;
            try { coordinator?.Dispose(); }
            finally
            {
                TurnAuthoritySlot.Clear();
                PlayerDecisionRouter.Remote = null;
                MatchSnapshotService.ResetSession();
                peersByPlayer.Clear();
                IsOnline = false;
                IsHost = false;
                MatchId = null;
                LocalPlayerId = null;
                EndsWithSession = true;
            }
        }

        // A player of the current session's world by id (every restore of a snapshot replaces the player objects).
        internal static PlayerSetupData FindPlayer(string playerId)
        {
            if (playerId == null || GameSession.Players == null) return null;
            foreach (PlayerSetupData p in GameSession.Players)
                if (p != null && string.Equals(p.PlayerId, playerId, StringComparison.Ordinal)) return p;
            return null;
        }
    }
}
