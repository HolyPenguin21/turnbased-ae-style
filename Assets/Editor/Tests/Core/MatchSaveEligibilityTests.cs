#if UNITY_INCLUDE_TESTS
using Game.Setup;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S10a: the snapshot phase selects the turn-state rule; every other refusal holds in both phases.
    public sealed class MatchSaveEligibilityTests
    {
        private static MatchSaveConditions TurnStart() =>
            new MatchSaveConditions { HasMatch = true, HumanTurn = true, TurnConfirmed = false, AwaitingConfirmation = true };

        [Test]
        public void AwaitingPhaseAllowedBeforeConfirm()
        {
            var s = TurnStart();
            Assert.That(MatchSaveEligibility.UnavailableReason(s, SnapshotPhase.Settled), Is.Not.Null);
            Assert.That(MatchSaveEligibility.UnavailableReason(s, SnapshotPhase.AwaitingConfirmation), Is.Null);
        }

        [Test]
        public void AwaitingPhaseBlockedInCombat()
        {
            var s = TurnStart();
            s.Combat = true;
            Assert.That(MatchSaveEligibility.UnavailableReason(s, SnapshotPhase.Settled), Is.Not.Null);
            Assert.That(MatchSaveEligibility.UnavailableReason(s, SnapshotPhase.AwaitingConfirmation), Is.Not.Null);
        }

        // The "Your turn" popup is a pending MatchDecision: a turn-start snapshot is taken before it is shown (S10b).
        [Test]
        public void PopupDecisionBlocks()
        {
            var s = TurnStart();
            s.BlockingDecision = true;
            Assert.That(MatchSaveEligibility.UnavailableReason(s, SnapshotPhase.AwaitingConfirmation), Is.Not.Null);
        }

        [Test]
        public void SettledTurnIsNotATurnStart()
        {
            var settled = new MatchSaveConditions { HasMatch = true, HumanTurn = true, TurnConfirmed = true };
            Assert.That(MatchSaveEligibility.UnavailableReason(settled), Is.Null);
            Assert.That(MatchSaveEligibility.UnavailableReason(settled, SnapshotPhase.AwaitingConfirmation), Is.Not.Null);
        }
    }
}
#endif
