#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S11a: the host's checks of a handed-in turn (Protocol.md §3.4 п. 2) on a decoded snapshot stub — one test per reason.
    public sealed class TurnLeaseRulesTests
    {
        private static readonly NetPeerId Holder = new NetPeerId(2);
        private static readonly byte[] Layout = { 1, 2, 3 };
        private LeaseRecord lease;
        private TurnSubmitted msg;
        private StubRestoreSource decoded;
        private byte[] layoutHash;

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "a", null, isHost: true);
            lease = new LeaseRecord
            {
                LeaseId = "L1", PlayerId = "b", BaseCanonSeq = 5, Round = 3, CurrentPlayerIndex = 1,
                PlayerOrder = new[] { "a", "b" }, LayoutHash = (byte[])Layout.Clone(), PlayerIds = new[] { "a", "b", "c" },
                EliminatedBefore = new[] { "c" },
            };
            msg = new TurnSubmitted
            {
                LeaseId = "L1", SubmissionId = "s1", BaseCanonSeq = 5,
                Envelope = OnlineTurnTestKit.Envelope(0, "b", SnapshotPhase.Settled).ToDto(),
            };
            decoded = new StubRestoreSource
            {
                MatchId = OnlineTurnTestKit.MatchId,
                Players = new List<PlayerSetupData> { Player("a"), Player("b"), Eliminated("c") },
                Turn = new GameTurnState { Round = 3, PlayerOrder = new[] { "a", "b" }, CurrentPlayerIndex = 1 },
            };
            layoutHash = (byte[])Layout.Clone();
        }

        [TearDown] public void TearDown() => NetMatchContext.End();

        private static PlayerSetupData Player(string id) => new PlayerSetupData { PlayerId = id };
        private static PlayerSetupData Eliminated(string id) => new PlayerSetupData { PlayerId = id, IsEliminated = true };

        private LeaseRejectReason? Validate(NetPeerId? sender = null) =>
            TurnLeaseRules.Validate(lease, msg, sender ?? Holder, Holder, decoded, layoutHash);

        [Test] public void MatchingSubmissionIsAccepted() => Assert.That(Validate(), Is.Null);

        [Test] public void WrongLease()
        {
            msg.LeaseId = "L0";
            Assert.That(Validate(), Is.EqualTo(LeaseRejectReason.WrongLease));
            Assert.That(TurnLeaseRules.Validate(null, msg, Holder, Holder, decoded, layoutHash), Is.EqualTo(LeaseRejectReason.WrongLease));
        }

        [Test] public void WrongSender()
        {
            Assert.That(Validate(new NetPeerId(3)), Is.EqualTo(LeaseRejectReason.WrongSender));
            Assert.That(TurnLeaseRules.Validate(lease, msg, NetPeerId.None, NetPeerId.None, decoded, layoutHash),
                Is.EqualTo(LeaseRejectReason.WrongSender), "an unknown holder peer accepts nobody");
        }

        [Test] public void WrongBase()
        {
            msg.BaseCanonSeq = 4;
            Assert.That(Validate(), Is.EqualTo(LeaseRejectReason.WrongBase));
        }

        [Test] public void WrongPhase()
        {
            msg.Envelope = OnlineTurnTestKit.Envelope(0, "b", SnapshotPhase.AwaitingConfirmation).ToDto();
            Assert.That(Validate(), Is.EqualTo(LeaseRejectReason.WrongPhase));
        }

        [Test] public void WrongPerspective()
        {
            msg.Envelope = OnlineTurnTestKit.Envelope(0, "a", SnapshotPhase.Settled).ToDto();
            Assert.That(Validate(), Is.EqualTo(LeaseRejectReason.WrongPerspective));
        }

        // S11b: a Final hand-in is taken only when it needs the relaxed check — one or no participant left, or the holder
        // itself fell — from a start canon with two or more living, and nobody eliminated before lives again.
        [Test] public void FinalAcceptedWhenOneParticipantIsLeftOrTheHolderFell()
        {
            msg.Final = true;
            decoded.Players[0].IsEliminated = true;
            decoded.Players[2].IsEliminated = true;
            Assert.That(Validate(), Is.Null, "b is the sole survivor");
            SetUp();
            msg.Final = true;
            lease.PlayerIds = new[] { "a", "b", "c", "d" };
            decoded.Players = new List<PlayerSetupData> { Player("a"), Player("b"), Player("c"), Player("d") };
            decoded.Players[1].IsEliminated = true;
            decoded.Players[2].IsEliminated = true;
            Assert.That(Validate(), Is.Null, "the holder fell, a and d go on");
        }

        [Test] public void FinalRejectedWithoutReason()
        {
            var cases = new List<(string, Action)>
            {
                ("two still living", () => { }),
                ("eliminated before lives again", () =>
                {
                    decoded.Players[0].IsEliminated = true;
                    decoded.Players[2].IsEliminated = false;
                }),
                ("start canon had one living", () =>
                {
                    lease.EliminatedBefore = new[] { "a", "c" };
                    decoded.Players[0].IsEliminated = true;
                    decoded.Players[2].IsEliminated = true;
                }),
            };
            foreach ((string name, Action spoil) in cases)
            {
                SetUp();
                msg.Final = true;
                spoil();
                Assert.That(Validate(), Is.EqualTo(LeaseRejectReason.StateMismatch), name);
            }
        }

        // Elimination is final: an ordinary hand-in where a player eliminated in the start canon lives again is refused too.
        [Test] public void EliminatedPlayerLivingAgainRejected()
        {
            decoded.Players[2].IsEliminated = false;
            Assert.That(Validate(), Is.EqualTo(LeaseRejectReason.StateMismatch));
        }

        // The relaxed check never relaxes who hands in: the sender and the acting participant are the lease's.
        [Test] public void FinalRejectsWrongActor()
        {
            msg.Final = true;
            decoded.Players[0].IsEliminated = true;
            decoded.Players[2].IsEliminated = true;
            Assert.That(Validate(new NetPeerId(3)), Is.EqualTo(LeaseRejectReason.WrongSender));
            msg.Envelope = OnlineTurnTestKit.Envelope(0, "a", SnapshotPhase.Settled).ToDto();
            Assert.That(Validate(), Is.EqualTo(LeaseRejectReason.WrongPerspective));
        }

        // Every difference between the decoded snapshot and the start canon is a StateMismatch.
        [Test] public void StateMismatch()
        {
            var cases = new List<(string, Action)>
            {
                ("envelope match", () => { var e = OnlineTurnTestKit.Envelope(0, "b", SnapshotPhase.Settled); e.MatchId = "other"; msg.Envelope = e.ToDto(); }),
                ("decoded match", () => decoded.MatchId = "other"),
                ("missing player", () => decoded.Players = new List<PlayerSetupData> { Player("a"), Player("b") }),
                ("extra player", () => decoded.Players = new List<PlayerSetupData> { Player("a"), Player("b"), Player("c"), Player("d") }),
                ("replaced player", () => decoded.Players = new List<PlayerSetupData> { Player("a"), Player("b"), Player("d") }),
                ("round", () => decoded.Turn.Round = 4),
                ("order", () => decoded.Turn.PlayerOrder = new[] { "b", "a" }),
                ("index", () => decoded.Turn.CurrentPlayerIndex = 0),
                ("layout", () => layoutHash = new byte[] { 9 }),
                ("no layout", () => layoutHash = null),
                ("no snapshot", () => decoded = null),
            };
            foreach ((string name, Action spoil) in cases)
            {
                SetUp();
                spoil();
                Assert.That(Validate(), Is.EqualTo(LeaseRejectReason.StateMismatch), name);
            }
        }
    }
}
#endif
