#if UNITY_INCLUDE_TESTS
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S15b: the encounter messages survive the wire; malformed ones are refused.
    public sealed class EncounterMessagesTests
    {
        [Test] public void EncounterMessagesRoundTrip()
        {
            EncounterOpen open = SessionTestKit.RoundTrip<EncounterOpen>(new EncounterOpen
            {
                EncounterId = "e1", Kind = EncounterKind.Challenge, Seed = -7, Setup = new byte[] { 1, 2 },
                ParticipantPlayerIds = new[] { "b" },
            });
            Assert.That((open.EncounterId, open.Kind, open.Seed), Is.EqualTo(("e1", EncounterKind.Challenge, -7)));
            Assert.That(open.Setup, Is.EqualTo(new byte[] { 1, 2 }));
            Assert.That(open.ParticipantPlayerIds, Is.EqualTo(new[] { "b" }));

            EncounterInput input = SessionTestKit.RoundTrip<EncounterInput>(new EncounterInput { EncounterId = "e1", InputSeq = 3, Input = new byte[] { 4 } });
            Assert.That((input.EncounterId, input.InputSeq), Is.EqualTo(("e1", 3)));
            Assert.That(input.Input, Is.EqualTo(new byte[] { 4 }));

            EncounterStep step = SessionTestKit.RoundTrip<EncounterStep>(new EncounterStep
                { EncounterId = "e1", StepSeq = 5, Input = new byte[] { 6 }, Digest = ulong.MaxValue - 1 });
            Assert.That((step.EncounterId, step.StepSeq, step.Digest), Is.EqualTo(("e1", 5, ulong.MaxValue - 1)));
            Assert.That(step.Input, Is.EqualTo(new byte[] { 6 }));

            EncounterResync resync = SessionTestKit.RoundTrip<EncounterResync>(new EncounterResync
            {
                EncounterId = "e1", UpToStepSeq = 2, Journal = new[]
                {
                    new JournalEntryDto { StepSeq = 1, Input = new byte[] { 0 }, Digest = 11 },
                    new JournalEntryDto { StepSeq = 2, Input = new byte[] { 1, 1 }, Digest = 12 },
                },
            });
            Assert.That((resync.EncounterId, resync.UpToStepSeq, resync.Journal.Length), Is.EqualTo(("e1", 2, 2)));
            Assert.That((resync.Journal[1].StepSeq, resync.Journal[1].Digest), Is.EqualTo((2, 12UL)));
            Assert.That(resync.Journal[1].Input, Is.EqualTo(new byte[] { 1, 1 }));

            EncounterClose close = SessionTestKit.RoundTrip<EncounterClose>(new EncounterClose { EncounterId = "e1", Result = new byte[] { 9 } });
            Assert.That(close.Result, Is.EqualTo(new byte[] { 9 }));
            Assert.That(SessionTestKit.RoundTrip<EncounterClose>(new EncounterClose { EncounterId = "e1" }).Result, Is.Null,
                "a challenge that ended without a result");

            EncounterResyncRequest request = SessionTestKit.RoundTrip<EncounterResyncRequest>(new EncounterResyncRequest
                { EncounterId = "e1", MismatchStepSeq = 4, LocalDigest = 77 });
            Assert.That((request.EncounterId, request.MismatchStepSeq, request.LocalDigest), Is.EqualTo(("e1", 4, 77UL)));

            EncounterFallback fallback = SessionTestKit.RoundTrip<EncounterFallback>(new EncounterFallback { EncounterId = "e1", Reason = "why" });
            Assert.That((fallback.EncounterId, fallback.Reason), Is.EqualTo(("e1", "why")));

            EncounterResynced resynced = SessionTestKit.RoundTrip<EncounterResynced>(new EncounterResynced
                { EncounterId = "e1", RestoredStepSeq = 8, Digest = 13 });
            Assert.That((resynced.EncounterId, resynced.RestoredStepSeq, resynced.Digest), Is.EqualTo(("e1", 8, 13UL)));
        }

        [Test] public void MalformedEncounterRefused()
        {
            NetMessageCodec codec = SessionTestKit.Codec();
            Assert.IsFalse(codec.TryDecode(codec.Encode(new EncounterOpen { EncounterId = "e1", Kind = (EncounterKind)9, Setup = new byte[1] }), out _, out _));
            Assert.IsFalse(codec.TryDecode(codec.Encode(new EncounterInput { EncounterId = "e1", Input = new byte[4096] }), out _, out _));
            Assert.IsFalse(codec.TryDecode(codec.Encode(new EncounterOpen
                { EncounterId = "e1", Setup = new byte[1], ParticipantPlayerIds = new string[9] }), out _, out _));
        }
    }
}
#endif
