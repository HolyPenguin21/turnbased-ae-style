#if UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Game.Combat;
using Game.Multiplayer;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S15b: a live challenge over the network. The mirror repeats the authority's steps with the same digests and shows
    // its result; the remote person's inputs reach the session only through the authority; a silent connected person
    // goes to the AI after the timeout, a disconnected one does not run the clock; the host passes on only an
    // encounter's own authority's and participants' messages.
    public sealed class ChallengeMirrorTests
    {
        private ChallengeNetKit kit;

        [TearDown] public void TearDown()
        {
            kit?.Dispose();
            kit = null;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void MirrorMatchesAuthority(bool authorityIsHost)
        {
            kit = new ChallengeNetKit(authorityIsHost);
            kit.Start();
            kit.RunToEnd();

            ChallengeMirror mirror = kit.Mirror;
            Assert.That(kit.MirrorView.Shown.Count, Is.EqualTo(1), "one mirror, shown once at the remote side's owner");
            Assert.That((authorityIsHost ? kit.HostView : kit.GuestView).Shown, Is.Empty, "the authority shows no mirror");
            Assert.That(mirror.OwnsSide(kit.RemoteSide), Is.True);
            Assert.That(mirror.OwnsSide(!kit.RemoteSide), Is.False);
            kit.AssertSameChallenge(mirror);
            Assert.That(kit.Authority.AiPlaysRemote, Is.False);
            Assert.That(mirror.AppliedSteps, Is.EqualTo(kit.Authority.Journal.Count), "every step reached the mirror");
            Assert.That(mirror.Session.Digest(), Is.EqualTo(kit.Session.Digest()));

            List<ChallengeMirror.Event> events = ChallengeNetKit.TakeEvents(mirror);
            Assert.That(events.Count(e => e.Kind == ChallengeMirror.EventKind.Step), Is.EqualTo(mirror.AppliedSteps));
            Assert.That(events.Last().Kind, Is.EqualTo(ChallengeMirror.EventKind.Closed));
            Assert.That(events.Any(e => e.Kind == ChallengeMirror.EventKind.Rebuilt || e.Kind == ChallengeMirror.EventKind.FellBack), Is.False);

            // The journal ends as S15a publishes it: the refused BeginDecisionTurn that closes the exchange, then Accept.
            List<ChallengeInput> journal = kit.JournalInputs();
            Assert.That(journal.First().Kind, Is.EqualTo(ChallengeInputKind.Roll));
            Assert.That(journal[journal.Count - 2].Kind, Is.EqualTo(ChallengeInputKind.BeginDecisionTurn));
            Assert.That(journal.Last().Kind, Is.EqualTo(ChallengeInputKind.Accept));

            // The person decided their side: what they sent was executed there, nothing else of that side was.
            Assert.That(kit.Submitted, Is.Not.Empty, "the remote side had decisions");
            Assert.That(kit.Submitted.All(i => i.DefenderSide == kit.RemoteSide), Is.True);
            var decided = journal.Where(i => i.DefenderSide == kit.RemoteSide
                && (i.Kind == ChallengeInputKind.SpendLuck || i.Kind == ChallengeInputKind.PlayTactic)).ToList();
            Assert.That(decided.Select(i => (i.Kind, i.CardRuntimeId)), Is.EqualTo(kit.Submitted
                .Where(i => i.Kind != ChallengeInputKind.EndDecisionTurn).Select(i => (i.Kind, i.CardRuntimeId))));
        }

        [Test] public void RemoteInputGoesThroughAuthority()
        {
            kit = new ChallengeNetKit();
            kit.Start();
            kit.RunUntil(() => kit.Mirror != null && kit.Mirror.Interactive && kit.Mirror.OpenTurn == true, person: false);
            ChallengeMirror mirror = kit.Mirror;
            ulong before = mirror.Session.Digest();
            int applied = mirror.AppliedSteps;
            kit.Act(mirror);
            Assert.That(kit.Submitted, Is.Not.Empty);
            Assert.That(mirror.Session.Digest(), Is.EqualTo(before), "not executed at the mirror");
            Assert.That(mirror.AppliedSteps, Is.EqualTo(applied));

            kit.RunUntil(() => mirror.AppliedSteps > applied, person: false);
            ChallengeInput step = kit.JournalInputs()[applied];
            Assert.That((step.Kind, step.DefenderSide, step.CardRuntimeId),
                Is.EqualTo((kit.Submitted[0].Kind, kit.Submitted[0].DefenderSide, kit.Submitted[0].CardRuntimeId)),
                "it came back as the authority's next step");
            Assert.That(mirror.Session.Digest(), Is.EqualTo(kit.Authority.Journal.DigestAt(applied + 1)));
        }

        [Test] public void RemoteInputOnlyForItsOwnSideAndTurn()
        {
            var fixture = new ChallengeInputReplayTests.Fixture();
            var link = new RecordingLink();
            BattleChallengeSession session = fixture.Create(new SeededTokenRoller(ChallengeNetKit.Seed).Roll);
            ChallengeMirror end = ChallengeMirror.StartAuthority(session, ChallengeNetKit.Setup(), "b", link);
            var open = (EncounterOpen)link.Sent.Single();
            Assert.That((open.EncounterId, open.Kind, open.Seed), Is.EqualTo((end.EncounterId, EncounterKind.Challenge, ChallengeNetKit.Seed)));
            Assert.That(open.ParticipantPlayerIds, Is.EqualTo(new[] { "b" }));
            Assert.That(EncounterSetupCodec.DecodeChallenge(open.Setup).DefenderOwnerId, Is.EqualTo("b"));
            Assert.That(end.Owns(true), Is.True);
            Assert.That(end.Owns(false), Is.False, "the attacker is decided here");

            var got = new List<ChallengeInput>();
            IEnumerator next = end.NextInput(true, got.Add, null);
            Send(end, 0, new ChallengeInput(ChallengeInputKind.Roll, true));
            Send(end, 0, new ChallengeInput(ChallengeInputKind.SpendLuck, false));
            Send(end, 0, new ChallengeInput(ChallengeInputKind.Accept, true));
            Send(end, 0, new ChallengeInput(ChallengeInputKind.BeginDecisionTurn, true));
            Assert.That(next.MoveNext(), Is.True, "none of those is the person's to send");
            Send(end, 1, new ChallengeInput(ChallengeInputKind.SpendLuck, true));
            Assert.That(next.MoveNext(), Is.True, "made on a step the authority has not reached: dropped");
            Send(end, 0, new ChallengeInput(ChallengeInputKind.SpendLuck, true));
            Assert.That(next.MoveNext(), Is.False);
            Assert.That(got.Select(i => (i.Kind, i.DefenderSide)), Is.EqualTo(new[] { (ChallengeInputKind.SpendLuck, true) }));
            Assert.That(session.Digest(), Is.EqualTo(fixture.Create(new SeededTokenRoller(ChallengeNetKit.Seed).Roll).Digest()),
                "the source only hands inputs over: the popup executes them");

            // Queued before the person's turn opened: dropped when it opens.
            Send(end, 0, new ChallengeInput(ChallengeInputKind.SpendLuck, true));
            session.Execute(new ChallengeInput(ChallengeInputKind.Roll));
            ChallengeInputResult turn = session.Execute(new ChallengeInput(ChallengeInputKind.BeginDecisionTurn));
            Assume.That(turn.Accepted && turn.DefenderTurn, Is.True, "the defender decides first");
            got.Clear();
            next = end.NextInput(true, got.Add, null);
            Assert.That(next.MoveNext(), Is.True);
            Assert.That(got, Is.Empty);
            Assert.That(link.Sent.OfType<EncounterStep>().Select(s => s.StepSeq), Is.EqualTo(new[] { 1, 2 }));
        }

        [Test] public void TacticAndAcceptTogetherEvenAcrossTheTacticStep()
        {
            // The popup's Accept with a slotted tactic sends both on the same seen step; the second follows the first.
            var link = new RecordingLink();
            var fixture = new ChallengeInputReplayTests.Fixture();
            BattleChallengeSession session = fixture.Create(new SeededTokenRoller(ChallengeNetKit.Seed).Roll);
            ChallengeMirror end = ChallengeMirror.StartAuthority(session, ChallengeNetKit.Setup(), "b", link);
            session.Execute(new ChallengeInput(ChallengeInputKind.Roll));
            ChallengeInputResult turn = session.Execute(new ChallengeInput(ChallengeInputKind.BeginDecisionTurn));
            Assume.That(turn.Accepted && turn.DefenderTurn, Is.True, "the defender decides first");
            Assume.That(session.CanPlayTactic(true, fixture.DefenderCard), Is.True);
            int seen = end.Journal.Count;

            var got = new List<ChallengeInput>();
            Send(end, seen, new ChallengeInput(ChallengeInputKind.PlayTactic, true, fixture.DefenderCard.RuntimeId));
            Assert.That(end.NextInput(true, got.Add, null).MoveNext(), Is.False, "queued: handed over at once");
            Assert.That(session.Execute(got.Single()).Accepted, Is.True, "the popup plays it: one more step");
            Send(end, seen, new ChallengeInput(ChallengeInputKind.SpendLuck, true));
            Send(end, seen + 1, new ChallengeInput(ChallengeInputKind.EndDecisionTurn, true));
            Assert.That(end.NextInput(true, got.Add, null).MoveNext(), Is.False);
            Assert.That(got.Select(i => i.Kind), Is.EqualTo(new[] { ChallengeInputKind.PlayTactic, ChallengeInputKind.EndDecisionTurn }),
                "Accept follows its tactic; an input made before the tactic's step is dropped");
        }

        [Test] public void SilentPersonGoesToTheAiOnlyWhileConnected()
        {
            var link = new RecordingLink();
            BattleChallengeSession session = new ChallengeInputReplayTests.Fixture().Create(new SeededTokenRoller(ChallengeNetKit.Seed).Roll);
            ChallengeMirror end = ChallengeMirror.StartAuthority(session, ChallengeNetKit.Setup(), "b", link);
            var got = new List<ChallengeInput>();
            IEnumerator next = end.NextInput(true, got.Add, null);
            Assert.That(next.MoveNext(), Is.True);
            end.Tick(0);
            link.Connected = false;
            end.Tick(ChallengeMirror.InputTimeoutMs * 3);
            Assert.That(next.MoveNext(), Is.True, "a disconnected person's time is not counted (S18b decides on them)");
            link.Connected = true;
            end.Tick(ChallengeMirror.InputTimeoutMs * 4 - 1);
            Assert.That(next.MoveNext(), Is.True);
            end.Tick(ChallengeMirror.InputTimeoutMs * 4 + 1);
            Assert.That(next.MoveNext(), Is.False);
            Assert.That(got, Is.Empty);
            Assert.That(end.AiPlaysRemote, Is.True);
            Assert.That(end.Owns(true), Is.False, "the AI plays the side to the end of the challenge");
            Send(end, 0, new ChallengeInput(ChallengeInputKind.SpendLuck, true));
            Assert.That(end.NextInput(true, got.Add, null).MoveNext(), Is.False);
            Assert.That(got, Is.Empty, "a late input changes nothing");

            TestRoutines.Drain(ChallengeNetKit.Play(session, end));
            Assert.That(session.IsAccepted, Is.True);
            Assert.That(link.Sent.Last(), Is.TypeOf<EncounterClose>());
            Assert.That(((EncounterClose)link.Sent.Last()).Result, Is.Not.Null);
        }

        [Test] public void SilentPersonOverTheNetworkGoesToTheAi()
        {
            kit = new ChallengeNetKit();
            kit.Start();
            kit.RunUntil(() => kit.Authority.AiPlaysRemote || !kit.Playing, maxFrames: 5000, person: false);
            Assert.That(kit.Authority.AiPlaysRemote, Is.True);
            Assert.That(kit.Net.Now, Is.GreaterThanOrEqualTo(ChallengeMirror.InputTimeoutMs));
            kit.RunToEnd(person: false);
            kit.AssertSameChallenge(kit.Mirror);
            Assert.That(kit.Mirror.FellBack, Is.False, "the mirror kept following: only the authority's AI decided");
        }

        [Test] public void CancelledChallengeClosesTheMirrorWithoutAResult()
        {
            kit = new ChallengeNetKit();
            kit.Start();
            kit.RunUntil(() => kit.Mirror != null && kit.Mirror.AppliedSteps >= 2);
            kit.Session.Dispose();
            kit.Frame();
            Assert.That(kit.Authority.IsClosed, Is.True);
            Assert.That(kit.Mirror.IsClosed, Is.True);
            Assert.That(kit.Mirror.Result, Is.Null);
            Assert.That(ChallengeNetKit.TakeEvents(kit.Mirror).Last().Kind, Is.EqualTo(ChallengeMirror.EventKind.Closed));
        }

        [Test] public void HostPassesOnlyTheEncounterOwnMessages()
        {
            kit = new ChallengeNetKit(authorityIsHost: false);
            kit.Start();
            kit.RunUntil(() => kit.Mirror != null && kit.Mirror.AppliedSteps >= 1, person: false);
            ChallengeMirror mirror = kit.Mirror;
            int applied = mirror.AppliedSteps;
            string id = mirror.EncounterId;

            // A bystander's forged step and input: the host ignores both.
            kit.Bystander.Send(new EncounterStep { EncounterId = id, StepSeq = applied + 1,
                Input = EncounterSetupCodec.EncodeInput(new ChallengeInput(ChallengeInputKind.Accept)), Digest = 1 });
            kit.Bystander.Send(new EncounterFallback { EncounterId = id, Reason = "forged" });
            kit.Net.Pump();
            Assert.That(mirror.AppliedSteps, Is.EqualTo(applied));
            Assert.That(mirror.FellBack, Is.False);
            Assert.That(kit.Authority.AiPlaysRemote, Is.False, "the bystander is not the encounter's participant");

            kit.RunToEnd();
            kit.AssertSameChallenge(mirror);
            Assert.That(kit.Authority.AiPlaysRemote, Is.False);
        }

        [Test] public void OpenFromAMachineNotPlayingTheTurnIgnored()
        {
            // The host's own turn (no lease out): a client's EncounterOpen is not passed on.
            kit = new ChallengeNetKit(authorityIsHost: false, hostMayOpen: peer => peer == SessionTestKit.HostPeer);
            kit.Start();
            for (int i = 0; i < 10; i++) kit.Frame();
            Assert.That(kit.HostView.Shown, Is.Empty);
            Assert.That(kit.Host.Find(kit.Authority.EncounterId), Is.Null);
        }

        [Test] public void MirrorThatCannotBeShownGoesToTheAi()
        {
            kit = new ChallengeNetKit();
            kit.GuestView.Answer = MirrorShow.Busy;
            kit.Start();
            kit.RunUntil(() => kit.Guest.Find(kit.Authority.EncounterId) != null);
            ChallengeMirror mirror = kit.Guest.Find(kit.Authority.EncounterId);
            kit.Frame();
            Assert.That(kit.GuestView.Shown, Is.Empty, "busy: it waits for the popup");
            Assert.That(kit.Authority.AiPlaysRemote, Is.False);

            kit.GuestView.Answer = MirrorShow.Unavailable;
            kit.Frame();
            Assert.That(kit.Authority.AiPlaysRemote, Is.True, "no popup here: the authority's AI takes the side");
            kit.RunToEnd();
            Assert.That(kit.Session.IsAccepted, Is.True);
            Assert.That(mirror.IsClosed, Is.False, "an abandoned mirror is let go");
            Assert.That(kit.Guest.Find(kit.Authority.EncounterId), Is.Null);
        }

        [Test] public void PersonNotConnectedAtTheOpenIsLeftToTheAi()
        {
            // Until S18b nothing resends the open on a return: a person not connected now would never see it.
            kit = new ChallengeNetKit();
            kit.Net.Net.DropConnection(new NetPeerId(2));
            kit.Net.Pump();
            Assert.That(kit.Net.Host.IsConnected(new NetPeerId(2)), Is.False);
            BattleChallengeSession session = kit.Fixture.CreateParts(new SeededTokenRoller(ChallengeNetKit.Seed).Roll).Session;
            Assert.That(kit.Host.Reaches("b"), Is.False);
            Assert.That(kit.Host.StartAuthority(session, ChallengeNetKit.Setup(), "b"), Is.Null, "no live challenge: the AI decides");
            Assert.That(kit.Host.Reaches("a"), Is.True, "the host itself");
        }

        [Test] public void PersonWhoLeftTheMatchGoesToTheAiAtOnce()
        {
            kit = new ChallengeNetKit();
            kit.Start();
            kit.RunUntil(() => kit.Mirror != null && kit.Mirror.AppliedSteps >= 1, person: false);
            kit.Net.Host.Kick(new NetPeerId(2), "bye");
            Assert.That(kit.Authority.AiPlaysRemote, Is.True, "a seat that is gone never answers: no pause, no timer");
            kit.RunUntil(() => !kit.Playing, person: false);
            Assert.That(kit.Session.IsAccepted, Is.True);
            Assert.That(kit.Net.Now, Is.LessThan(ChallengeMirror.InputTimeoutMs));
        }

        [Test] public void EncounterOfAnAuthorityThatLeftClosesForTheOthers()
        {
            kit = new ChallengeNetKit(authorityIsHost: false);
            kit.Start();
            kit.RunUntil(() => kit.Mirror != null && kit.Mirror.AppliedSteps >= 1, person: false);
            ChallengeMirror mirror = kit.Mirror;
            kit.Net.Host.Kick(new NetPeerId(2), "bye");
            Assert.That(mirror.IsClosed, Is.True, "nobody else would close it");
            Assert.That(mirror.Result, Is.Null);
            Assert.That(ChallengeNetKit.TakeEvents(mirror).Last().Kind, Is.EqualTo(ChallengeMirror.EventKind.Closed));
        }

        [Test] public void RemoteParticipantIsTheOnePersonElsewhere()
        {
            var remote = new Game.Players.PlayerSetupData { PlayerId = "b", Control = Game.Players.PlayerControl.RemoteHuman };
            var local = new Game.Players.PlayerSetupData { PlayerId = "a", Control = Game.Players.PlayerControl.LocalHuman };
            var ai = new Game.Players.PlayerSetupData { PlayerId = "c", Control = Game.Players.PlayerControl.Ai };
            var other = new Game.Players.PlayerSetupData { PlayerId = "d", Control = Game.Players.PlayerControl.RemoteHuman };
            Assert.That(ChallengeMirror.RemoteParticipant(local, remote), Is.EqualTo("b"));
            Assert.That(ChallengeMirror.RemoteParticipant(remote, ai), Is.EqualTo("b"));
            Assert.That(ChallengeMirror.RemoteParticipant(local, ai), Is.Null, "offline sides: no live challenge");
            Assert.That(ChallengeMirror.RemoteParticipant(remote, other), Is.Null, "two people elsewhere: not this stage's");
        }

        private static void Send(ChallengeMirror end, int seq, ChallengeInput input) =>
            end.Receive(new EncounterInput { EncounterId = end.EncounterId, InputSeq = seq, Input = EncounterSetupCodec.EncodeInput(input) });

        internal sealed class RecordingLink : IEncounterLink
        {
            public readonly List<INetMessage> Sent = new List<INetMessage>();
            public bool Connected = true;
            public void Send(INetMessage message) => Sent.Add(message);
            public bool IsConnected(string playerId) => Connected;
        }
    }
}
#endif
