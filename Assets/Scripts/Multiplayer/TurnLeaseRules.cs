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
            // Elimination is final in the game: nobody eliminated in the start canon lives again in any hand-in.
            if (RevivesEliminated(lease, decoded)) return LeaseRejectReason.StateMismatch;
            if (msg.Final && !FinalAllowed(lease, decoded)) return LeaseRejectReason.StateMismatch;
            return null;
        }

        private static bool RevivesEliminated(LeaseRecord lease, IMatchRestoreSource decoded)
        {
            var before = new HashSet<string>(lease.EliminatedBefore ?? Array.Empty<string>(), StringComparer.Ordinal);
            return decoded.Players.Any(p => before.Contains(p.PlayerId) && !p.IsEliminated);
        }

        // A relaxed hand-in (TurnSubmitted.Final, S11b): the start canon had at least two living participants (nobody
        // eliminated in it lives again — checked for every hand-in), and the hand-in really needs the relaxed check — one
        // or no participant is left, or the holder itself fell at its machine. Who won the host reads from the world.
        private static bool FinalAllowed(LeaseRecord lease, IMatchRestoreSource decoded)
        {
            int eliminatedBefore = lease.EliminatedBefore?.Distinct(StringComparer.Ordinal).Count() ?? 0;
            if (lease.PlayerIds == null || lease.PlayerIds.Length - eliminatedBefore < 2) return false;
            bool holderFell = decoded.Players.Any(p => p.PlayerId == lease.PlayerId && p.IsEliminated);
            return holderFell || decoded.Players.Count(p => !p.IsEliminated) <= 1;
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
