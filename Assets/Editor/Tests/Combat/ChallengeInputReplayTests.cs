#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Combat;
using Game.Players;
using Game.Units;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S15a: a challenge is a stream of ChallengeInput; the same stream over the same seed replays
    // to the same state after every step.
    public sealed class ChallengeInputReplayTests
    {
        // The tactical cards are created once and handed to every fixture, so a recorded
        // PlayTactic (by RuntimeId) names the same card in the replaying session's hands.
        internal sealed class Fixture
        {
            public readonly CardData AttackerCard = Card(TacticEffect.AddSuccess);
            public readonly CardData DefenderCard = Card(TacticEffect.SuppressSuccess);

            private static CardData Card(TacticEffect effect) => new CardData(
                new CardDefinition { cardType = CardType.Tactic, tacticEffect = effect, tacticAmount = 1 });

            // Two AI owners (default PlayerControl.Ai), as BattleCommandOwnershipTests.Create builds units.
            public BattleChallengeSession Create(System.Func<int, bool[]> rollTokens) => CreateParts(rollTokens).Session;

            // The session with its units (owners "a" attacker, "b" defender); defenderPool: another challenge (S15b).
            public (BattleChallengeSession Session, UnitData Attacker, UnitData Defender) CreateParts(
                System.Func<int, bool[]> rollTokens, int defenderPool = 3)
            {
                var own = new PlayerSetupData { PlayerId = "a" }; var enemy = new PlayerSetupData { PlayerId = "b" };
                own.Tactics.Add(AttackerCard); enemy.Tactics.Add(DefenderCard);
                var attacker = new UnitData { Owner = own, Attack = 4, Defense = 1, HitPointsCurrent = 2, HitPointsMax = 2 };
                var defender = new UnitData { Owner = enemy, Attack = 2, Defense = 3, HitPointsCurrent = 1, HitPointsMax = 1 };
                return (new BattleChallengeSession(BattleChallengeMode.GroundCombat, attacker, defender, 4, defenderPool, 3, 3,
                    AbilityMagnitudes.Default, rollTokens: rollTokens, tacticsCritical: true), attacker, defender);
            }
        }

        private static List<(ChallengeInput input, ChallengeInputResult result, ulong digest)> Record(
            BattleChallengeSession session)
        {
            var log = new List<(ChallengeInput, ChallengeInputResult, ulong)>();
            session.InputExecuted += (input, result) => log.Add((input, result, session.Digest()));
            session.ResolveHeadless();
            return log;
        }

        [Test]
        public void SameSeedSameDigests()
        {
            var fixture = new Fixture();
            var a = fixture.Create(new SeededTokenRoller(42).Roll);
            var log = Record(a);
            Assert.That(a.IsAccepted, Is.True);
            var kinds = log.Select(e => e.input.Kind).ToList();
            Assert.That(kinds.First(), Is.EqualTo(ChallengeInputKind.Roll));
            Assert.That(kinds.Last(), Is.EqualTo(ChallengeInputKind.Accept));
            Assert.That(log[log.Count - 2].input.Kind, Is.EqualTo(ChallengeInputKind.BeginDecisionTurn));
            Assert.That(log[log.Count - 2].result.Accepted, Is.False, "the refused turn that closes the exchange is published");
            Assert.That(log.Count(e => !e.result.Accepted), Is.EqualTo(1));
            Assert.That(kinds, Does.Contain(ChallengeInputKind.SpendLuck), "the fixture spends Luck");
            Assert.That(kinds, Does.Contain(ChallengeInputKind.PlayTactic), "the fixture plays a tactic");

            var b = fixture.Create(new SeededTokenRoller(42).Roll);
            for (int i = 0; i < log.Count; i++)
            {
                var r = b.Execute(log[i].input);
                Assert.That(r.Accepted, Is.EqualTo(log[i].result.Accepted), $"step {i} {log[i].input}: {r.Reason}");
                Assert.That((r.RerolledIndex, r.RerolledHit, r.DefenderTurn),
                    Is.EqualTo((log[i].result.RerolledIndex, log[i].result.RerolledHit, log[i].result.DefenderTurn)), $"step {i}");
                Assert.That(b.Digest(), Is.EqualTo(log[i].digest), $"step {i} {log[i].input}");
            }
            var ra = a.ToRollResult(); var rb = b.ToRollResult();
            Assert.That(rb.AttackerTokens, Is.EqualTo(ra.AttackerTokens));
            Assert.That(rb.DefenderTokens, Is.EqualTo(ra.DefenderTokens));
            Assert.That((rb.AttackerLuckRemaining, rb.DefenderLuckRemaining, rb.AttackerModifier, rb.DefenderModifier),
                Is.EqualTo((ra.AttackerLuckRemaining, ra.DefenderLuckRemaining, ra.AttackerModifier, ra.DefenderModifier)));
        }

        [Test]
        public void DifferentSeedDiffers()
        {
            var fixture = new Fixture();
            var log = Record(fixture.Create(new SeededTokenRoller(42).Roll));
            var c = fixture.Create(new SeededTokenRoller(43).Roll);
            bool differs = false;
            foreach (var step in log)
            {
                c.Execute(step.input);
                differs |= c.Digest() != step.digest;
            }
            Assert.That(differs, Is.True);
        }

        [Test]
        public void SeededRollerRollsTheRequestedCountAndRepeatsPerSeed()
        {
            var first = new SeededTokenRoller(7); var second = new SeededTokenRoller(7);
            for (int count = 0; count < 6; count++)
                Assert.That(second.Roll(count), Is.EqualTo(first.Roll(count)).And.Length.EqualTo(count));
            Assert.That(new SeededTokenRoller(7).Roll(-1), Is.Empty);
        }
    }
}
#endif
