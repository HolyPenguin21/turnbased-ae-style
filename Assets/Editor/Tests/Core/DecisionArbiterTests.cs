#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Game.Multiplayer;
using Game.Net;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S13b: the host's arbiter closes every decision once; late answers, cancels after the close and foreign answers do
    // nothing; the context check compares the lease under a lease and the phase outside it.
    public sealed class DecisionArbiterTests
    {
        private static readonly NetPeerId Requester = new NetPeerId(2);
        private static readonly NetPeerId Owner = new NetPeerId(3);

        private long now;
        private DecisionContextCheck host;
        private DecisionArbiter arbiter;
        private readonly List<DecisionClosed> closed = new List<DecisionClosed>();
        private readonly List<DecisionRequest> opened = new List<DecisionRequest>();

        [SetUp] public void SetUp()
        {
            now = 1000;
            host = new DecisionContextCheck { Round = 3, HostPhase = StrategicTurnPhase.ExternalTurn, ActiveLeaseId = "lease" };
            closed.Clear();
            opened.Clear();
            arbiter = new DecisionArbiter(() => now, () => host, id => id == "owner" ? Owner : NetPeerId.None);
            arbiter.Closed += (m, requester, owner) =>
            {
                Assert.That(requester, Is.EqualTo(Requester));
                Assert.That(owner, Is.EqualTo(Owner));
                closed.Add(m);
            };
            arbiter.Opened += (r, requester, owner) => opened.Add(r);
        }

        private static DecisionRequest Request(string id, string leaseId = "lease", StrategicTurnPhase phase = StrategicTurnPhase.Ready,
            int round = 3) => new DecisionRequest
        {
            DecisionId = id, OwnerPlayerId = "owner", Kind = DecisionKind.AntiAirFire, Payload = new byte[] { 1 },
            Context = new DecisionContextDto { Round = round, Phase = (byte)phase, LeaseId = leaseId },
        };

        [Test] public void LateAnswerIgnored()
        {
            arbiter.Open(Request("d"), Requester);
            Assert.That(opened.Count, Is.EqualTo(1));
            Assert.That(opened[0].DeadlineUtcMs, Is.EqualTo(now + DecisionArbiter.TimeoutMs), "the host's deadline goes to the owner");
            arbiter.Tick(now + DecisionArbiter.TimeoutMs);
            Assert.That(closed, Is.Empty, "not past the deadline yet");
            arbiter.Tick(now + DecisionArbiter.TimeoutMs + 1);
            Assert.That(closed.Count, Is.EqualTo(1));
            Assert.That(closed[0].Outcome, Is.EqualTo(DecisionOutcome.TimedOut));
            Assert.That(closed[0].ChoicePayload, Is.Null);

            arbiter.OnResponse(new DecisionResponse { DecisionId = "d", ChoicePayload = new byte[] { 1 } }, Owner);
            arbiter.Tick(now + 10 * DecisionArbiter.TimeoutMs);
            Assert.That(closed.Count, Is.EqualTo(1), "a late answer and a second timeout close nothing");
            Assert.That(arbiter.StateOf("d"), Is.EqualTo(DecisionState.TimedOut));
        }

        [Test] public void RequesterRepeatGetsTheSameCloseOthersNothing()
        {
            var again = new List<(DecisionClosed, NetPeerId)>();
            arbiter.ClosedAgain += (m, requester) => again.Add((m, requester));
            arbiter.Open(Request("d"), Requester);
            arbiter.Open(Request("d"), Requester);
            Assert.That(opened.Count, Is.EqualTo(1), "never opened twice");
            Assert.That(again, Is.Empty, "still open: the owner answers it");

            arbiter.OnResponse(new DecisionResponse { DecisionId = "d", ChoicePayload = new byte[] { 1 } }, Owner);
            arbiter.Open(Request("d"), Owner);
            Assert.That(again, Is.Empty, "not the requester's");
            arbiter.Open(Request("d"), Requester);
            Assert.That(again.Count, Is.EqualTo(1));
            Assert.That(again[0].Item1, Is.SameAs(closed.Single()), "the close it missed, unchanged");
            Assert.That(again[0].Item2, Is.EqualTo(Requester));
            Assert.That(closed.Count, Is.EqualTo(1));
            Assert.That(arbiter.StateOf("d"), Is.EqualTo(DecisionState.Answered));
        }

        [Test] public void CancelAfterAnswerIgnored()
        {
            arbiter.Open(Request("d"), Requester);
            arbiter.OnResponse(new DecisionResponse { DecisionId = "d", ChoicePayload = new byte[] { 1 } }, Owner);
            arbiter.OnCancelled("d", Requester);
            Assert.That(closed.Count, Is.EqualTo(1));
            Assert.That(closed[0].Outcome, Is.EqualTo(DecisionOutcome.Answered));
            Assert.That(closed[0].ChoicePayload, Is.EqualTo(new byte[] { 1 }));
            Assert.That(arbiter.StateOf("d"), Is.EqualTo(DecisionState.Answered));
        }

        [Test] public void LeaseDecisionIgnoresHostPhase()
        {
            host.HostPhase = StrategicTurnPhase.ExternalTurn;   // the holder plays; the requester is in Ready
            arbiter.Open(Request("d", "lease", StrategicTurnPhase.Ready), Requester);
            Assert.That(closed, Is.Empty);
            Assert.That(arbiter.StateOf("d"), Is.EqualTo(DecisionState.Open));
            Assert.That(opened.Count, Is.EqualTo(1));

            arbiter.Open(Request("old", "previous lease", StrategicTurnPhase.Ready), Requester);
            Assert.That(closed.Count, Is.EqualTo(1));
            Assert.That(closed[0].Outcome, Is.EqualTo(DecisionOutcome.Cancelled), "another lease is stale");
            arbiter.Open(Request("past", "lease", StrategicTurnPhase.Ready, round: 2), Requester);
            Assert.That(arbiter.StateOf("past"), Is.EqualTo(DecisionState.Cancelled), "another round is stale");
        }

        [Test] public void InitiativeOutsideAwaitingOrderCancelled()
        {
            host.HostPhase = StrategicTurnPhase.Ready;
            arbiter.Open(Request("d", null, StrategicTurnPhase.AwaitingOrder), Requester);
            Assert.That(closed.Count, Is.EqualTo(1));
            Assert.That(closed[0].Outcome, Is.EqualTo(DecisionOutcome.Cancelled));
            Assert.That(opened, Is.Empty, "a stale request never reaches the owner");

            host.HostPhase = StrategicTurnPhase.AwaitingOrder;
            arbiter.Open(Request("now", null, StrategicTurnPhase.AwaitingOrder), Requester);
            Assert.That(arbiter.StateOf("now"), Is.EqualTo(DecisionState.Open));
        }

        [Test] public void WrongResponderIgnored()
        {
            arbiter.Open(Request("d"), Requester);
            arbiter.OnResponse(new DecisionResponse { DecisionId = "d", ChoicePayload = new byte[] { 1 } }, Requester);
            arbiter.OnResponse(new DecisionResponse { DecisionId = "d", ChoicePayload = new byte[] { 1 } }, new NetPeerId(9));
            arbiter.OnCancelled("d", Owner);
            Assert.That(closed, Is.Empty);
            Assert.That(arbiter.StateOf("d"), Is.EqualTo(DecisionState.Open));
        }

        [Test] public void CloseAllForClosesOnlyThatOwnersOpenDecisions()
        {
            arbiter.Open(Request("a"), Requester);
            arbiter.Open(Request("b"), Requester);
            arbiter.OnResponse(new DecisionResponse { DecisionId = "a", ChoicePayload = new byte[] { 0 } }, Owner);
            arbiter.CloseAllFor("owner", DecisionOutcome.OwnerReplacedByAi);
            arbiter.CloseAllFor("someone else", DecisionOutcome.TimedOut);
            Assert.That(closed.Count, Is.EqualTo(2));
            Assert.That(arbiter.StateOf("a"), Is.EqualTo(DecisionState.Answered));
            Assert.That(arbiter.StateOf("b"), Is.EqualTo(DecisionState.OwnerReplacedByAi));
        }
    }
}
#endif
