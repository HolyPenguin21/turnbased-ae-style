#if UNITY_INCLUDE_TESTS
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Combat;
using Game.Multiplayer;
using Game.Net;
using Game.Units;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S15b: a live challenge between two machines on one LoopbackNetwork (SessionTestKit). Players: "a" on the host
    // (the attacker), "b" on client 2 (the defender), "c" on client 3 (a bystander). The authority runs the challenge as
    // its popup does (Play); the person at the mirror acts as the mirror popup lets them (Act). The units and tactics are
    // ChallengeInputReplayTests.Fixture's; a mirror rebuilds through Build (by default the fixture again on the setup's
    // seed and pools).
    internal sealed class ChallengeNetKit : IDisposable
    {
        public const int Seed = 42;
        public const long FrameMs = 16;

        internal sealed class RecordingView : IEncounterView
        {
            public readonly List<ChallengeMirror> Shown = new List<ChallengeMirror>();
            public MirrorShow Answer = MirrorShow.Shown;

            public MirrorShow Show(ChallengeMirror mirror)
            {
                if (Answer == MirrorShow.Shown) Shown.Add(mirror);
                return Answer;
            }
        }

        public readonly ChallengeInputReplayTests.Fixture Fixture = new ChallengeInputReplayTests.Fixture();
        public readonly SessionTestKit Net = new SessionTestKit();
        public readonly ClientSession Client, Bystander;
        public readonly RecordingView HostView = new RecordingView(), GuestView = new RecordingView();
        public readonly bool AuthorityIsHost;
        public EncounterChannel Host, Guest;
        public Func<ChallengeSetup, BuiltChallenge> Build;

        public BattleChallengeSession Session;
        public ChallengeMirror Authority;
        public readonly List<ChallengeInput> Submitted = new List<ChallengeInput>();
        private TestRoutines.Frames play;
        private int actedAt = -1;
        private ChallengeMirror actedOn;

        public ChallengeNetKit(bool authorityIsHost = true, bool guestDesync = false)
        {
            AuthorityIsHost = authorityIsHost;
            NetMatchContext.End();
            Client = Net.Join(2);
            Bystander = Net.Join(3);
            NetMatchContext.Begin("m", "a", new Dictionary<string, NetPeerId>
                { { "a", SessionTestKit.HostPeer }, { "b", new NetPeerId(2) }, { "c", new NetPeerId(3) } }, isHost: true);
            Build = s => Parts(s.Seed, s.DefenderPool);
            Host = new EncounterChannel(Net.Host, null, () => null, localPlayerId: () => "a", view: HostView,
                debugDesync: false, build: s => Build(s));
            Guest = NewGuest(guestDesync);
        }

        public EncounterChannel NewGuest(bool desync = false) => new EncounterChannel(null, Client, () => null,
            localPlayerId: () => "b", view: GuestView, debugDesync: desync, build: s => Build(s));

        public BuiltChallenge Parts(int seed, int defenderPool)
        {
            var parts = Fixture.CreateParts(new SeededTokenRoller(seed).Roll, defenderPool);
            return new BuiltChallenge { Session = parts.Session, Attacker = parts.Attacker, Defender = parts.Defender, Title = "test" };
        }

        public static ChallengeSetup Setup() => new ChallengeSetup
        {
            Mode = (int)BattleChallengeMode.GroundCombat, AttackerUnit = new byte[0], DefenderUnit = new byte[0],
            AttackerOwnerId = "a", DefenderOwnerId = "b", AttackerPool = 4, DefenderPool = 3, AttackerLuck = 3, DefenderLuck = 3,
            TacticsCritical = true, AttackerTactics = new byte[0], DefenderTactics = new byte[0], Seed = Seed,
        };

        // The side decided at the mirror: the defender ("b") when the host plays the turn, else the attacker ("a").
        public bool RemoteSide => AuthorityIsHost;
        public EncounterChannel AuthorityChannel => AuthorityIsHost ? Host : Guest;
        public RecordingView MirrorView => AuthorityIsHost ? GuestView : HostView;
        public ChallengeMirror Mirror => MirrorView.Shown.LastOrDefault();

        // The machine playing the turn opens the challenge and starts its popup's run.
        public void Start()
        {
            Session = Fixture.CreateParts(new SeededTokenRoller(Seed).Roll).Session;
            Authority = AuthorityChannel.StartAuthority(Session, Setup(), AuthorityIsHost ? "b" : "a");
            play = new TestRoutines.Frames(Play(Session, Authority));
        }

        // A side decided elsewhere still has something to decide (the popup asks the same, with a hero for Luck).
        public static bool HasDecision(BattleChallengeSession s, bool side) => s.CanSpend(side) || s.HasTactic(side);

        // The authority's popup: the remote side's inputs from the mirror (IChallengeInputSource) while it owns the side,
        // the AI otherwise; the turn order, Roll and Accept are its own.
        public static IEnumerator Play(BattleChallengeSession s, IChallengeInputSource source)
        {
            s.Execute(new ChallengeInput(ChallengeInputKind.Roll));
            while (s.Execute(new ChallengeInput(ChallengeInputKind.BeginDecisionTurn)) is var turn && turn.Accepted)
            {
                bool side = turn.DefenderTurn;
                bool ended = false;
                while (!ended && source.Owns(side) && HasDecision(s, side))
                {
                    bool got = false;
                    ChallengeInput input = default;
                    yield return source.NextInput(side, i => { input = i; got = true; }, () => s.IsCancelled);
                    if (!got) break;
                    if (input.Kind == ChallengeInputKind.EndDecisionTurn) ended = true;
                    else s.Execute(input);
                }
                if (!ended && !source.Owns(side)) AiTurn(s, side);
                s.Execute(new ChallengeInput(ChallengeInputKind.EndDecisionTurn, side));
            }
            s.Execute(new ChallengeInput(ChallengeInputKind.Accept));
        }

        // The AI's part of one decision turn, as BattleChallengeSession.ResolveAiDecisions plays it.
        private static void AiTurn(BattleChallengeSession s, bool side)
        {
            while (s.ShouldAiSpend(side) && s.Execute(new ChallengeInput(ChallengeInputKind.SpendLuck, side)) is var spend && spend.Accepted)
                if (!AiLuckSpendPolicy.ContinuesAfterReroll(side, spend.RerolledHit)) break;
            CardData tactic = s.ChooseAiTactic(side);
            if (tactic != null) s.Execute(new ChallengeInput(ChallengeInputKind.PlayTactic, side, tactic.RuntimeId));
        }

        // The person at the mirror, once per step: a Luck spend on a miss (once), then the first playable tactic with the
        // end of the turn, or the end of the turn.
        public void Act(ChallengeMirror m)
        {
            if (m != actedOn) { actedOn = m; actedAt = -1; }   // a new popup: what the old one sent may be lost
            if (m == null || !m.Interactive || !(m.OpenTurn is bool side) || !m.OwnsSide(side) || m.AppliedSteps == actedAt) return;
            BattleChallengeSession s = m.Session;
            if (!HasDecision(s, side)) return;
            actedAt = m.AppliedSteps;
            ChallengeInput input;
            if (s.CanSpend(side) && s.HasMiss(side) && !Submitted.Any(i => i.Kind == ChallengeInputKind.SpendLuck))
                input = new ChallengeInput(ChallengeInputKind.SpendLuck, side);
            else
            {
                UnitData unit = side ? m.Built.Defender : m.Built.Attacker;
                CardData card = unit.Owner.Tactics.Cards.FirstOrDefault(c => s.CanPlayTactic(side, c));
                input = card != null ? new ChallengeInput(ChallengeInputKind.PlayTactic, side, card.RuntimeId)
                    : new ChallengeInput(ChallengeInputKind.EndDecisionTurn, side);
            }
            Submitted.Add(input);
            m.Submit(input);
            if (input.Kind != ChallengeInputKind.PlayTactic) return;
            // A slotted tactic goes with Accept, as the popup's Accept sends them.
            input = new ChallengeInput(ChallengeInputKind.EndDecisionTurn, side);
            Submitted.Add(input);
            m.Submit(input);
        }

        public bool Playing => play != null && !play.Done;

        // One frame on both machines: the authority's popup, the network, the channels' ticks, the person.
        public void Frame(bool person = true)
        {
            Net.Now += FrameMs;
            play?.Step();
            Net.Pump();
            Host.Tick(Net.Now);
            Guest.Tick(Net.Now);
            Net.Pump();
            if (person) Act(Mirror);
        }

        public void RunUntil(Func<bool> done, int maxFrames = 3000, bool person = true)
        {
            for (int i = 0; i < maxFrames; i++)
            {
                if (done()) return;
                Frame(person);
            }
            ChallengeMirror m = Mirror;
            Assert.Fail("The challenge did not get there in " + maxFrames + " frames. Authority: steps "
                + Authority?.Journal.Count + ", paused " + Authority?.Paused + ", AI " + Authority?.AiPlaysRemote
                + "; mirror: applied " + m?.AppliedSteps + ", interactive " + m?.Interactive + ", turn " + m?.OpenTurn
                + ", fell back " + m?.FellBack + "; submitted " + Submitted.Count + ".");
        }

        public void RunToEnd(bool person = true)
        {
            RunUntil(() => !Playing, person: person);
            Frame(person);
        }

        // Both ends agree: the mirror holds the authority's result and every step.
        public void AssertSameChallenge(ChallengeMirror mirror)
        {
            Assert.That(Session.IsAccepted, Is.True);
            Assert.That(Authority.IsClosed, Is.True);
            Assert.That(mirror.IsClosed, Is.True, "the authority's close reached the mirror");
            Assert.That(mirror.Result.HasValue, Is.True);
            BattleChallengeRollResult expected = Session.ToRollResult(), got = mirror.Result.Value;
            Assert.That(got.AttackerTokens, Is.EqualTo(expected.AttackerTokens));
            Assert.That(got.DefenderTokens, Is.EqualTo(expected.DefenderTokens));
            Assert.That((got.AttackerLuckRemaining, got.DefenderLuckRemaining, got.AttackerModifier, got.DefenderModifier),
                Is.EqualTo((expected.AttackerLuckRemaining, expected.DefenderLuckRemaining, expected.AttackerModifier, expected.DefenderModifier)));
        }

        public static List<ChallengeMirror.Event> TakeEvents(ChallengeMirror mirror)
        {
            var events = new List<ChallengeMirror.Event>();
            while (mirror.TryTakeEvent(out ChallengeMirror.Event e)) events.Add(e);
            return events;
        }

        public List<ChallengeInput> JournalInputs() => Authority.Journal.Snapshot(Authority.Journal.Count)
            .Select(e => EncounterSetupCodec.DecodeInput(e.Input)).ToList();

        public void Dispose()
        {
            Host.Dispose();
            Guest.Dispose();
            NetMatchContext.End();
        }
    }
}
#endif
