#if UNITY_INCLUDE_TESTS
using Game.Multiplayer;
using Game.Net;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S10a: the canon and lease messages survive the wire; malformed lengths are refused.
    public sealed class CanonMessagesTests
    {
        private static T RoundTrip<T>(INetMessage message) where T : INetMessage
        {
            NetMessageCodec codec = SessionTestKit.Codec();
            Assert.IsTrue(codec.TryDecode(codec.Encode(message), out INetMessage decoded, out string error), error);
            return (T)decoded;
        }

        private static SnapshotEnvelopeDto Envelope() => new MatchSnapshotEnvelope
        {
            MatchId = "m1", CanonSeq = 7L << 33, Phase = SnapshotPhase.AwaitingConfirmation, PerspectivePlayerId = "p1",
            LeaseHolderPlayerId = "p1", SchemaHash = new string('a', 64), Sha256 = new byte[32], SaveBytes = new byte[] { 9, 8, 7 },
        }.ToDto();

        private static void AssertEnvelope(SnapshotEnvelopeDto d)
        {
            var e = MatchSnapshotEnvelope.FromDto(d);
            Assert.That(e.MatchId, Is.EqualTo("m1"));
            Assert.That(e.CanonSeq, Is.EqualTo(7L << 33));
            Assert.That(e.Phase, Is.EqualTo(SnapshotPhase.AwaitingConfirmation));
            Assert.That(e.PerspectivePlayerId, Is.EqualTo("p1"));
            Assert.That(e.LeaseHolderPlayerId, Is.EqualTo("p1"));
            Assert.That(e.SchemaHash, Is.EqualTo(new string('a', 64)));
            Assert.That(e.Sha256.Length, Is.EqualTo(32));
            Assert.That(e.SaveBytes, Is.EqualTo(new byte[] { 9, 8, 7 }));
        }

        [Test] public void EnvelopeMessagesRoundTrip()
        {
            AssertEnvelope(RoundTrip<CanonUpdate>(new CanonUpdate { Envelope = Envelope() }).Envelope);

            LeaseGranted lease = RoundTrip<LeaseGranted>(new LeaseGranted
                { LeaseId = "l1", BaseCanonSeq = 4, DeadlineUtcMs = 1234567890123, Envelope = Envelope() });
            Assert.That(lease.LeaseId, Is.EqualTo("l1"));
            Assert.That(lease.BaseCanonSeq, Is.EqualTo(4));
            Assert.That(lease.DeadlineUtcMs, Is.EqualTo(1234567890123));
            AssertEnvelope(lease.Envelope);

            TurnSubmitted sent = RoundTrip<TurnSubmitted>(new TurnSubmitted
                { LeaseId = "l1", SubmissionId = "s1", BaseCanonSeq = 4, Final = true, Envelope = Envelope() });
            Assert.That(sent.LeaseId, Is.EqualTo("l1"));
            Assert.That(sent.SubmissionId, Is.EqualTo("s1"));
            Assert.That(sent.BaseCanonSeq, Is.EqualTo(4));
            Assert.That(sent.Final, Is.True);
            AssertEnvelope(sent.Envelope);

            var empty = RoundTrip<CanonUpdate>(new CanonUpdate { Envelope = new SnapshotEnvelopeDto() }).Envelope;
            Assert.That(empty.MatchId, Is.Null);
            Assert.That(empty.LeaseHolderPlayerId, Is.Null);
            Assert.That(empty.SaveBytes, Is.Null);
        }

        [Test] public void LeaseMessagesRoundTrip()
        {
            TurnRejected rejected = RoundTrip<TurnRejected>(new TurnRejected
                { LeaseId = "l1", SubmissionId = "s1", Reason = LeaseRejectReason.ApplyFailed, Text = "no" });
            Assert.That(rejected.LeaseId, Is.EqualTo("l1"));
            Assert.That(rejected.SubmissionId, Is.EqualTo("s1"));
            Assert.That(rejected.Reason, Is.EqualTo(LeaseRejectReason.ApplyFailed));
            Assert.That(rejected.Text, Is.EqualTo("no"));

            TurnAccepted accepted = RoundTrip<TurnAccepted>(new TurnAccepted { LeaseId = "l1", SubmissionId = "s1", AcceptedCanonSeq = 12 });
            Assert.That(accepted.LeaseId, Is.EqualTo("l1"));
            Assert.That(accepted.SubmissionId, Is.EqualTo("s1"));
            Assert.That(accepted.AcceptedCanonSeq, Is.EqualTo(12));

            LeaseRevoked revoked = RoundTrip<LeaseRevoked>(new LeaseRevoked { LeaseId = "l1", Reason = LeaseRevokeReason.HostDecision });
            Assert.That(revoked.LeaseId, Is.EqualTo("l1"));
            Assert.That(revoked.Reason, Is.EqualTo(LeaseRevokeReason.HostDecision));

            TurnTimer timer = RoundTrip<TurnTimer>(new TurnTimer { PlayerId = "p1", DeadlineUtcMs = 99, Paused = true });
            Assert.That(timer.PlayerId, Is.EqualTo("p1"));
            Assert.That(timer.DeadlineUtcMs, Is.EqualTo(99));
            Assert.That(timer.Paused, Is.True);

            Assert.That(RoundTrip<CanonRequest>(new CanonRequest { LastKnownSeq = 5 }).LastKnownSeq, Is.EqualTo(5));

            TurnStarted started = RoundTrip<TurnStarted>(new TurnStarted { PlayerId = "p1", Round = 3, LeaseId = null });
            Assert.That(started.PlayerId, Is.EqualTo("p1"));
            Assert.That(started.Round, Is.EqualTo(3));
            Assert.That(started.LeaseId, Is.Null);
        }

        [Test] public void MalformedEnvelopeRefused()
        {
            NetMessageCodec codec = SessionTestKit.Codec();
            var longId = Envelope(); longId.MatchId = new string('m', 65);
            Assert.IsFalse(codec.TryDecode(codec.Encode(new CanonUpdate { Envelope = longId }), out _, out _));
            var longHash = Envelope(); longHash.Sha256 = new byte[65];
            Assert.IsFalse(codec.TryDecode(codec.Encode(new CanonUpdate { Envelope = longHash }), out _, out _));
            var badPhase = Envelope(); badPhase.Phase = (SnapshotPhaseByte)2;
            Assert.IsFalse(codec.TryDecode(codec.Encode(new CanonUpdate { Envelope = badPhase }), out _, out _));
        }
    }
}
#endif
