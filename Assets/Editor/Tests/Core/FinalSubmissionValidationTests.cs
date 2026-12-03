#if UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using Game.Core;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S11b: the relaxed check of a lease holder's last hand-in (FinalTurnSubmission) on a real captured match. Every save,
    // load and canon keeps the Settled rule (two or more living, a living human acts). Native fixture: MatchSaveTestWorld.
    public sealed class FinalSubmissionValidationTests : MatchSaveTestWorld
    {
        [TearDown] public void EndOnlineMatch() => NetMatchContext.End();

        private byte[] Capture(MatchSaveValidation validation) => MatchSaveCodec.Capture(config, outgoingMap, outgoingTurns,
            outgoingSelection, SnapshotPhase.Settled, outgoingTurns.CurrentPlayer, validation);

        [Test] public void SettledRejectsOneSurvivor()
        {
            CaptureFile();
            outgoingAi.IsEliminated = true;
            Assert.Throws<NotSupportedException>(() => Capture(MatchSaveValidation.Settled), "the offline save of a won match");
            Assert.Throws<NotSupportedException>(() => MatchSaveCodec.Capture(config, outgoingMap, outgoingTurns, outgoingSelection));
            byte[] relaxed = Capture(MatchSaveValidation.FinalTurnSubmission);
            Assert.Throws<NotSupportedException>(() => MatchSaveCodec.Decode(relaxed, config, MatchSaveValidation.Settled),
                "a load or canon of it fails");
        }

        [Test] public void FinalAcceptsCurrentSurvivor()
        {
            CaptureFile();
            outgoingAi.IsEliminated = true;
            IMatchRestoreSource source = MatchSaveCodec.Decode(Capture(MatchSaveValidation.FinalTurnSubmission), config,
                MatchSaveValidation.FinalTurnSubmission);
            Assert.That(source.Turn.CurrentPlayerId, Is.EqualTo("human"));
            Assert.That(source.Players.Single(p => !p.IsEliminated).PlayerId, Is.EqualTo("human"));
        }

        // The reaction destroyed the holder's own citadel in its turn: the holder is the acting one, the survivor wins.
        [Test] public void FinalAcceptsDefeatOfLeaseHolder()
        {
            CaptureFile();
            outgoingHuman.IsEliminated = true;
            Assert.That(outgoingTurns.CanSaveMatch(out _), Is.False, "an eliminated human never saves");
            Assert.Throws<InvalidOperationException>(() => Capture(MatchSaveValidation.Settled));
            byte[] bytes = Capture(MatchSaveValidation.FinalTurnSubmission);
            Assert.Throws<NotSupportedException>(() => MatchSaveCodec.Decode(bytes, config, MatchSaveValidation.Settled));
            IMatchRestoreSource source = MatchSaveCodec.Decode(bytes, config, MatchSaveValidation.FinalTurnSubmission);
            Assert.That(source.Turn.CurrentPlayerId, Is.EqualTo("human"));
            Assert.That(source.Players.Single(p => p.PlayerId == "human").IsEliminated, Is.True);
            Assert.That(source.Players.Single(p => !p.IsEliminated).PlayerId, Is.EqualTo("ai"), "the survivor");
        }

        // Three participants: the remote holder falls, two still live — the host takes the relaxed snapshot and the match goes on.
        [Test] public void FinalAcceptsDefeatOfLeaseHolderWithTwoLeft()
        {
            CaptureFile();
            AddLocalViewerForRemoteTurn();
            outgoingHuman.IsEliminated = true;
            NetMatchContext.Begin(GameSession.MatchId, "host", null, isHost: true);
            MatchSnapshotEnvelope e = MatchSnapshotService.Capture(SnapshotPhase.Settled, "human", config, outgoingMap,
                outgoingTurns, outgoingSelection, MatchSaveValidation.FinalTurnSubmission);
            e.CanonSeq = 3;
            Assert.That(MatchSnapshotService.TryAccept(e, MatchSaveValidation.Settled, config, out _, out _),
                Is.EqualTo(MatchSnapshotService.AcceptResult.Rejected));
            Assert.That(MatchSnapshotService.TryAccept(e, MatchSaveValidation.FinalTurnSubmission, config, out var source, out string error),
                Is.EqualTo(MatchSnapshotService.AcceptResult.Accepted), error);
            Assert.That(source.Players.Count(p => !p.IsEliminated), Is.EqualTo(2));
        }

        // The host's lease checks on the real decoded snapshot: the relaxed hand-in passes only from the holder's peer and
        // with the holder as the acting participant.
        [Test] public void FinalRejectsWrongActor()
        {
            CaptureFile();
            AddLocalViewerForRemoteTurn();
            outgoingHuman.IsEliminated = true;
            NetMatchContext.Begin(GameSession.MatchId, "host", null, isHost: true);
            MatchSnapshotEnvelope e = MatchSnapshotService.Capture(SnapshotPhase.Settled, "human", config, outgoingMap,
                outgoingTurns, outgoingSelection, MatchSaveValidation.FinalTurnSubmission);
            e.CanonSeq = 3;
            Assert.That(MatchSnapshotService.TryAccept(e, MatchSaveValidation.FinalTurnSubmission, config, out var decoded, out string error),
                Is.EqualTo(MatchSnapshotService.AcceptResult.Accepted), error);
            byte[] layout = { 1 };
            var holderPeer = new NetPeerId(2);
            LeaseRecord Lease(string holder) => new LeaseRecord
            {
                LeaseId = "L1", PlayerId = holder, BaseCanonSeq = 2, Round = decoded.Turn.Round,
                CurrentPlayerIndex = decoded.Turn.CurrentPlayerIndex, PlayerOrder = decoded.Turn.PlayerOrder, LayoutHash = layout,
                PlayerIds = decoded.Players.Select(p => p.PlayerId).ToArray(), EliminatedBefore = Array.Empty<string>(),
            };
            var msg = new TurnSubmitted { LeaseId = "L1", SubmissionId = "s1", BaseCanonSeq = 2, Final = true, Envelope = e.ToDto() };
            Assert.That(TurnLeaseRules.Validate(Lease("human"), msg, holderPeer, holderPeer, decoded, layout), Is.Null);
            Assert.That(TurnLeaseRules.Validate(Lease("human"), msg, new NetPeerId(3), holderPeer, decoded, layout),
                Is.EqualTo(LeaseRejectReason.WrongSender));
            Assert.That(TurnLeaseRules.Validate(Lease("host"), msg, holderPeer, holderPeer, decoded, layout),
                Is.EqualTo(LeaseRejectReason.WrongPerspective));
        }

        [Test] public void SchemaHashUnchanged() => new MatchSaveSchemaHashUnchangedTest().HashIsThePinnedOne();
    }
}
#endif
