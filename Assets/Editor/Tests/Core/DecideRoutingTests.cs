#if UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Game.Core;
using Game.Players;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S13a: PlayerDecisionRouter.Decide — one decision, one path for every route.
    public sealed class DecideRoutingTests
    {
        private List<PlayerSetupData> previousPlayers;
        private IDecisionHandoff previousHandoff;

        [SetUp] public void SetUp()
        {
            previousPlayers = GameSession.Players;
            previousHandoff = PlayerDecisionRouter.Handoff;
            PlayerDecisionRouter.Handoff = null;
            LocalSeat.Reset();
        }

        [TearDown] public void TearDown()
        {
            GameSession.Players = previousPlayers;
            PlayerDecisionRouter.Handoff = previousHandoff;
            LocalSeat.Reset();
        }

        private static PlayerSetupData Player(string id, PlayerControl control) =>
            new PlayerSetupData { PlayerId = id, Nickname = id, Control = control };

        private sealed class Run
        {
            public int Presented, AiAsked;
            public readonly List<int> Choices = new List<int>();
            public bool Cancelled;
        }

        private static Run Decide(PlayerSetupData owner, int localChoice, int aiChoice,
            Action<Run> whilePresenting = null, bool returnScreen = true)
        {
            var run = new Run();
            IEnumerator Present(Action<int> done)
            {
                run.Presented++;
                whilePresenting?.Invoke(run);
                done(localChoice);
                yield return null;
            }
            HousekeepingPlannerRuns.Drain(PlayerDecisionRouter.Decide<int>(owner, "test", DecisionKind.AntiAirFire,
                remotePayload: null, presentLocally: Present, aiChoice: () => { run.AiAsked++; return aiChoice; },
                decodeRemote: null, onChoice: run.Choices.Add, cancelled: () => run.Cancelled, returnScreen: returnScreen));
            return run;
        }

        [Test] public void AiUsesPolicy()
        {
            var ai = Player("ai", PlayerControl.Ai);
            GameSession.Players = new List<PlayerSetupData> { ai, Player("h", PlayerControl.LocalHuman) };
            Run run = Decide(ai, localChoice: 1, aiChoice: 2);
            Assert.That(run.Presented, Is.Zero);
            Assert.That(run.Choices, Is.EqualTo(new[] { 2 }));
        }

        [Test] public void ImmediatePresents()
        {
            var human = Player("h", PlayerControl.LocalHuman);
            GameSession.Players = new List<PlayerSetupData> { human, Player("ai", PlayerControl.Ai) };
            Assert.That(PlayerDecisionRouter.Route(human), Is.EqualTo(DecisionRoute.Immediate));
            Run run = Decide(human, localChoice: 1, aiChoice: 2);
            Assert.That(run.Presented, Is.EqualTo(1));
            Assert.That(run.AiAsked, Is.Zero);
            Assert.That(run.Choices, Is.EqualTo(new[] { 1 }));
        }

        [Test] public void CancelledNoChoice()
        {
            var human = Player("h", PlayerControl.LocalHuman);
            GameSession.Players = new List<PlayerSetupData> { human };
            Run run = Decide(human, localChoice: 1, aiChoice: 2, whilePresenting: r => r.Cancelled = true);
            Assert.That(run.Presented, Is.EqualTo(1));
            Assert.That(run.Choices, Is.Empty);
        }

        [Test] public void RemoteFallsBackToAi()
        {
            var remote = Player("r", PlayerControl.RemoteHuman);
            var local = Player("h", PlayerControl.LocalHuman);
            GameSession.Players = new List<PlayerSetupData> { remote, local };
            var handoff = new RecordingDecisionHandoff(local);
            PlayerDecisionRouter.Handoff = handoff;
            Run run = Decide(remote, localChoice: 1, aiChoice: 2);
            Assert.That(run.Presented, Is.Zero);
            Assert.That(handoff.Taken + handoff.Returned, Is.Zero, "a remote owner's screen is never taken here");
            Assert.That(run.Choices, Is.EqualTo(new[] { 2 }));
        }

        [Test] public void HandoffCurtainsToTheOwnerAndBack()
        {
            var a = Player("a", PlayerControl.LocalHuman);
            var b = Player("b", PlayerControl.LocalHuman);
            GameSession.Players = new List<PlayerSetupData> { a, b };
            LocalSeat.Set(a);
            var handoff = new RecordingDecisionHandoff(a);
            PlayerDecisionRouter.Handoff = handoff;

            Run run = Decide(b, localChoice: 1, aiChoice: 2);
            Assert.That(handoff.Taken, Is.EqualTo(1));
            Assert.That(handoff.ReturnedTo, Is.EqualTo(new[] { a }));
            Assert.That(run.Choices, Is.EqualTo(new[] { 1 }));

            handoff.ReturnedTo.Clear();
            run = Decide(b, localChoice: 3, aiChoice: 2, returnScreen: false);
            Assert.That(handoff.ReturnedTo, Is.Empty, "a series of decisions keeps the screen with the owner");
            Assert.That(run.Choices, Is.EqualTo(new[] { 3 }));
        }

        [Test] public void CancelledHandoffNeitherDecidesNorCurtainsBack()
        {
            var a = Player("a", PlayerControl.LocalHuman);
            var b = Player("b", PlayerControl.LocalHuman);
            GameSession.Players = new List<PlayerSetupData> { a, b };
            LocalSeat.Set(a);
            var handoff = new RecordingDecisionHandoff(a);
            PlayerDecisionRouter.Handoff = handoff;

            Run run = Decide(b, localChoice: 1, aiChoice: 2, whilePresenting: r => r.Cancelled = true);
            Assert.That(run.Choices, Is.Empty);
            Assert.That(handoff.ReturnedTo, Is.Empty);

            handoff.CancelOnTake = () => run.Cancelled = true;
            run = new Run();
            bool presented = false;
            HousekeepingPlannerRuns.Drain(PlayerDecisionRouter.Decide<int>(b, "test", DecisionKind.AntiAirFire, null,
                done => { presented = true; done(1); return Empty(); }, () => 2, null, run.Choices.Add, () => run.Cancelled));
            Assert.That(presented, Is.False, "cancelled behind the curtain: nothing is shown");
            Assert.That(run.Choices, Is.Empty);
            Assert.That(handoff.ReturnedTo, Is.Empty);
        }

        private static IEnumerator Empty() { yield break; }
    }

    // A curtain that only records: who took the screen, who got it back. `previous` is the seat it reports.
    internal sealed class RecordingDecisionHandoff : IDecisionHandoff
    {
        private readonly PlayerSetupData previous;
        public int Taken, Returned;
        public readonly List<PlayerSetupData> ReturnedTo = new List<PlayerSetupData>();
        public Action CancelOnTake;
        public RecordingDecisionHandoff(PlayerSetupData previous = null) { this.previous = previous; }
        public IEnumerator HandTo(PlayerSetupData owner, string reason, Action<PlayerSetupData> previousSeat)
        {
            Taken++;
            previousSeat?.Invoke(previous);
            CancelOnTake?.Invoke();
            yield break;
        }
        public IEnumerator ReturnTo(PlayerSetupData player) { Returned++; ReturnedTo.Add(player); yield break; }
    }
}
#endif
