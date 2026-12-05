using System;
using System.Diagnostics;
using System.Linq;
using Game.Core;
using Game.Map;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.Turns;
using Game.UI;
using UnityEngine;
using Debug = UnityEngine.Debug;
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

    // Snapshots of an online match on the existing save code: capture, packing and the checks on receipt (S10a);
    // canon numbering, publication and applying a snapshot by reloading the scene (S10b); the choice of the way to
    // apply — in the open scene (MatchSnapshotApplier, S12) or by reloading it. Its state lives with the network
    // session: a reload for a canon keeps it, NetMatchContext.End clears it (ResetSession).
    public static class MatchSnapshotService
    {
        public enum AcceptResult { Accepted, IgnoredDuplicate, Rejected }

        private static long lastSeq;          // host: the last reserved canon number
        private static long pendingSeq;       // the canon being applied; 0 = none
        private static long lastRejectedSeq;  // the last incoming canon that failed its checks (asked for once)
        private static bool finalPending;     // the finished match's map is being applied (S11b; it has no canon number)
        private static long applyStartedAt;   // Stopwatch timestamp of the apply in progress (development builds' log)
        private static string applyPath;      // how it is applied: ByReload or MatchSnapshotApplier.InPlace
        private static int inPlaceDepth;      // > 0 while an in-place apply runs (a synchronous call, S12)

        // The last canon this machine applied; 0 = none yet. Set after a completed restore (EndApply), cleared with the
        // session (NetMatchContext.End).
        public static long LastAppliedCanonSeq { get; private set; }

        // Host: the last canon, accepted and restored (what a returning player gets and a save writes). Null on a client.
        public static MatchSnapshotEnvelope LastPublished { get; private set; }

        // An apply was started (in place or by reload, a canon or the final map) and neither OnRestoreCompleted nor
        // OnRestoreFailed has come yet.
        public static bool IsApplying => pendingSeq != 0 || finalPending;

        // Protocol.md §5, the one duplicate rule of incoming snapshots: not newer than the last applied canon. The coordinator
        // asks it on receipt, before anything changes; TryAccept repeats it at the apply (a reload falling back from an
        // in-place apply passes it again: the canon being applied is not "applied" until EndApply).
        public static bool IsStaleCanon(long canonSeq) => canonSeq <= LastAppliedCanonSeq;

        // The canon whose apply is under way; 0 = none (or the final map, which has no number).
        public static long ApplyingCanonSeq => pendingSeq;

        // An in-place apply is running in this call stack (S12): like a scene load for a canon, nothing may leave the
        // scene in the middle of it (OnlineTurnCoordinator.TryEnd waits).
        public static bool IsApplyingInPlace => inPlaceDepth > 0;

        // Development and support switch (S12): 1 = every snapshot is applied by reloading the scene.
        internal const string DebugReloadApplyKey = "mp.debug.reloadApply";
        private static bool ReloadForced => PlayerPrefs.GetInt(DebugReloadApplyKey) == 1;

        // The one way every snapshot of the coordinator is applied: in the open scene (falling back to a reload when it
        // cannot or fails), or always by reload under DebugReloadApplyKey. Both paths keep the mode and the flag;
        // hostRollback: only RestoreHostCanon passes true.
        public static void Apply(MatchSnapshotEnvelope e, bool mayAct,
            MatchSaveValidation validation = MatchSaveValidation.Settled, bool hostRollback = false)
        {
            if (ReloadForced) ApplyByReload(e, mayAct, validation, hostRollback);
            else MatchSnapshotApplier.ApplyInPlace(e, mayAct, validation, hostRollback);
        }

        // The finished match's map (S11b) by the same choice.
        public static void ApplyFinal(MatchFinished m)
        {
            if (ReloadForced) ApplyFinalByReload(m);
            else MatchSnapshotApplier.ApplyFinalInPlace(m);
        }

        // Host only: the next canon number; LastPublished does not change (a submitted turn becomes the canon only after
        // its restore, S11a).
        public static long ReserveCanonSeq()
        {
            RequireHost();
            return ++lastSeq;
        }

        // Host only: e becomes the canon; e.CanonSeq was reserved and is newer than the current canon.
        public static void CommitCanon(MatchSnapshotEnvelope e)
        {
            RequireHost();
            if (e == null) throw new ArgumentNullException(nameof(e));
            if (e.CanonSeq <= 0 || e.CanonSeq > lastSeq || (LastPublished != null && e.CanonSeq <= LastPublished.CanonSeq))
                throw new InvalidOperationException("Canon " + e.CanonSeq + " was not reserved after the current canon.");
            LastPublished = e;
        }

        // A snapshot of the host's own current world (already the canon): reserve and commit at once.
        public static MatchSnapshotEnvelope PublishCanon(MatchSnapshotEnvelope e)
        {
            if (e == null) throw new ArgumentNullException(nameof(e));
            e.CanonSeq = ReserveCanonSeq();
            CommitCanon(e);
            return e;
        }

        // Applies a snapshot by loading the Game scene again: the fallback of the in-place apply and the forced path
        // (DebugReloadApplyKey). The envelope's bytes are decoded anew with the given validation on every call (a restore
        // source is consumed once). Never throws: a failure after the envelope's checks (the preparation here, the
        // restore in the scene) reaches the turn authority's OnRestoreFailed. hostRollback: only RestoreHostCanon passes true.
        public static void ApplyByReload(MatchSnapshotEnvelope e, bool mayAct,
            MatchSaveValidation validation = MatchSaveValidation.Settled, bool hostRollback = false) =>
            ApplyByReload(e, mayAct, validation, hostRollback, SceneConfiguration(), LoadGameScene);

        // Explicit configuration and scene load (tests record the load).
        internal static void ApplyByReload(MatchSnapshotEnvelope e, bool mayAct, MatchSaveValidation validation,
            bool hostRollback, GameConfig config, Action loadScene)
        {
            if (!TryAcceptForApply(e, validation, config, hostRollback, out IMatchRestoreSource source)) return;
            BeginApply(e.CanonSeq);
            StartTiming(ByReload);
            PrepareAndReload(source, config, e.Phase, mayAct, validation, "canon " + e.CanonSeq, loadScene);
        }

        // The prepared restore of an accepted source and the reload of the Game scene (canons and the final map); a failed
        // preparation reaches the authority's OnRestoreFailed (the scene is not loaded).
        private static void PrepareAndReload(IMatchRestoreSource source, GameConfig config, SnapshotPhase phase, bool mayAct,
            MatchSaveValidation validation, string what, Action loadScene)
        {
            if (!GameSession.TryPrepareRestore(source, config, out string error, phase, mayAct, validation))
            {
                ReportFailure(new InvalidOperationException(error));
                return;
            }
            Debug.Log("[MP] Applying " + what + " by reloading the scene");
            loadScene();
        }

        private static void LoadGameScene() => SceneLoadCurtain.LoadScene(SceneNames.Game, null);

        // Host only: an explicit return of its own world to its own published canon (a regranted lease, a failed apply of
        // a submitted turn, a turn timeout S18a, an AI takeover S18b), by the same choice as every apply. Skips the
        // duplicate filter: the host may already have applied this very envelope, and the return must still restore and
        // end in OnRestoreCompleted. LastPublished stays.
        public static void RestoreHostCanon(MatchSnapshotEnvelope e) =>
            Apply(e, mayAct: false, MatchSaveValidation.Settled, hostRollback: true);

        // An apply starts: the scene change must keep the online match (GameSession.ClearMatch does not end it).
        internal static void BeginApply(long canonSeq)
        {
            pendingSeq = canonSeq;
            NetMatchContext.EndsWithSession = false;
        }

        // The final map's apply starts (S11b): like BeginApply, without a canon number.
        internal static void BeginApplyFinal()
        {
            finalPending = true;
            NetMatchContext.EndsWithSession = false;
        }

        // The end of an apply: no reload is in flight any more, so the online match ends with the session again (a later
        // exit through the menu must end it; owner's answer 2026-12-02). success: the canon is this machine's last applied
        // one (Max: a host's return to an older canon never lowers it). Failure leaves LastAppliedCanonSeq:
        // the match goes on (nothing clears it until the next apply or an exit).
        internal static void EndApply(bool success)
        {
            long seq = pendingSeq;
            pendingSeq = 0;
            finalPending = false;
            NetMatchContext.EndsWithSession = true;
            LogTiming(success);
            if (!success || seq == 0) return;
            LastAppliedCanonSeq = Math.Max(LastAppliedCanonSeq, seq);
        }

        // The online state of the service: only from NetMatchContext.End.
        internal static void ResetSession()
        {
            lastSeq = 0;
            pendingSeq = 0;
            lastRejectedSeq = 0;
            finalPending = false;
            applyStartedAt = 0;
            applyPath = null;
            inPlaceDepth = 0;
            LastPublished = null;
            LastAppliedCanonSeq = 0;
        }

        internal const string ByReload = "by-reload";

        // The time from the receipt of a snapshot to the end of its restore, in development builds only (S12 step 1):
        // [MP] apply-by-reload <ms> / [MP] apply-in-place <ms>. A fallback to the reload restarts the clock.
        internal static void StartTiming(string path)
        {
            applyStartedAt = Stopwatch.GetTimestamp();
            applyPath = path;
        }

        // The in-place apply's synchronous body (MatchSnapshotApplier): entered and left in one call stack.
        internal static void EnterInPlace() => inPlaceDepth++;
        internal static void LeaveInPlace() { if (inPlaceDepth > 0) inPlaceDepth--; }

        private static void LogTiming(bool success)
        {
            long started = applyStartedAt;
            string path = applyPath;
            applyStartedAt = 0;
            applyPath = null;
            if (started == 0 || !Debug.isDebugBuild) return;
            long ms = (Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency;
            Debug.Log("[MP] apply-" + path + " " + ms + (success ? "" : " (failed)"));
        }

        // A client asks the host for its last canon (the host answers only when it has a newer one). The one sender of
        // CanonRequest: a rejected canon here, a failed restore in the coordinator.
        internal static void RequestCanon(ClientSession client, string why)
        {
            if (client == null) return;
            Debug.Log("[MP] CanonRequest (" + why + "), last applied " + LastAppliedCanonSeq);
            client.Send(new CanonRequest { LastKnownSeq = LastAppliedCanonSeq });
        }

        // The checks at the start of every apply (in place and by reload): a duplicate is dropped quietly, a rejected
        // envelope is handled (OnRejected). true: source is the accepted snapshot, nothing is applied yet.
        internal static bool TryAcceptForApply(MatchSnapshotEnvelope e, MatchSaveValidation validation, GameConfig config,
            bool hostRollback, out IMatchRestoreSource source)
        {
            AcceptResult result = TryAccept(e, validation, config, out source, out string error, hostRollback);
            if (result == AcceptResult.Rejected) OnRejected(e, error, hostRollback);
            return result == AcceptResult.Accepted;
        }

        // An envelope that failed its checks: the handling of every apply (in place and by reload).
        private static void OnRejected(MatchSnapshotEnvelope e, string error, bool hostRollback)
        {
            if (hostRollback || NetMatchContext.IsHost)
            {
                // The host never asks for a canon: its own canon (a rollback) or a handed-in turn it checked before the
                // apply failed here — the authority handles it (a handed-in turn is refused and granted again).
                Debug.LogError("[MP] " + (hostRollback ? "host rollback" : "handed-in turn") + " rejected: " + error);
                ReportFailure(new InvalidOperationException(error));
                return;
            }
            Debug.LogWarning("[MP] Canon " + (e != null ? e.CanonSeq : 0) + " rejected: " + error);
            // Asked once per canon: the host answers with its last canon, which would fail here again and again.
            if (e != null && e.CanonSeq == lastRejectedSeq) return;
            if (e != null) lastRejectedSeq = e.CanonSeq;
            RequestCanon(MultiplayerServices.Client, "rejected canon");
        }

        // A failure after the envelope's checks goes to the authority; one that nobody takes over ends the match the way
        // a failed restore in the scene does.
        private static void ReportFailure(Exception error)
        {
            if (!MatchSceneAssembly.FailReconstructionOrHandOff(error, SceneTurns(), TurnAuthoritySlot.Current))
                SceneLoadCurtain.LoadScene(SceneNames.MainMenu);
        }

        private static void RequireHost()
        {
            if (!NetMatchContext.IsHost) throw new InvalidOperationException("Only the host numbers canons.");
        }

        // A snapshot of the match in the current scene with the current player's perspective. CanonSeq stays 0: only the
        // host numbers canons (PublishCanon). VisionSystem.CurrentViewer is not changed. validation: Settled, or
        // FinalTurnSubmission for a lease holder's relaxed hand-in (S11b).
        public static MatchSnapshotEnvelope Capture(SnapshotPhase phase, string leaseHolderPlayerId,
            MatchSaveValidation validation = MatchSaveValidation.Settled)
        {
            // The scene owners of a slot save (MatchSaveApplication); the configuration is the turn controller's.
            var turns = RequireSceneTurns();
            PlayerSetupData current = CurrentOf(turns);
            return Pack(phase, leaseHolderPlayerId, current, MatchSaveApplication.CaptureScene(turns, phase, current, validation));
        }

        // Explicit owners: a world that is not the active scene (tests build one inactive).
        internal static MatchSnapshotEnvelope Capture(SnapshotPhase phase, string leaseHolderPlayerId, GameConfig config,
            HexMap map, GameTurnController turns, HexSelectionController selection,
            MatchSaveValidation validation = MatchSaveValidation.Settled)
        {
            PlayerSetupData current = CurrentOf(turns);
            return Pack(phase, leaseHolderPlayerId, current,
                MatchSaveCodec.Capture(config, map, turns, selection, phase, perspective: current, validation));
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
        // of its own world to its own canon (RestoreHostCanon): the duplicate filter is skipped, every other check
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
            if (!hostRollback && IsStaleCanon(e.CanonSeq)) return AcceptResult.IgnoredDuplicate;
            if (!TryDecode(e.MatchId, e.SchemaHash, e.Sha256, e.SaveBytes, validation, config, "snapshot",
                    out IMatchRestoreSource decoded, out error))
                return AcceptResult.Rejected;
            if (decoded.MatchId != e.MatchId || decoded.Turn.CurrentPlayerId != e.PerspectivePlayerId)
                return Reject("The snapshot's match or current player differs from its envelope.", out error);
            OnlineControlMapper.Apply(decoded.Players, NetMatchContext.LocalPlayerId);
            source = decoded;
            return AcceptResult.Accepted;   // LastAppliedCanonSeq moves only after the restore completes (EndApply)
        }

        // ---- The finished match's map (S11b, Protocol.md §3.10) ----

        // Host: the finished world in the scene as the final map, saved with the given perspective (this machine's player;
        // it may be eliminated and gives nobody a turn). Throws when the match has not finished.
        public static FinalSnapshotDto CaptureFinal(PlayerSetupData perspective)
        {
            var turns = RequireSceneTurns();
            if (perspective == null) throw new ArgumentNullException(nameof(perspective));
            return PackFinal(perspective, MatchSaveApplication.CaptureScene(turns, SnapshotPhase.Settled, perspective,
                MatchSaveValidation.FinalReview));
        }

        // Explicit owners (tests).
        internal static FinalSnapshotDto CaptureFinal(PlayerSetupData perspective, GameConfig config, HexMap map,
            GameTurnController turns, HexSelectionController selection)
        {
            if (perspective == null) throw new ArgumentNullException(nameof(perspective));
            return PackFinal(perspective, MatchSaveCodec.Capture(config, map, turns, selection, SnapshotPhase.Settled,
                perspective, MatchSaveValidation.FinalReview));
        }

        private static FinalSnapshotDto PackFinal(PlayerSetupData perspective, byte[] bytes) => new FinalSnapshotDto
        {
            PerspectivePlayerId = perspective.PlayerId, SchemaHash = MatchSaveSchema.Hash,
            Sha256 = MatchSaveCodec.Sha256(bytes), SaveBytes = bytes,
        };

        // The checks of a MatchFinished before anything is applied (Protocol.md §3.10): this online match, the current
        // structure, the checksum, a FinalReview decode (map, world and references), the round, the saved perspective,
        // the participants of this match and the result (no winner with no survivor, else the one survivor). Accepted:
        // source has the online roles set; nothing is applied. A finished map has no number: duplicates are the caller's.
        public static AcceptResult TryAcceptFinal(MatchFinished m, out IMatchRestoreSource source, out string error) =>
            TryAcceptFinal(m, SceneConfiguration(), out source, out error);

        internal static AcceptResult TryAcceptFinal(MatchFinished m, GameConfig config, out IMatchRestoreSource source, out string error)
        {
            source = null;
            error = null;
            if (m == null) return Reject("No match result.", out error);
            FinalSnapshotDto s = m.Snapshot;
            if (!TryDecode(m.MatchId, s.SchemaHash, s.Sha256, s.SaveBytes, MatchSaveValidation.FinalReview, config, "final map",
                    out IMatchRestoreSource decoded, out error))
                return AcceptResult.Rejected;
            if (decoded.MatchId != m.MatchId || decoded.Turn.Round != m.Round)
                return Reject("The final map's match or round differs from its result.", out error);
            if (!(decoded is MatchFileRestoreSource file) || file.PerspectivePlayerId != s.PerspectivePlayerId)
                return Reject("The final map's perspective differs from its result.", out error);
            if (GameSession.Players != null && !decoded.Players.Select(p => p.PlayerId)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .SequenceEqual(GameSession.Players.Select(p => p.PlayerId).OrderBy(id => id, StringComparer.Ordinal)))
                return Reject("The final map's participants differ from this match.", out error);
            PlayerSetupData[] living = decoded.Players.Where(p => !p.IsEliminated).ToArray();
            string winner = living.Length == 1 ? living[0].PlayerId : null;
            if (living.Length > 1 || winner != (string.IsNullOrEmpty(m.WinnerPlayerId) ? null : m.WinnerPlayerId))
                return Reject("The final map does not show the announced result.", out error);
            OnlineControlMapper.Apply(decoded.Players, NetMatchContext.LocalPlayerId);
            source = decoded;
            return AcceptResult.Accepted;
        }

        // Applies a finished match's map by loading the Game scene again (the in-place path, MatchSnapshotApplier, keeps
        // the same contract): checked anew (a restore source is consumed once), FinalReview all the way, no turn, no canon
        // number — LastAppliedCanonSeq stays. Never throws: a failure reaches the turn authority's OnRestoreFailed, a
        // completed restore its OnRestoreCompleted.
        public static void ApplyFinalByReload(MatchFinished m)
        {
            GameConfig config = SceneConfiguration();
            if (!TryBeginFinal(m, config, out IMatchRestoreSource source)) return;   // the scene is not loaded
            StartTiming(ByReload);
            PrepareAndReload(source, config, SnapshotPhase.Settled, mayAct: false, MatchSaveValidation.FinalReview, "the final map",
                LoadGameScene);
        }

        // The start of every apply of the final map: the apply begins, then its checks; a refusal is reported as a failed
        // apply (the coordinator asks for the result again within its budget). true: source is ready to be restored.
        internal static bool TryBeginFinal(MatchFinished m, GameConfig config, out IMatchRestoreSource source)
        {
            BeginApplyFinal();
            if (TryAcceptFinal(m, config, out source, out string error) == AcceptResult.Accepted) return true;
            ReportFailure(new InvalidOperationException(error));
            return false;
        }

        internal static GameTurnController SceneTurns() => Object.FindAnyObjectByType<GameTurnController>();

        private static GameTurnController RequireSceneTurns() =>
            SceneTurns() ?? throw new InvalidOperationException("There is no match scene to capture.");

        // The checks shared by a canon and the final map (Protocol.md §5, §3.10), in their order: this online match, strictly
        // the current structure (the legacy readable hash is for offline files only, Protocol.md §2), the checksum of the
        // uncompressed bytes, then the full decode in the given mode. what names the package in the refusal.
        private static bool TryDecode(string matchId, string schemaHash, byte[] sha256, byte[] bytes, MatchSaveValidation validation,
            GameConfig config, string what, out IMatchRestoreSource decoded, out string error)
        {
            decoded = null;
            error = null;
            if (!NetMatchContext.IsOnline || matchId != NetMatchContext.MatchId)
                error = "The " + what + " belongs to another match.";
            else if (schemaHash != MatchSaveSchema.Hash) error = "The " + what + " has another save structure.";
            else if (bytes == null || sha256 == null || !MatchSaveCodec.Sha256(bytes).SequenceEqual(sha256))
                error = "The " + what + " checksum does not match.";
            else if (config == null) error = "No game configuration to read the " + what + ".";
            else
            {
                try { decoded = MatchSaveCodec.Decode(bytes, config, validation); }
                catch (Exception ex) { error = "The " + what + " cannot be read: " + ex.Message; }
            }
            return error == null;
        }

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
