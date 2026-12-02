#if UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using System.Reflection;
using Game.Core;
using Game.Multiplayer;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S10a: the checks on receipt of a snapshot (Protocol.md §5) on a real captured match: the host "host" receives
    // the snapshot of the remote human "human"'s turn. Native fixture: MatchSaveTestWorld.
    public sealed class SnapshotEnvelopeTests : MatchSaveTestWorld
    {
        private static readonly PropertyInfo LastApplied = typeof(MatchSnapshotService).GetProperty(nameof(MatchSnapshotService.LastAppliedCanonSeq));

        private MatchSnapshotEnvelope Envelope(long canonSeq)
        {
            CaptureFile();
            AddLocalViewerForRemoteTurn();
            NetMatchContext.Begin(GameSession.MatchId, "host", null, isHost: true);
            var e = MatchSnapshotService.Capture(SnapshotPhase.Settled, "human", config, outgoingMap, outgoingTurns, outgoingSelection);
            Assert.That(e.MatchId, Is.EqualTo("native-file-match"));
            Assert.That(e.PerspectivePlayerId, Is.EqualTo("human"));
            Assert.That(e.SchemaHash, Is.EqualTo(MatchSaveSchema.Hash));
            Assert.That(e.CanonSeq, Is.Zero, "Only the host numbers canons (S10b).");
            e.CanonSeq = canonSeq;
            return e;
        }

        private static MatchSnapshotEnvelope Copy(MatchSnapshotEnvelope e, Action<MatchSnapshotEnvelope> change)
        {
            var copy = MatchSnapshotEnvelope.FromDto(e.ToDto());
            copy.Sha256 = (byte[])e.Sha256.Clone();
            change(copy);
            return copy;
        }

        private static void SetLastApplied(long seq) => LastApplied.GetSetMethod(true).Invoke(null, new object[] { seq });

        private MatchSnapshotService.AcceptResult Accept(MatchSnapshotEnvelope e, out IMatchRestoreSource source, bool hostRollback = false) =>
            MatchSnapshotService.TryAccept(e, MatchSaveValidation.Settled, config, out source, out _, hostRollback);

        [TearDown]
        public void EndOnlineMatch()
        {
            SetLastApplied(0);
            NetMatchContext.End();
        }

        [Test]
        public void DuplicateIgnored()
        {
            var e = Envelope(5);
            SetLastApplied(5);
            Assert.That(Accept(e, out var source), Is.EqualTo(MatchSnapshotService.AcceptResult.IgnoredDuplicate));
            Assert.That(source, Is.Null);
            Assert.That(Accept(Copy(e, c => c.CanonSeq = 4), out _), Is.EqualTo(MatchSnapshotService.AcceptResult.IgnoredDuplicate));
        }

        [Test]
        public void HostRollbackSkipsDuplicateFilter()
        {
            var e = Envelope(5);
            SetLastApplied(5);
            Assert.That(Accept(e, out var source, hostRollback: true), Is.EqualTo(MatchSnapshotService.AcceptResult.Accepted));
            Assert.That(source.Turn.CurrentPlayerId, Is.EqualTo("human"));
            Assert.That(source.Players.Single(p => p.PlayerId == "host").Control, Is.EqualTo(PlayerControl.LocalHuman));
            Assert.That(source.Players.Single(p => p.PlayerId == "human").Control, Is.EqualTo(PlayerControl.RemoteHuman));
            Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.EqualTo(5), "Acceptance applies nothing (S10b moves the number).");
            Assert.That(Accept(e, out _), Is.EqualTo(MatchSnapshotService.AcceptResult.IgnoredDuplicate));
        }

        [Test]
        public void HostRollbackStillChecksHash()
        {
            var e = Envelope(5);
            SetLastApplied(5);
            var damaged = Copy(e, c => c.Sha256[0] ^= 0xFF);
            Assert.That(Accept(damaged, out var source, hostRollback: true), Is.EqualTo(MatchSnapshotService.AcceptResult.Rejected));
            Assert.That(source, Is.Null);
        }

        [Test]
        public void WrongMatchOrHashRejected()
        {
            var e = Envelope(6);
            Assert.That(Accept(e, out _), Is.EqualTo(MatchSnapshotService.AcceptResult.Accepted));
            Assert.That(Accept(Copy(e, c => c.MatchId = "another-match"), out _), Is.EqualTo(MatchSnapshotService.AcceptResult.Rejected));
            Assert.That(Accept(Copy(e, c => c.SchemaHash = MatchSaveSchema.LegacyV2Hash), out _),
                Is.EqualTo(MatchSnapshotService.AcceptResult.Rejected), "The legacy readable structure is for offline files only.");
            Assert.That(Accept(Copy(e, c => c.Sha256[31] ^= 1), out _), Is.EqualTo(MatchSnapshotService.AcceptResult.Rejected));
            Assert.That(Accept(Copy(e, c => c.SaveBytes = c.SaveBytes.Take(c.SaveBytes.Length - 1).ToArray()), out _),
                Is.EqualTo(MatchSnapshotService.AcceptResult.Rejected));
        }

        [Test]
        public void PerspectiveMismatchRejected()
        {
            var e = Envelope(6);
            Assert.That(MatchSnapshotService.TryAccept(Copy(e, c => c.PerspectivePlayerId = "host"), MatchSaveValidation.Settled, config,
                out var source, out string error), Is.EqualTo(MatchSnapshotService.AcceptResult.Rejected));
            Assert.That(source, Is.Null);
            Assert.That(error, Is.Not.Empty);
        }
    }
}
#endif
