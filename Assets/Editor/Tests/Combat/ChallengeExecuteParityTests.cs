#if UNITY_INCLUDE_TESTS
using System.Linq;
using Game.Combat;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S15a: Execute only routes to the session's own methods. The AI resolution through Execute
    // reaches the same state as the direct calls it replaced, and a refused input changes nothing.
    // The behavior suites (TacticChallenge*, FateDuel*, BattleFastResolve*, Aviation*) stay as they are.
    public sealed class ChallengeExecuteParityTests
    {
        // The pre-S15a ResolveAiDecisions body plus the headless roll/accept, by direct calls.
        private static void ResolveByDirectCalls(BattleChallengeSession s)
        {
            s.Roll();
            while (s.TryBeginDecisionTurn(out bool defenderTurn))
            {
                while (s.ShouldAiSpend(defenderTurn) && s.TrySpend(defenderTurn, out _, out bool hit))
                    if (!AiLuckSpendPolicy.ContinuesAfterReroll(defenderTurn, hit)) break;
                var tactic = s.ChooseAiTactic(defenderTurn);
                if (tactic != null) s.TryPlayTactic(defenderTurn, tactic);
                s.EndDecisionTurn();
            }
            s.TryAccept(out _);
        }

        [Test]
        public void HeadlessThroughExecuteMatchesDirectCalls([Range(1, 30)] int seed)
        {
            var fixture = new ChallengeInputReplayTests.Fixture();
            var direct = fixture.Create(new SeededTokenRoller(seed).Roll);
            ResolveByDirectCalls(direct);
            var routed = fixture.Create(new SeededTokenRoller(seed).Roll);
            var roll = routed.ResolveHeadless();
            Assert.That(routed.Digest(), Is.EqualTo(direct.Digest()));
            Assert.That(roll.AttackerTokens, Is.EqualTo(direct.ToRollResult().AttackerTokens));
            Assert.That(roll.DefenderTokens, Is.EqualTo(direct.ToRollResult().DefenderTokens));
        }

        [Test]
        public void RefusedInputChangesNothingAndIsNotPublished()
        {
            var fixture = new ChallengeInputReplayTests.Fixture();
            var s = fixture.Create(new SeededTokenRoller(5).Roll);
            int published = 0;
            s.InputExecuted += (_, __) => published++;

            void Refused(ChallengeInput input)
            {
                ulong before = s.Digest();
                var r = s.Execute(input);
                Assert.That(r.Accepted, Is.False, input.ToString());
                Assert.That(r.Reason, Is.Not.Null.And.Not.Empty, input.ToString());
                Assert.That(s.Digest(), Is.EqualTo(before), input.ToString());
            }

            Refused(new ChallengeInput(ChallengeInputKind.BeginDecisionTurn));
            Refused(new ChallengeInput(ChallengeInputKind.SpendLuck, true));
            Refused(new ChallengeInput(ChallengeInputKind.EndDecisionTurn, true));
            Refused(new ChallengeInput(ChallengeInputKind.Accept));
            Refused(new ChallengeInput(ChallengeInputKind.PlayTactic, true, fixture.DefenderCard.RuntimeId));
            Assert.That(published, Is.Zero);

            Assert.That(s.Execute(new ChallengeInput(ChallengeInputKind.Roll)).Accepted, Is.True);
            Refused(new ChallengeInput(ChallengeInputKind.Roll));
            Refused(new ChallengeInput(ChallengeInputKind.EndDecisionTurn, true));
            var turn = s.Execute(new ChallengeInput(ChallengeInputKind.BeginDecisionTurn));
            Assert.That(turn.Accepted && turn.DefenderTurn, Is.True, "the defender decides first");
            Refused(new ChallengeInput(ChallengeInputKind.SpendLuck, false));
            Refused(new ChallengeInput(ChallengeInputKind.PlayTactic, false, fixture.AttackerCard.RuntimeId));
            Refused(new ChallengeInput(ChallengeInputKind.PlayTactic, true, fixture.AttackerCard.RuntimeId));
            Refused(new ChallengeInput(ChallengeInputKind.Accept));
            Assert.That(published, Is.EqualTo(2));
        }

        [Test]
        public void PlayTacticByRuntimeIdConsumesThatCard()
        {
            var fixture = new ChallengeInputReplayTests.Fixture();
            var s = fixture.Create(n => Enumerable.Repeat(true, n).ToArray());
            s.Execute(new ChallengeInput(ChallengeInputKind.Roll));
            s.Execute(new ChallengeInput(ChallengeInputKind.BeginDecisionTurn));
            ulong before = s.Digest();
            var r = s.Execute(new ChallengeInput(ChallengeInputKind.PlayTactic, true, fixture.DefenderCard.RuntimeId));
            Assert.That(r.Accepted, Is.True, r.Reason);
            Assert.That(s.Digest(), Is.Not.EqualTo(before));
            Assert.That(s.HasTactic(true), Is.False, "the card left the defender's hand");
        }
    }
}
#endif
