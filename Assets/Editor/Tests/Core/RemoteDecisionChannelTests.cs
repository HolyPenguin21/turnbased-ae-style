#if UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using Game.Core;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S13b: a decision over the network — the requester gets only the host's close; the owner's popup closes when the
    // host closes the decision; a late answer changes nothing; a withdrawn request reaches the host as Cancelled.
    public sealed class RemoteDecisionChannelTests
    {
        private static readonly NetPeerId ClientPeer = new NetPeerId(2);

        // The owner's popup: records what is shown and closed; the test answers through Answers.
        private sealed class RecordingOwnerView : IDecisionOwnerView
        {
            public readonly List<DecisionRequest> Shown = new List<DecisionRequest>();
            public readonly List<DecisionRequest> Closed = new List<DecisionRequest>();
            public readonly List<Action<byte[]>> Answers = new List<Action<byte[]>>();
            public readonly List<Action> Dismissals = new List<Action>();

            public bool Show(DecisionRequest request, Action<byte[]> answer, Action dismissed)
            {
                Shown.Add(request);
                Answers.Add(answer);
                Dismissals.Add(dismissed);
                return true;
            }

            public void Close(DecisionRequest request) => Closed.Add(request);
        }

        private SessionTestKit kit;
        private ClientSession client;
        private RemoteDecisionChannel hostChannel, clientChannel;
        private RecordingOwnerView hostView, clientView;
        private DecisionContextCheck hostState;
        private PlayerSetupData hostPlayer, clientPlayer;

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            kit = new SessionTestKit();
            client = kit.Join(ClientPeer.Value);
            NetMatchContext.Begin("m", "a",
                new Dictionary<string, NetPeerId> { { "a", SessionTestKit.HostPeer }, { "b", ClientPeer } }, isHost: true);
            hostPlayer = new PlayerSetupData { PlayerId = "a", Nickname = "A" };
            clientPlayer = new PlayerSetupData { PlayerId = "b", Nickname = "B" };
            hostState = new DecisionContextCheck { Round = 3, HostPhase = StrategicTurnPhase.ExternalTurn, ActiveLeaseId = "lease" };
            hostView = new RecordingOwnerView();
            clientView = new RecordingOwnerView();
            hostChannel = new RemoteDecisionChannel(kit.Host, null, () => kit.Now, () => hostState, ownerView: hostView);
            clientChannel = new RemoteDecisionChannel(null, client, () => kit.Now, null, ownerView: clientView);
        }

        [TearDown] public void TearDown()
        {
            hostChannel.Dispose();
            clientChannel.Dispose();
            NetMatchContext.End();
        }

        private sealed class Result
        {
            public bool Closed;
            public RemoteDecisionOutcome Outcome;
            public byte[] Payload;
        }

        private static IEnumerator Ask(RemoteDecisionChannel channel, PlayerSetupData owner, DecisionContext context,
            Result result, Func<bool> cancelled = null) =>
            channel.Request(Game.Core.DecisionKind.AntiAirFire, owner, context, new byte[] { 4 }, 60f,
                (o, b) => { result.Closed = true; result.Outcome = o; result.Payload = b; }, cancelled ?? (() => false));

        [Test] public void ClientRequestAnsweredByHostOwner()
        {
            var result = new Result();
            IEnumerator ask = Ask(clientChannel, hostPlayer,
                new DecisionContext { Round = 3, Phase = StrategicTurnPhase.Ready, LeaseId = "lease" }, result);
            Assert.That(ask.MoveNext(), Is.True);
            kit.Pump();
            Assert.That(hostView.Shown.Count, Is.EqualTo(1), "the host's own player is the owner: shown at the host");
            Assert.That(hostView.Shown[0].Payload, Is.EqualTo(new byte[] { 4 }));

            hostView.Answers[0](DecisionPayloads.EncodeBool(true));
            Assert.That(ask.MoveNext(), Is.True, "nothing is applied before the host's close arrives");
            kit.Pump();
            Assert.That(ask.MoveNext(), Is.False);
            Assert.That(result.Closed, Is.True);
            Assert.That(result.Outcome, Is.EqualTo(RemoteDecisionOutcome.Answered));
            Assert.That(DecisionPayloads.DecodeBool(result.Payload), Is.True);
            Assert.That(hostView.Closed, Is.Empty, "an answered popup is already gone");
        }

        [Test] public void TimedOutThenLateAnswerIgnored()
        {
            hostState.HostPhase = StrategicTurnPhase.Ready;   // the host's own turn: no lease
            var result = new Result();
            IEnumerator ask = Ask(hostChannel, clientPlayer,
                new DecisionContext { Round = 3, Phase = StrategicTurnPhase.Ready, LeaseId = null }, result);
            Assert.That(ask.MoveNext(), Is.True);
            kit.Pump();
            Assert.That(clientView.Shown.Count, Is.EqualTo(1));
            Assert.That(clientChannel.ShownToOwner, Is.Not.Null);

            kit.Now += DecisionArbiter.TimeoutMs + 1;
            hostChannel.Tick(kit.Now);
            Assert.That(ask.MoveNext(), Is.False);
            Assert.That(result.Outcome, Is.EqualTo(RemoteDecisionOutcome.TimedOut));
            Assert.That(result.Payload, Is.Null);
            kit.Pump();
            Assert.That(clientView.Closed.Count, Is.EqualTo(1), "the owner's popup closes without an answer");
            Assert.That(clientChannel.ShownToOwner, Is.Null);

            var responses = new List<DecisionResponse>();
            kit.Host.Subscribe<DecisionResponse>((m, from) => responses.Add(m));
            clientView.Answers[0](DecisionPayloads.EncodeBool(true));
            kit.Pump();
            Assert.That(responses, Is.Empty, "a closed decision is not answered any more");
        }

        [Test] public void DismissedPopupShowsTheNextAndTheHostTimesOut()
        {
            // The owner's popup goes away unanswered (a scene reset): the next decision shows; the host decides by its timeout.
            hostState.HostPhase = StrategicTurnPhase.Ready;
            var first = new Result();
            var second = new Result();
            var context = new DecisionContext { Round = 3, Phase = StrategicTurnPhase.Ready, LeaseId = null };
            IEnumerator a = Ask(hostChannel, clientPlayer, context, first);
            IEnumerator b = Ask(hostChannel, clientPlayer, context, second);
            Assert.That(a.MoveNext(), Is.True);
            Assert.That(b.MoveNext(), Is.True);
            kit.Pump();
            Assert.That(clientView.Shown.Count, Is.EqualTo(1), "one popup at a time");

            clientView.Dismissals[0]();
            Assert.That(clientView.Shown.Count, Is.EqualTo(1), "not inside the popup's own Hide");
            clientChannel.Tick(kit.Now);
            Assert.That(clientView.Shown.Count, Is.EqualTo(2), "the queued decision shows next");
            Assert.That(clientChannel.ShownToOwner, Is.SameAs(clientView.Shown[1]));
            clientView.Dismissals[0]();   // a repeat changes nothing
            clientChannel.Tick(kit.Now);
            Assert.That(clientView.Shown.Count, Is.EqualTo(2));

            kit.Now += DecisionArbiter.TimeoutMs + 1;
            hostChannel.Tick(kit.Now);
            Assert.That(a.MoveNext(), Is.False);
            Assert.That(first.Outcome, Is.EqualTo(RemoteDecisionOutcome.TimedOut));
            Assert.That(b.MoveNext(), Is.False);
            Assert.That(second.Outcome, Is.EqualTo(RemoteDecisionOutcome.TimedOut));
            kit.Pump();
            Assert.That(clientView.Closed, Is.EqualTo(new[] { clientView.Shown[1] }), "only the popup still shown closes");
        }

        [Test] public void WithdrawnRequestCancelledAtTheHost()
        {
            var result = new Result();
            bool cancelled = false;
            IEnumerator ask = Ask(clientChannel, hostPlayer,
                new DecisionContext { Round = 3, Phase = StrategicTurnPhase.Ready, LeaseId = "lease" }, result, () => cancelled);
            Assert.That(ask.MoveNext(), Is.True);
            kit.Pump();
            Assert.That(hostView.Shown.Count, Is.EqualTo(1));

            cancelled = true;
            Assert.That(ask.MoveNext(), Is.False);
            Assert.That(result.Outcome, Is.EqualTo(RemoteDecisionOutcome.Cancelled));
            kit.Pump();
            Assert.That(hostView.Closed.Count, Is.EqualTo(1), "the owner's popup closes");
            Assert.That(hostChannel.Arbiter.StateOf(hostView.Shown[0].DecisionId), Is.EqualTo(DecisionState.Cancelled));
        }

        [Test] public void StoppedRoutineWithdrawnByTick()
        {
            // The requester's coroutine is stopped from outside (StopAllCoroutines runs no finally): Tick withdraws it.
            hostState.HostPhase = StrategicTurnPhase.AwaitingOrder;
            var result = new Result();
            bool cancelled = false;
            IEnumerator ask = Ask(hostChannel, clientPlayer,
                new DecisionContext { Round = 3, Phase = StrategicTurnPhase.AwaitingOrder, LeaseId = null }, result, () => cancelled);
            Assert.That(ask.MoveNext(), Is.True);
            kit.Pump();
            string id = clientView.Shown[0].DecisionId;
            cancelled = true;   // and the routine is never stepped again
            hostChannel.Tick(kit.Now);
            Assert.That(hostChannel.Arbiter.StateOf(id), Is.EqualTo(DecisionState.Cancelled));
            kit.Pump();
            Assert.That(clientView.Closed.Count, Is.EqualTo(1));
            Assert.That(result.Closed, Is.False, "the stopped routine reports nothing");
        }

        [Test] public void ClientRequestAskedAgainAfterItsReturnGetsTheMissedClose()
        {
            var result = new Result();
            IEnumerator ask = Ask(clientChannel, hostPlayer,
                new DecisionContext { Round = 3, Phase = StrategicTurnPhase.Ready, LeaseId = "lease" }, result);
            Assert.That(ask.MoveNext(), Is.True);
            kit.Pump();
            Assert.That(hostView.Shown.Count, Is.EqualTo(1));

            kit.Net.DropConnection(ClientPeer);
            kit.Pump();
            Assert.That(client.State, Is.EqualTo(ClientState.Lost));
            hostView.Answers[0](DecisionPayloads.EncodeBool(true));   // the close goes nowhere
            kit.Pump();
            Assert.That(ask.MoveNext(), Is.True, "the requester did not hear the close");

            client.Reconnect(default);
            kit.Pump();
            Assert.That(client.State, Is.EqualTo(ClientState.Connected));
            Assert.That(ask.MoveNext(), Is.False);
            Assert.That(result.Outcome, Is.EqualTo(RemoteDecisionOutcome.Answered));
            Assert.That(DecisionPayloads.DecodeBool(result.Payload), Is.True);
            Assert.That(hostView.Shown.Count, Is.EqualTo(1), "the repeat did not open the decision again");
        }

        [Test] public void OwnerWhoLeftDecidedByTheAiAtOnce()
        {
            hostState.HostPhase = StrategicTurnPhase.Ready;
            var result = new Result();
            IEnumerator ask = Ask(hostChannel, clientPlayer,
                new DecisionContext { Round = 3, Phase = StrategicTurnPhase.Ready, LeaseId = null }, result);
            Assert.That(ask.MoveNext(), Is.True);
            kit.Pump();
            kit.Host.Kick(ClientPeer, "bye");
            Assert.That(ask.MoveNext(), Is.False);
            Assert.That(result.Outcome, Is.EqualTo(RemoteDecisionOutcome.TimedOut));
        }

        [Test] public void LostOwnerDecidedByTheAiAtOnce()
        {
            hostState.HostPhase = StrategicTurnPhase.Ready;
            var result = new Result();
            IEnumerator ask = Ask(hostChannel, clientPlayer,
                new DecisionContext { Round = 3, Phase = StrategicTurnPhase.Ready, LeaseId = null }, result);
            kit.Net.DropConnection(ClientPeer);   // the owner's connection drops
            kit.Now += NetSession.SilenceTimeoutMs + 1;
            kit.Pump();
            Assert.That(kit.Host.Roster.Find(ClientPeer).State, Is.EqualTo(MemberState.Lost));
            Assert.That(ask.MoveNext(), Is.False, "nobody to ask: closed at once");
            Assert.That(result.Outcome, Is.EqualTo(RemoteDecisionOutcome.TimedOut), "until S18b: the AI policy at once");

            // An owner who drops while asked: the open decision closes the same way.
            client = kit.Client(4);
            client.Connect("host", "B2", null, null, default);
            kit.Pump();
            NetMatchContext.Begin("m", "a",
                new Dictionary<string, NetPeerId> { { "a", SessionTestKit.HostPeer }, { "b", new NetPeerId(4) } }, isHost: true);
            var second = new Result();
            IEnumerator again = Ask(hostChannel, clientPlayer,
                new DecisionContext { Round = 3, Phase = StrategicTurnPhase.Ready, LeaseId = null }, second);
            Assert.That(again.MoveNext(), Is.True);
            kit.Net.DropConnection(new NetPeerId(4));
            kit.Now += NetSession.SilenceTimeoutMs + 1;   // the host hears the silence: the owner is Lost
            kit.Pump();
            Assert.That(kit.Host.Roster.Find(new NetPeerId(4)).State, Is.EqualTo(MemberState.Lost));
            Assert.That(again.MoveNext(), Is.False);
            Assert.That(second.Outcome, Is.EqualTo(RemoteDecisionOutcome.TimedOut));
        }
    }
}
#endif
