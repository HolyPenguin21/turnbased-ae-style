using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using Game.Setup;

namespace Game.Multiplayer
{
    // The host's checks of a handed-in turn (Protocol.md §3.4 "Завершение аренды" п. 2), on a snapshot that already passed
    // MatchSnapshotService.TryAccept (the envelope's match, structure and checksum; the decoded current player equals its
    // perspective). Pure: no scene, no session.
    public static class TurnLeaseRules
    {
        // null: accept. decodedLayoutHash: OnlineSetupAuthority.LayoutHash of decoded.Map.
        public static LeaseRejectReason? Validate(LeaseRecord lease, TurnSubmitted msg, NetPeerId sender,
            NetPeerId leaseHolderPeer, IMatchRestoreSource decoded, byte[] decodedLayoutHash)
        {
            if (lease == null || msg == null || msg.LeaseId != lease.LeaseId) return LeaseRejectReason.WrongLease;
            if (!sender.IsValid || sender != leaseHolderPeer) return LeaseRejectReason.WrongSender;
            if (msg.BaseCanonSeq != lease.BaseCanonSeq) return LeaseRejectReason.WrongBase;
            if (msg.Envelope.Phase != SnapshotPhaseByte.Settled) return LeaseRejectReason.WrongPhase;
            if (msg.Envelope.PerspectivePlayerId != lease.PlayerId) return LeaseRejectReason.WrongPerspective;
            if (decoded == null || decoded.Turn == null || decoded.Players == null
                || msg.Envelope.MatchId != NetMatchContext.MatchId || decoded.MatchId != NetMatchContext.MatchId
                || !SameIds(decoded.Players.Select(p => p?.PlayerId), lease.PlayerIds)
                || decoded.Turn.Round != lease.Round
                || !(decoded.Turn.PlayerOrder ?? Array.Empty<string>()).SequenceEqual(lease.PlayerOrder ?? Array.Empty<string>())
                || decoded.Turn.CurrentPlayerIndex != lease.CurrentPlayerIndex
                || decodedLayoutHash == null || lease.LayoutHash == null || !decodedLayoutHash.SequenceEqual(lease.LayoutHash))
                return LeaseRejectReason.StateMismatch;
            return null;
        }

        private static bool SameIds(IEnumerable<string> ids, IReadOnlyCollection<string> expected)
        {
            if (expected == null) return false;
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in ids)
                if (id == null || !set.Add(id)) return false;
            return set.SetEquals(expected);
        }
    }
}
