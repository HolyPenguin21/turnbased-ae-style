#if UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Game.Core;
using Game.Players;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S13b: PlayerDecisionRouter.Decide's Remote route asks the channel and acts only on the host's close.
    public sealed class DecideRemoteTests
    {
        private List<PlayerSetupData> previousPlayers;
        private IDecisionHandoff previousHandoff;
        private IRemoteDecisionChannel previousRemote;
        private ITurnAuthority previousAuthority;

        [SetUp] public void SetUp()
        {
            previousPlayers = GameSession.Players;
            previousHandoff = PlayerDecisionRouter.Handoff;
            previousRemote = PlayerDecisionRouter.Remote;
            previousAuthority = TurnAuthoritySlot.Current;
            PlayerDecisionRouter.Handoff = null;
            LocalSeat.Reset();
        }

        [TearDown] public void TearDown()
        {
            GameSession.Players = previousPlayers;
            PlayerDecisionRouter.Handoff = previousHandoff;
            PlayerDecisionRouter.Remote = previousRemote;
            if (previousAuthority != null) TurnAuthoritySlot.Set(previousAuthority); else TurnAuthoritySlot.Clear();
            LocalSeat.Reset();
        }

        // Answers every request with the outcome it is told, after one step.
        private sealed class FakeChannel : IRemoteDecisionChannel
        {
            public bool IsAvailable { get; set; } = true;
            public RemoteDecisionOutcome Outcome;
            public byte[] Answer;
            public readonly List<(DecisionKind kind, PlayerSetupData owner, DecisionContext context, byte[] payload)> Requests =
                new List<(DecisionKind, PlayerSetupData, DecisionContext, byte[])>();

            public IEnumerator Request(DecisionKind kind, PlayerSetupData owner, DecisionContext context, byte[] payload,
                float timeoutSeconds, Action<RemoteDecisionOutcome, byte[]> closed, Func<bool> cancelled)
            {
                Requests.Add((kind, owner, context, payload));
                yield return null;
                closed(Outcome, Outcome == RemoteDecisionOutcome.Answered ? Answer : null);
            }
        }

        private static PlayerSetupData Player(string id, PlayerControl control) =>
            new PlayerSetupData { PlayerId = id, Nickname = id, Control = control };

        private sealed class Run
        {
            public int Presented, AiAsked;
            public readonly List<int> Choices = new List<int>();
        }

        private static Run Decide(PlayerSetupData owner, Func<byte[]> payload = null)
        {
            var run = new Run();
            IEnumerator Present(Action<int> done) { run.Presented++; done(1); yield break; }
            TestRoutines.Drain(PlayerDecisionRouter.Decide<int>(owner, "test", DecisionKind.AntiAirFire,
                remotePayload: payload ?? (() => new byte[] { 7 }), presentLocally: Present,
                aiChoice: () => { run.AiAsked++; return 2; }, decodeRemote: b => b[0],
                onChoice: run.Choices.Add, cancelled: () => false));
            return run;
        }

        [Test] public void OutcomesMapped()
        {
            var remote = Player("r", PlayerControl.RemoteHuman);
            GameSession.Players = new List<PlayerSetupData> { remote, Player("h", PlayerControl.LocalHuman) };
            var channel = new FakeChannel { Outcome = RemoteDecisionOutcome.Answered, Answer = new byte[] { 5 } };
            PlayerDecisionRouter.Remote = channel;
            var authority = new RecordingTurnAuthority
                { DecisionContext = new DecisionContext { Round = 4, Phase = StrategicTurnPhase.Ready, LeaseId = "l" } };
            TurnAuthoritySlot.Set(authority);

            Run run = Decide(remote);
            Assert.That(run.Choices, Is.EqualTo(new[] { 5 }), "Answered: the owner's choice");
            Assert.That(run.AiAsked + run.Presented, Is.Zero);
            Assert.That(channel.Requests.Count, Is.EqualTo(1));
            Assert.That(channel.Requests[0].owner, Is.SameAs(remote));
            Assert.That(channel.Requests[0].payload, Is.EqualTo(new byte[] { 7 }));
            Assert.That(channel.Requests[0].context.Round, Is.EqualTo(4));
            Assert.That(channel.Requests[0].context.Phase, Is.EqualTo(StrategicTurnPhase.Ready));
            Assert.That(channel.Requests[0].context.LeaseId, Is.EqualTo("l"));

            foreach (RemoteDecisionOutcome policy in new[] { RemoteDecisionOutcome.TimedOut, RemoteDecisionOutcome.OwnerReplacedByAi })
            {
                channel.Outcome = policy;
                run = Decide(remote);
                Assert.That(run.Choices, Is.EqualTo(new[] { 2 }), policy + ": the AI policy");
                Assert.That(run.AiAsked, Is.EqualTo(1));
            }

            channel.Outcome = RemoteDecisionOutcome.Cancelled;
            run = Decide(remote);
            Assert.That(run.Choices, Is.Empty, "Cancelled: no game action");
            Assert.That(run.AiAsked, Is.Zero, "Cancelled: not even the AI policy");

            channel.Outcome = RemoteDecisionOutcome.Answered;
            channel.Answer = Array.Empty<byte>();
            run = Decide(remote);
            Assert.That(run.Choices, Is.EqualTo(new[] { 2 }), "an unreadable answer: the AI policy");
        }

        [Test] public void WithoutChannelOrPayloadTheAiDecides()
        {
            var remote = Player("r", PlayerControl.RemoteHuman);
            GameSession.Players = new List<PlayerSetupData> { remote, Player("h", PlayerControl.LocalHuman) };
            var channel = new FakeChannel { Outcome = RemoteDecisionOutcome.Answered, Answer = new byte[] { 5 }, IsAvailable = false };
            PlayerDecisionRouter.Remote = channel;
            Assert.That(Decide(remote).Choices, Is.EqualTo(new[] { 2 }), "an unavailable channel");
            channel.IsAvailable = true;
            Assert.That(Decide(remote, () => null).Choices, Is.EqualTo(new[] { 2 }), "nothing to show the owner");
            Assert.That(channel.Requests, Is.Empty);
        }
    }
}
#endif
