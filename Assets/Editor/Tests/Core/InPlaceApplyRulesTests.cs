#if UNITY_INCLUDE_TESTS
using Game.Multiplayer;
using Game.Setup;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S12: when the open scene may take a snapshot in place. Whatever the reset would cut off in the middle sends the
    // snapshot the reload's way (MatchSnapshotApplier.BlockingReason); a settled turn applies in place.
    public sealed class InPlaceApplyRulesTests
    {
        private static MatchSaveConditions Settled() => new MatchSaveConditions
        {
            HasMatch = true, HumanTurn = true, TurnConfirmed = true,
        };

        [Test]
        public void CannotApplyDuringBattle()
        {
            MatchSaveConditions c = Settled();
            c.Combat = true;
            Assert.That(MatchSnapshotApplier.BlockingReason(c, combatShown: false), Is.Not.Null);
            Assert.That(MatchSnapshotApplier.BlockingReason(Settled(), combatShown: true), Is.Not.Null,
                "the battle screen still shows a fight");
        }

        [Test]
        public void CannotApplyWhileSomethingIsUnderWay()
        {
            MatchSaveConditions moving = Settled(); moving.Moving = true;
            MatchSaveConditions decision = Settled(); decision.BlockingDecision = true;
            MatchSaveConditions card = Settled(); card.CardOperation = true;
            MatchSaveConditions production = Settled(); production.Production = true;
            MatchSaveConditions restoring = Settled(); restoring.Restoring = true;
            foreach (MatchSaveConditions c in new[] { moving, decision, card, production, restoring })
                Assert.That(MatchSnapshotApplier.BlockingReason(c, combatShown: false), Is.Not.Null);
        }

        // The remote player's turn, a turn waiting for its confirmation, a finished match: nothing runs in the scene.
        [Test]
        public void QuietSceneAppliesInPlace()
        {
            Assert.That(MatchSnapshotApplier.BlockingReason(Settled(), combatShown: false), Is.Null);
            Assert.That(MatchSnapshotApplier.BlockingReason(new MatchSaveConditions { HasMatch = true }, false), Is.Null);
            Assert.That(MatchSnapshotApplier.BlockingReason(
                new MatchSaveConditions { HasMatch = true, HumanTurn = true, AwaitingConfirmation = true }, false), Is.Null);
            Assert.That(MatchSnapshotApplier.BlockingReason(new MatchSaveConditions { HasMatch = true, GameOver = true }, false),
                Is.Null);
        }
    }
}
#endif
