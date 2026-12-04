#if UNITY_INCLUDE_TESTS
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S13b: the decision messages survive the wire; an oversized payload is refused.
    public sealed class DecisionMessagesTests
    {
        private static T RoundTrip<T>(INetMessage message) where T : INetMessage
        {
            NetMessageCodec codec = SessionTestKit.Codec();
            Assert.IsTrue(codec.TryDecode(codec.Encode(message), out INetMessage decoded, out string error), error);
            return (T)decoded;
        }

        [Test] public void DecisionMessagesRoundTrip()
        {
            DecisionRequest request = RoundTrip<DecisionRequest>(new DecisionRequest
            {
                DecisionId = "d1", Context = new DecisionContextDto { Round = 4, Phase = 7, LeaseId = "l1" },
                Kind = DecisionKind.InitiativePurchase, OwnerPlayerId = "p2", DeadlineUtcMs = 1234567890123,
                Payload = new byte[] { 1, 2, 3 },
            });
            Assert.That(request.DecisionId, Is.EqualTo("d1"));
            Assert.That(request.Context.Round, Is.EqualTo(4));
            Assert.That(request.Context.Phase, Is.EqualTo(7));
            Assert.That(request.Context.LeaseId, Is.EqualTo("l1"));
            Assert.That(request.Kind, Is.EqualTo(DecisionKind.InitiativePurchase));
            Assert.That(request.OwnerPlayerId, Is.EqualTo("p2"));
            Assert.That(request.DeadlineUtcMs, Is.EqualTo(1234567890123));
            Assert.That(request.Payload, Is.EqualTo(new byte[] { 1, 2, 3 }));

            DecisionResponse response = RoundTrip<DecisionResponse>(new DecisionResponse { DecisionId = "d1", ChoicePayload = new byte[] { 1 } });
            Assert.That(response.DecisionId, Is.EqualTo("d1"));
            Assert.That(response.ChoicePayload, Is.EqualTo(new byte[] { 1 }));

            Assert.That(RoundTrip<DecisionCancelled>(new DecisionCancelled { DecisionId = "d1" }).DecisionId, Is.EqualTo("d1"));

            DecisionClosed closed = RoundTrip<DecisionClosed>(new DecisionClosed
                { DecisionId = "d1", Outcome = DecisionOutcome.OwnerReplacedByAi, ChoicePayload = null });
            Assert.That(closed.DecisionId, Is.EqualTo("d1"));
            Assert.That(closed.Outcome, Is.EqualTo(DecisionOutcome.OwnerReplacedByAi));
            Assert.That(closed.ChoicePayload, Is.Null);
        }

        [Test] public void MalformedDecisionRefused()
        {
            NetMessageCodec codec = SessionTestKit.Codec();
            Assert.IsFalse(codec.TryDecode(codec.Encode(new DecisionResponse { DecisionId = "d1", ChoicePayload = new byte[4097] }), out _, out _));
            Assert.IsFalse(codec.TryDecode(codec.Encode(new DecisionClosed { DecisionId = "d1", Outcome = (DecisionOutcome)4 }), out _, out _));
            Assert.IsFalse(codec.TryDecode(codec.Encode(new DecisionRequest { DecisionId = "d1", Kind = (DecisionKind)3 }), out _, out _));
        }
    }
}
#endif
