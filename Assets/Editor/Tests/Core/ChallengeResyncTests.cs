#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Game.Combat;
using Game.Multiplayer;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S15b: a mirror that went astray rebuilds from the setup and the journal and plays on (the authority waits for it);
    // one that cannot rebuild falls back and the authority's AI takes the side; a restarted mirror catches up from the
    // repeated open and the whole journal. The result is the authority's in every case.
    public sealed class ChallengeResyncTests
    {
        private ChallengeNetKit kit;

        [TearDown] public void TearDown()
        {
            kit?.Dispose();
            kit = null;
        }

        [Test] public void CorruptedMirrorRecovers()
        {
            // The channel's debug option (-mpdesync): the mirror's session goes back to before the roll after its first step.
            kit = new ChallengeNetKit(guestDesync: true);
            kit.Start();
            bool paused = false;
            kit.RunUntil(() => { paused |= kit.Authority.Paused; return !kit.Playing; });
            kit.Frame();

            ChallengeMirror mirror = kit.Mirror;
            Assert.That(paused, Is.True, "the authority waited for the mirror's Resynced");
            Assert.That(kit.Authority.Paused, Is.False);
            Assert.That(kit.Authority.AiPlaysRemote, Is.False, "the person played on after the resync");
            Assert.That(mirror.FellBack, Is.False);
            List<ChallengeMirror.Event> events = ChallengeNetKit.TakeEvents(mirror);
            Assert.That(events.Count(e => e.Kind == ChallengeMirror.EventKind.Rebuilt), Is.EqualTo(1));
            Assert.That(events.Last().Kind, Is.EqualTo(ChallengeMirror.EventKind.Closed));
            Assert.That(kit.Submitted, Is.Not.Empty, "the person's inputs after the resync were taken");
            kit.AssertSameChallenge(mirror);
            Assert.That(mirror.AppliedSteps, Is.EqualTo(kit.Authority.Journal.Count));
            Assert.That(mirror.Session.Digest(), Is.EqualTo(kit.Session.Digest()));
        }

        [Test] public void BrokenSetupFallsBack()
        {
            // The mirror rebuilds another challenge (a different defender pool): its digest differs at the roll and the
            // replay differs too.
            kit = new ChallengeNetKit();
            kit.Build = s => kit.Parts(s.Seed, s.DefenderPool - 1);
            kit.Start();
            kit.RunToEnd();

            ChallengeMirror mirror = kit.Mirror;
            Assert.That(mirror.FellBack, Is.True);
            Assert.That(kit.Authority.AiPlaysRemote, Is.True, "the authority's AI played the side");
            Assert.That(kit.Submitted, Is.Empty, "a fallen-back mirror lets the person do nothing");
            List<ChallengeMirror.Event> events = ChallengeNetKit.TakeEvents(mirror);
            Assert.That(events.Select(e => e.Kind), Is.EqualTo(new[] { ChallengeMirror.EventKind.FellBack, ChallengeMirror.EventKind.Closed }));
            kit.AssertSameChallenge(mirror);
        }

        [Test] public void UnreadableSetupFallsBackAtOnce()
        {
            kit = new ChallengeNetKit();
            kit.Build = s => throw new System.InvalidOperationException("The save uses a card that is no longer in the game: x");
            kit.Start();
            kit.RunToEnd();
            Assert.That(kit.Mirror.FellBack, Is.True);
            Assert.That(kit.Mirror.AppliedSteps, Is.Zero);
            Assert.That(kit.Authority.AiPlaysRemote, Is.True);
            kit.AssertSameChallenge(kit.Mirror);
        }

        [Test] public void RestartedMirrorRecovers()
        {
            kit = new ChallengeNetKit();
            kit.Start();
            kit.RunUntil(() => kit.Mirror != null && kit.Mirror.AppliedSteps >= 3);
            ChallengeMirror before = kit.Mirror;

            // The participant's process restarts: its channel and mirror are gone; S18b asks the authority to send again.
            kit.Guest.Dispose();
            kit.Guest = kit.NewGuest();
            kit.Authority.ResendOpenAndJournal();
            Assert.That(kit.Authority.Paused, Is.True, "the challenge waits for the new mirror");
            kit.RunToEnd();

            ChallengeMirror after = kit.Mirror;
            Assert.That(after, Is.Not.SameAs(before));
            Assert.That(kit.GuestView.Shown.Count, Is.EqualTo(2));
            Assert.That(before.IsClosed, Is.False, "the old mirror heard nothing more");
            Assert.That(kit.Authority.AiPlaysRemote, Is.False);
            Assert.That(ChallengeNetKit.TakeEvents(after).First().Kind, Is.EqualTo(ChallengeMirror.EventKind.Rebuilt));
            kit.AssertSameChallenge(after);
            Assert.That(after.AppliedSteps, Is.EqualTo(kit.Authority.Journal.Count));
        }

        [Test] public void ResyncedMustMatchTheJournal()
        {
            var link = new ChallengeMirrorTests.RecordingLink();
            var fixture = new ChallengeInputReplayTests.Fixture();
            BattleChallengeSession session = fixture.Create(new SeededTokenRoller(ChallengeNetKit.Seed).Roll);
            ulong initial = session.Digest();
            ChallengeMirror end = ChallengeMirror.StartAuthority(session, ChallengeNetKit.Setup(), "b", link);
            session.Execute(new ChallengeInput(ChallengeInputKind.Roll));

            end.Receive(new EncounterResyncRequest { EncounterId = end.EncounterId, MismatchStepSeq = 1, LocalDigest = 5 });
            Assert.That(end.Paused, Is.True);
            var resync = (EncounterResync)link.Sent.Last();
            Assert.That((resync.UpToStepSeq, resync.Journal.Length, resync.Journal[0].Digest), Is.EqualTo((1, 1, session.Digest())));
            end.Receive(new EncounterResynced { EncounterId = end.EncounterId, RestoredStepSeq = 0, Digest = initial });
            Assert.That(end.Paused, Is.False, "a mirror still at the start is in step too");

            end.Receive(new EncounterResyncRequest { EncounterId = end.EncounterId, MismatchStepSeq = 1, LocalDigest = 5 });
            end.Receive(new EncounterResynced { EncounterId = end.EncounterId, RestoredStepSeq = 1, Digest = session.Digest() + 1 });
            Assert.That(end.AiPlaysRemote, Is.True, "a mirror resynced to another state is given up");
        }

        [Test] public void SilentResyncGoesToTheAi()
        {
            var link = new ChallengeMirrorTests.RecordingLink();
            BattleChallengeSession session = new ChallengeInputReplayTests.Fixture().Create(new SeededTokenRoller(ChallengeNetKit.Seed).Roll);
            ChallengeMirror end = ChallengeMirror.StartAuthority(session, ChallengeNetKit.Setup(), "b", link);
            end.Tick(0);
            end.Receive(new EncounterResyncRequest { EncounterId = end.EncounterId, MismatchStepSeq = 1 });
            link.Connected = false;
            end.Tick(ChallengeMirror.ResyncSilenceMs * 2);
            Assert.That(end.AiPlaysRemote, Is.False, "not counted while disconnected");
            link.Connected = true;
            end.Tick(ChallengeMirror.ResyncSilenceMs * 3 - 1);
            Assert.That(end.AiPlaysRemote, Is.False);
            end.Tick(ChallengeMirror.ResyncSilenceMs * 3);
            Assert.That(end.AiPlaysRemote, Is.True);
            Assert.That(end.Paused, Is.False, "the AI plays on at once");
        }
    }
}
#endif
