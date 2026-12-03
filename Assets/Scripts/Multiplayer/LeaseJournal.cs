using System;
using System.Collections.Generic;
using Game.Net;

namespace Game.Multiplayer
{
    // The state of one submission in the host's journal (Protocol.md §3.4 "Завершение аренды": Applying → Accepted → Completed,
    // or Rejected).
    public enum SubmissionState { Applying, Accepted, Completed, Rejected }

    // One turn lease the host granted (S11a). The turn data is the start canon's own (decoded from StartCanon), so a
    // submission is checked against exactly what the holder was given. Only ids: player objects are new after a restore.
    public sealed class LeaseRecord
    {
        public string LeaseId, PlayerId;
        public long BaseCanonSeq;
        public MatchSnapshotEnvelope StartCanon;
        public int Round, CurrentPlayerIndex;
        public string[] PlayerOrder;
        public byte[] LayoutHash;
        public string[] EliminatedBefore;   // eliminated in the start canon (S11b concludes only the new ones)
        public string[] PlayerIds;          // the start canon's roster (a submission must keep the same set)

        // The same turn on a newer copy of the start canon (a regrant): a new id and base, everything else kept.
        internal LeaseRecord Regranted(string leaseId, MatchSnapshotEnvelope startCanon) => new LeaseRecord
        {
            LeaseId = leaseId, PlayerId = PlayerId, BaseCanonSeq = startCanon.CanonSeq, StartCanon = startCanon,
            Round = Round, CurrentPlayerIndex = CurrentPlayerIndex, PlayerOrder = PlayerOrder, LayoutHash = LayoutHash,
            EliminatedBefore = EliminatedBefore, PlayerIds = PlayerIds,
        };
    }

    // The host's leases and submissions (S11a). One lease is active at a time. Submission records stay until the match
    // ends: a repeat of a TurnSubmitted after its lease closed (a lost answer, a return) gets the same answer again,
    // also after the final turn (S11b).
    public sealed class LeaseJournal
    {
        private sealed class Entry
        {
            public SubmissionState State;
            public INetMessage Answer;
        }

        private readonly Dictionary<(string LeaseId, string SubmissionId), Entry> submissions =
            new Dictionary<(string, string), Entry>();

        public LeaseRecord Active { get; private set; }

        public LeaseRecord Grant(LeaseRecord r)
        {
            if (r == null || string.IsNullOrEmpty(r.LeaseId) || string.IsNullOrEmpty(r.PlayerId))
                throw new ArgumentException("A lease needs its id and player.", nameof(r));
            Active = r;
            return r;
        }

        public bool TryGetSubmission(string leaseId, string submissionId, out SubmissionState state, out INetMessage answer)
        {
            if (leaseId != null && submissionId != null && submissions.TryGetValue((leaseId, submissionId), out Entry entry))
            {
                state = entry.State;
                answer = entry.Answer;
                return true;
            }
            state = default;
            answer = null;
            return false;
        }

        public void SetSubmission(string leaseId, string submissionId, SubmissionState state, INetMessage answer)
        {
            if (leaseId == null || submissionId == null) throw new ArgumentNullException(leaseId == null ? nameof(leaseId) : nameof(submissionId));
            submissions[(leaseId, submissionId)] = new Entry { State = state, Answer = answer };
        }

        // The lease already has a submission (it is being applied: a rejected one ends its lease at once, an accepted one
        // closes it).
        internal bool HasSubmission(string leaseId)
        {
            foreach ((string LeaseId, string SubmissionId) key in submissions.Keys)
                if (key.LeaseId == leaseId) return true;
            return false;
        }

        // Ends only the active lease, and only if it is this one; the submission records stay.
        public void Close(string leaseId)
        {
            if (Active != null && Active.LeaseId == leaseId) Active = null;
        }
    }
}
