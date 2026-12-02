#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using Game.Core;
using Game.Multiplayer;
using Game.Players;
using Game.Turns;

namespace Game.EditorTests
{
    // S10b: a turn authority that only records what it is told (shared by the resume, restore and lifetime tests).
    internal sealed class RecordingTurnAuthority : ITurnAuthority
    {
        public readonly List<GameTurnController> Attached = new List<GameTurnController>();
        public readonly List<GameTurnController> Detached = new List<GameTurnController>();
        public readonly List<Exception> Failures = new List<Exception>();
        public bool TakesFailures;
        public int Notes;                                    // state of its own that must outlive a controller swap
        public MatchSessionStage? StageAtCompletion;
        public bool PendingAtCompletion;
        public SnapshotPhase? CompletedPhase;

        public void OnHumanTurnStarting(PlayerSetupData player) { }
        public void OnRestoreCompleted(SnapshotPhase phase)
        {
            StageAtCompletion = GameSession.Stage;
            PendingAtCompletion = GameSession.PendingRestore != null;
            CompletedPhase = phase;
        }
        public bool OnRestoreFailed(Exception error) { Failures.Add(error); return TakesFailures; }
        public void Attach(GameTurnController turns) => Attached.Add(turns);
        public void Detach(GameTurnController turns) => Detached.Add(turns);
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
    }
}
#endif
