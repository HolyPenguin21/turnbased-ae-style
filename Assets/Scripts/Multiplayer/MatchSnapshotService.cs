using System;
using System.Linq;
using Game.Core;
using Game.Map;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.Turns;
using Object = UnityEngine.Object;

namespace Game.Multiplayer
{
    // The game side of SnapshotEnvelopeDto (Docs/Multiplayer/Protocol.md §5). PerspectivePlayerId is the saved
    // CurrentViewerId (always the current player), not this machine's viewer and not a right to act.
    public sealed class MatchSnapshotEnvelope
    {
        public string MatchId;
        public long CanonSeq;                 // only the host numbers canons; 0 in a TurnSubmitted
        public SnapshotPhase Phase;
        public string PerspectivePlayerId;
        public string LeaseHolderPlayerId;    // null for the host's own and AI turns
        public string SchemaHash;
        public byte[] Sha256;                 // of the uncompressed SaveBytes
        public byte[] SaveBytes;              // MatchSaveCodec.Capture: the ordinary save format

        public SnapshotEnvelopeDto ToDto() => new SnapshotEnvelopeDto
        {
            MatchId = MatchId, CanonSeq = CanonSeq, Phase = (SnapshotPhaseByte)Phase,
            PerspectivePlayerId = PerspectivePlayerId, LeaseHolderPlayerId = LeaseHolderPlayerId,
            SchemaHash = SchemaHash, Sha256 = Sha256, SaveBytes = SaveBytes,
        };

        public static MatchSnapshotEnvelope FromDto(SnapshotEnvelopeDto d) => new MatchSnapshotEnvelope
        {
            MatchId = d.MatchId, CanonSeq = d.CanonSeq, Phase = (SnapshotPhase)d.Phase,
            PerspectivePlayerId = d.PerspectivePlayerId, LeaseHolderPlayerId = d.LeaseHolderPlayerId,
            SchemaHash = d.SchemaHash, Sha256 = d.Sha256, SaveBytes = d.SaveBytes,
        };
    }

    // Snapshots of an online match on the existing save code: capture, packing and the checks on receipt (S10a).
    // Applying a snapshot, canon numbering and publication come with S10b.
    public static class MatchSnapshotService
    {
        public enum AcceptResult { Accepted, IgnoredDuplicate, Rejected }

        // The last canon this machine applied; 0 = none yet. S10b sets it after a completed restore and clears it
        // with the session (NetMatchContext.End).
        public static long LastAppliedCanonSeq { get; private set; }

        // A snapshot of the match in the current scene with the current player's perspective. CanonSeq stays 0: only the
        // host numbers canons (PublishCanon, S10b). VisionSystem.CurrentViewer is not changed.
        public static MatchSnapshotEnvelope Capture(SnapshotPhase phase, string leaseHolderPlayerId)
        {
            // The scene owners of a slot save (MatchSaveApplication); the configuration is the turn controller's.
            var turns = SceneTurns() ?? throw new InvalidOperationException("There is no match scene to capture.");
            PlayerSetupData current = CurrentOf(turns);
            return Pack(phase, leaseHolderPlayerId, current, MatchSaveApplication.CaptureScene(turns, phase, current));
        }

        // Explicit owners: a world that is not the active scene (tests build one inactive).
        internal static MatchSnapshotEnvelope Capture(SnapshotPhase phase, string leaseHolderPlayerId, GameConfig config,
            HexMap map, GameTurnController turns, HexSelectionController selection)
        {
            PlayerSetupData current = CurrentOf(turns);
            return Pack(phase, leaseHolderPlayerId, current,
                MatchSaveCodec.Capture(config, map, turns, selection, phase, perspective: current));
        }

        private static PlayerSetupData CurrentOf(GameTurnController turns)
        {
            PlayerSetupData current = turns != null ? turns.CurrentPlayer : null;
            return current ?? throw new InvalidOperationException("The match has no current player.");
        }

        private static MatchSnapshotEnvelope Pack(SnapshotPhase phase, string leaseHolderPlayerId, PlayerSetupData current, byte[] bytes) =>
            new MatchSnapshotEnvelope
            {
                MatchId = GameSession.MatchId, CanonSeq = 0, Phase = phase,
                PerspectivePlayerId = current.PlayerId, LeaseHolderPlayerId = leaseHolderPlayerId,
                SchemaHash = MatchSaveSchema.Hash, Sha256 = MatchSaveCodec.Sha256(bytes), SaveBytes = bytes,
            };

        // The checks of Protocol.md §5 in their order. Accepted: source is the decoded snapshot with the online roles
        // already set (OnlineControlMapper); nothing is applied. hostRollback = true only for the host's explicit return
        // of its own world to its own canon (S10b RestoreHostCanon): the duplicate filter is skipped, every other check
        // stays. Incoming snapshots always pass false.
        public static AcceptResult TryAccept(MatchSnapshotEnvelope e, MatchSaveValidation validation,
            out IMatchRestoreSource source, out string error, bool hostRollback = false) =>
            TryAccept(e, validation, SceneConfiguration(), out source, out error, hostRollback);

        internal static AcceptResult TryAccept(MatchSnapshotEnvelope e, MatchSaveValidation validation, GameConfig config,
            out IMatchRestoreSource source, out string error, bool hostRollback = false)
        {
            source = null;
            error = null;
            if (e == null) return Reject("No snapshot.", out error);
            // A duplicate or an older canon is ignored quietly: asking for the canon again would loop after a return.
            if (!hostRollback && e.CanonSeq <= LastAppliedCanonSeq) return AcceptResult.IgnoredDuplicate;
            if (!NetMatchContext.IsOnline || e.MatchId != NetMatchContext.MatchId)
                return Reject("The snapshot belongs to another match.", out error);
            // Strictly the current structure: the legacy readable hash is for offline files only (Protocol.md §2).
            if (e.SchemaHash != MatchSaveSchema.Hash) return Reject("The snapshot has another save structure.", out error);
            if (e.SaveBytes == null || e.Sha256 == null || !MatchSaveCodec.Sha256(e.SaveBytes).SequenceEqual(e.Sha256))
                return Reject("The snapshot checksum does not match.", out error);
            if (config == null) return Reject("No game configuration to read the snapshot.", out error);
            IMatchRestoreSource decoded;
            try { decoded = MatchSaveCodec.Decode(e.SaveBytes, config, validation); }
            catch (Exception ex) { return Reject("The snapshot cannot be read: " + ex.Message, out error); }
            if (decoded.MatchId != e.MatchId || decoded.Turn.CurrentPlayerId != e.PerspectivePlayerId)
                return Reject("The snapshot's match or current player differs from its envelope.", out error);
            OnlineControlMapper.Apply(decoded.Players, NetMatchContext.LocalPlayerId);
            source = decoded;
            return AcceptResult.Accepted;   // LastAppliedCanonSeq moves only after the restore completes (S10b)
        }

        private static GameTurnController SceneTurns() => Object.FindAnyObjectByType<GameTurnController>();

        private static GameConfig SceneConfiguration()
        {
            var turns = SceneTurns();
            return turns != null ? turns.SaveConfiguration : null;
        }

        private static AcceptResult Reject(string reason, out string error)
        {
            error = reason;
            return AcceptResult.Rejected;
        }
    }
}
