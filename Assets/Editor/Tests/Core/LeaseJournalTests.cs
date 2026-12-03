#if UNITY_INCLUDE_TESTS
using System;
using Game.Multiplayer;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S11a: the host's journal of leases and submissions.
    public sealed class LeaseJournalTests
    {
        private static LeaseRecord Lease(string id) => new LeaseRecord { LeaseId = id, PlayerId = "b" };

        [Test] public void DuplicateSubmissionSameAnswer()
        {
            var journal = new LeaseJournal();
            var answer = new TurnAccepted { LeaseId = "L1", SubmissionId = "s1", AcceptedCanonSeq = 4 };
            Assert.That(journal.TryGetSubmission("L1", "s1", out _, out _), Is.False);
            journal.SetSubmission("L1", "s1", SubmissionState.Accepted, answer);
            Assert.That(journal.TryGetSubmission("L1", "s1", out SubmissionState state, out INetMessage got), Is.True);
            Assert.That(state, Is.EqualTo(SubmissionState.Accepted));
            Assert.That(got, Is.SameAs(answer));
            Assert.That(journal.TryGetSubmission("L1", "s2", out _, out _), Is.False, "another submission id");
        }

        [Test] public void CloseEndsOnlyTheActiveLeaseAndKeepsTheRecords()
        {
            var journal = new LeaseJournal();
            LeaseRecord first = journal.Grant(Lease("L1"));
            journal.SetSubmission("L1", "s1", SubmissionState.Completed, new TurnAccepted { LeaseId = "L1", SubmissionId = "s1" });
            LeaseRecord second = journal.Grant(Lease("L2"));
            journal.Close(first.LeaseId);
            Assert.That(journal.Active, Is.SameAs(second), "closing an older lease leaves the active one");
            journal.Close("L2");
            Assert.That(journal.Active, Is.Null);
            Assert.That(journal.TryGetSubmission("L1", "s1", out SubmissionState state, out _), Is.True, "records outlive their lease");
            Assert.That(state, Is.EqualTo(SubmissionState.Completed));
            Assert.That(journal.HasSubmission("L1"), Is.True);
            Assert.That(journal.HasSubmission("L2"), Is.False);
        }

        [Test] public void GrantNeedsIdAndPlayer()
        {
            var journal = new LeaseJournal();
            Assert.Throws<ArgumentException>(() => journal.Grant(new LeaseRecord { PlayerId = "b" }));
            Assert.Throws<ArgumentException>(() => journal.Grant(new LeaseRecord { LeaseId = "L1" }));
            Assert.That(journal.Active, Is.Null);
        }
    }
}
#endif
