#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using Game.Campaign;
using Game.Core;
using Game.Map;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.Turns;

namespace Game.EditorTests
{
    // S10b: a turn authority that only records what it is told (shared by the resume, restore and lifetime tests).
    // S11a: it also records turn starts and answers End Turn as told. S11b: eliminations, the end of the match, automatic
    // hand-ins; IsLeaseHolderClient as told.
    internal sealed class RecordingTurnAuthority : ITurnAuthority
    {
        public readonly List<GameTurnController> Attached = new List<GameTurnController>();
        public readonly List<GameTurnController> Detached = new List<GameTurnController>();
        public readonly List<Exception> Failures = new List<Exception>();
        public readonly List<PlayerSetupData> TurnsStarted = new List<PlayerSetupData>();
        public bool TakesFailures;
        public bool SubmitResult;                            // TrySubmitLocalTurn's answer
        public string SubmitReason;
        public int Submissions;
        public int Notes;                                    // state of its own that must outlive a controller swap
        public MatchSessionStage? StageAtCompletion;
        public bool PendingAtCompletion;
        public SnapshotPhase? CompletedPhase;
        public bool LeaseHolderClient;
        public readonly List<bool> AutoSubmits = new List<bool>();
        public readonly List<PlayerSetupData> Eliminated = new List<PlayerSetupData>();
        public readonly List<PlayerSetupData> Winners = new List<PlayerSetupData>();   // one entry per OnMatchFinished

        public void OnHumanTurnStarting(PlayerSetupData player) { }
        public void OnTurnStarted(PlayerSetupData player) => TurnsStarted.Add(player);
        public bool TrySubmitLocalTurn(PlayerSetupData player, out string reason)
        {
            Submissions++;
            reason = SubmitReason;
            return SubmitResult;
        }
        public Exception ThrowOnCompleted;                  // a listener's own error after the completed restore
        public void OnRestoreCompleted(SnapshotPhase phase)
        {
            StageAtCompletion = GameSession.Stage;
            PendingAtCompletion = GameSession.PendingRestore != null;
            CompletedPhase = phase;
            if (ThrowOnCompleted != null) throw ThrowOnCompleted;
        }
        public bool OnRestoreFailed(Exception error) { Failures.Add(error); return TakesFailures; }
        public bool IsLeaseHolderClient => LeaseHolderClient;
        public DecisionContext DecisionContext;              // CurrentDecisionContext as told (S13b)
        public DecisionContext CurrentDecisionContext => DecisionContext;
        public void RequestAutoSubmit(bool final) => AutoSubmits.Add(final);
        public void OnPlayerEliminated(PlayerSetupData player) => Eliminated.Add(player);
        public void OnMatchFinished(PlayerSetupData winner) => Winners.Add(winner);
        public void Attach(GameTurnController turns) => Attached.Add(turns);
        public void Detach(GameTurnController turns) => Detached.Add(turns);
    }

    // S11a: the coordinator's snapshots without a scene. Apply and RestoreHostCanon only record unless TracksApply is set;
    // then they behave like the scene reload as far as the canon numbers go: an incoming snapshot passes the S10a
    // duplicate filter (CanonSeq <= LastAppliedCanonSeq → ignored, no restore) and starts an apply (BeginApply, S10b);
    // the host's rollback skips the filter. The test ends the restore by calling OnRestoreCompleted / OnRestoreFailed.
    // S11b: the final map — capture as told (CaptureFinalWith), checks as told (FinalValid), applies recorded (and started
    // like the scene's ApplyFinalByReload when TracksApply is set).
    internal sealed class FakeMatchSnapshots : IMatchSnapshots
    {
        private readonly Action<MatchSnapshotEnvelope, bool> onApply;
        public readonly List<MatchSnapshotEnvelope> Applied = new List<MatchSnapshotEnvelope>();
        public readonly List<MatchSnapshotEnvelope> HostRestores = new List<MatchSnapshotEnvelope>();
        public readonly List<MatchSnapshotEnvelope> IgnoredDuplicates = new List<MatchSnapshotEnvelope>();
        public bool TracksApply;
        // The decoded world of an envelope; null = the envelope fails its checks.
        public Func<MatchSnapshotEnvelope, IMatchRestoreSource> Decode = e => null;
        public Func<SnapshotPhase, string, MatchSnapshotEnvelope> CaptureWith =
            (phase, holder) => throw new InvalidOperationException("No capture in this test.");
        public readonly List<MatchSaveValidation> CaptureValidations = new List<MatchSaveValidation>();
        public Func<string, FinalSnapshotDto> CaptureFinalWith =
            perspective => throw new InvalidOperationException("No final capture in this test.");
        public int FinalCaptures;
        public Func<MatchFinished, bool> FinalValid = m => true;
        public readonly List<MatchFinished> FinalsApplied = new List<MatchFinished>();

        public FakeMatchSnapshots(Action<MatchSnapshotEnvelope, bool> onApply = null) => this.onApply = onApply;

        public MatchSnapshotEnvelope Capture(SnapshotPhase phase, string leaseHolderPlayerId, MatchSaveValidation validation)
        {
            CaptureValidations.Add(validation);
            return CaptureWith(phase, leaseHolderPlayerId);
        }

        public FinalSnapshotDto CaptureFinal(string perspectivePlayerId)
        {
            FinalCaptures++;
            return CaptureFinalWith(perspectivePlayerId);
        }

        public MatchSnapshotService.AcceptResult CheckFinal(MatchFinished m, out string error)
        {
            bool valid = FinalValid(m);
            error = valid ? null : "fake: invalid result";
            return valid ? MatchSnapshotService.AcceptResult.Accepted : MatchSnapshotService.AcceptResult.Rejected;
        }

        public void ApplyFinal(MatchFinished m)
        {
            FinalsApplied.Add(m);
            if (TracksApply) MatchSnapshotService.BeginApplyFinal();
        }

        public MatchSnapshotService.AcceptResult Check(MatchSnapshotEnvelope e, MatchSaveValidation validation,
            out IMatchRestoreSource source, out string error)
        {
            source = Decode(e);
            error = source == null ? "fake: unreadable" : null;
            return source == null ? MatchSnapshotService.AcceptResult.Rejected : MatchSnapshotService.AcceptResult.Accepted;
        }

        public void Apply(MatchSnapshotEnvelope e, bool mayAct, MatchSaveValidation validation)
        {
            if (TracksApply && e.CanonSeq <= MatchSnapshotService.LastAppliedCanonSeq) { IgnoredDuplicates.Add(e); return; }
            Applied.Add(e);
            onApply?.Invoke(e, mayAct);
            if (TracksApply) MatchSnapshotService.BeginApply(e.CanonSeq);
        }

        public void RestoreHostCanon(MatchSnapshotEnvelope e)
        {
            HostRestores.Add(e);
            if (TracksApply) MatchSnapshotService.BeginApply(e.CanonSeq);
        }
    }

    // A decoded snapshot for the lease checks: only what TurnLeaseRules and the lease grant read.
    internal sealed class StubRestoreSource : IMatchRestoreSource
    {
        public string MatchId { get; set; }
        public bool RewardsEligible => false;
        public IReadOnlyList<PlayerSetupData> Players { get; set; }
        public CampaignMatchContext CampaignContext => null;
        public HexMapLayout Map { get; set; } = new HexMapLayout();
        public GameTurnState Turn { get; set; }
        public MatchIdentityState Identity => null;
        public void Validate(GameConfig config) => throw new NotSupportedException();
        public void RestoreWorld(HexMap map) => throw new NotSupportedException();
        public void RestoreKnowledge() => throw new NotSupportedException();
        public void RestorePresentation(HexSelectionController selection) => throw new NotSupportedException();
    }

    internal static class OnlineTurnTestKit
    {
        public const string MatchId = "online-match";

        // An envelope for the routing tests: its bytes are never decoded (the apply is a recording stub).
        public static MatchSnapshotEnvelope Envelope(long seq) => new MatchSnapshotEnvelope
        {
            MatchId = MatchId, CanonSeq = seq, Phase = SnapshotPhase.AwaitingConfirmation, PerspectivePlayerId = "a",
            SchemaHash = new string('a', 64), Sha256 = new byte[32], SaveBytes = new byte[] { 1, 2, 3 },
        };

        // Everything the host sends a client about the turns and the match goes into the list (Of<T> reads one type).
        public static void Record(ClientSession client, List<INetMessage> into)
        {
            client.Subscribe<LeaseGranted>((m, from) => into.Add(m));
            client.Subscribe<TurnAccepted>((m, from) => into.Add(m));
            client.Subscribe<TurnRejected>((m, from) => into.Add(m));
            client.Subscribe<CanonUpdate>((m, from) => into.Add(m));
            client.Subscribe<TurnStarted>((m, from) => into.Add(m));
            client.Subscribe<MatchAborted>((m, from) => into.Add(m));
            client.Subscribe<PlayerEliminated>((m, from) => into.Add(m));
            client.Subscribe<MatchFinished>((m, from) => into.Add(m));
            client.Subscribe<FeedBatch>((m, from) => into.Add(m));
        }

        public static List<T> Of<T>(List<INetMessage> messages) => messages.OfType<T>().ToList();

        // A restore failure as the scene reports it (the coordinator logs the exception; the test expects that log).
        public static bool FailRestore(OnlineTurnCoordinator coordinator, string text)
        {
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Exception,
                new System.Text.RegularExpressions.Regex(System.Text.RegularExpressions.Regex.Escape(text)));
            return coordinator.OnRestoreFailed(new InvalidOperationException(text));
        }

        // The same, as the turn of a given player in a given phase.
        public static MatchSnapshotEnvelope Envelope(long seq, string current, SnapshotPhase phase)
        {
            MatchSnapshotEnvelope e = Envelope(seq);
            e.PerspectivePlayerId = current;
            e.Phase = phase;
            return e;
        }
    }
}
#endif
