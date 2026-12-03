#if UNITY_EDITOR
using System;
using System.Text;
using Game.Map;
using Game.Multiplayer;
using Game.Players;
using Game.Saves;
using Game.Turns;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Game.EditorTools
{
    // S12 §4 step 6, in a running online match (Play Mode): the open world is captured, applied in place and captured
    // again; the save payloads (without savedUtc and summary) must be equal. Then RepeatCount more applies, one per frame
    // (Destroy in Play Mode takes effect at the end of a frame): the scene's objects and the subscribers of the world events
    // must not grow. Everything goes to the log. Run it on this machine's own turn: a snapshot is captured with the
    // acting player's perspective, and another player's turn is not confirmed here.
    internal static class VerifyInPlaceApply
    {
        private const string MenuPath = "Tools/Multiplayer/Verify In-Place Apply";
        private const int RepeatCount = 50;

        [MenuItem(MenuPath, true)]
        private static bool CanRun() => Application.isPlaying && NetMatchContext.IsOnline;

        [MenuItem(MenuPath)]
        private static void Run() => new Verification().Start();

        // One run's state, held by its update callback (no static state between runs).
        private sealed class Verification
        {
            private readonly StringBuilder report = new StringBuilder("[MP] Verify In-Place Apply\n");
            private bool payloadEqual;
            private Counts start;
            private int applied;
            private int lastFrame;

            public void Start()
            {
                try
                {
                    GameTurnController turns = SceneTurns();
                    string before = Payload(Capture(turns));
                    ApplyOnce(turns);
                    string after = Payload(Capture(turns));
                    payloadEqual = before == after;
                    report.AppendLine("payload before/after: " + (payloadEqual ? "EQUAL" : "DIFFERENT")
                        + " (" + before.Length + " / " + after.Length + " chars)");
                    if (!payloadEqual) report.AppendLine("first difference at " + FirstDifference(before, after));
                    applied = -1;   // the first count waits one frame: the first apply's objects are destroyed by then
                    lastFrame = Time.frameCount;
                    EditorApplication.update += Step;
                }
                catch (Exception ex) { Fail(ex); }
            }

            // One apply per frame; the counts are read one frame after the first and one frame after the last apply.
            private void Step()
            {
                if (!Application.isPlaying) { Fail(new InvalidOperationException("Play Mode ended.")); return; }
                if (Time.frameCount == lastFrame) return;
                lastFrame = Time.frameCount;
                try
                {
                    if (applied < 0) { start = Counts.Read(); applied = 0; }
                    if (applied < RepeatCount) { ApplyOnce(SceneTurns()); applied++; return; }
                    Finish(Counts.Read());
                }
                catch (Exception ex) { Fail(ex); }
            }

            private void Finish(Counts end)
            {
                EditorApplication.update -= Step;
                report.AppendLine("after " + RepeatCount + " applies:");
                report.AppendLine("  Transform objects        " + start.Transforms + " -> " + end.Transforms);
                report.AppendLine("  VisibilityChanged        " + start.Visibility + " -> " + end.Visibility);
                report.AppendLine("  ArmyRelocated            " + start.Relocated + " -> " + end.Relocated);
                report.AppendLine("  BuildingDestroyed        " + start.Destroyed + " -> " + end.Destroyed);
                bool stable = end.Transforms <= start.Transforms && end.Visibility <= start.Visibility
                    && end.Relocated <= start.Relocated && end.Destroyed <= start.Destroyed;
                report.AppendLine(payloadEqual && stable ? "RESULT: PASS" : "RESULT: FAIL");
                if (payloadEqual && stable) Debug.Log(report.ToString());
                else Debug.LogError(report.ToString());
            }

            private void Fail(Exception ex)
            {
                EditorApplication.update -= Step;
                report.AppendLine("RESULT: FAIL — " + ex.Message);
                Debug.LogError(report.ToString());
                Debug.LogException(ex);
            }
        }

        private static GameTurnController SceneTurns() => Object.FindAnyObjectByType<GameTurnController>()
            ?? throw new InvalidOperationException("There is no match scene.");

        // The open world as the turn's own snapshot: a turn waiting for its confirmation keeps that phase.
        private static MatchSnapshotEnvelope Capture(GameTurnController turns)
        {
            SnapshotPhase phase = turns.Phase == StrategicTurnPhase.AwaitingConfirmation
                ? SnapshotPhase.AwaitingConfirmation : SnapshotPhase.Settled;
            return MatchSnapshotService.Capture(phase, null);
        }

        // The same world back into the open scene: no new canon number (the last applied one), the host's flag so the
        // duplicate filter lets it through, the right to act as it stands. It must complete in place.
        private static void ApplyOnce(GameTurnController turns)
        {
            if (!MatchSnapshotApplier.CanApplyInPlace(out string why)) throw new InvalidOperationException("Cannot apply now: " + why);
            MatchSnapshotEnvelope e = Capture(turns);
            e.CanonSeq = MatchSnapshotService.LastAppliedCanonSeq;
            bool mayAct = turns.CurrentPlayer != null && turns.CurrentPlayer.IsHuman && LocalSeat.Is(turns.CurrentPlayer);
            MatchSnapshotApplier.ApplyInPlace(e, mayAct, MatchSaveValidation.Settled, hostRollback: true);
            if (MatchSnapshotService.IsApplying) throw new InvalidOperationException("The apply did not complete in place.");
        }

        private static string Payload(MatchSnapshotEnvelope e) =>
            MatchSaveCodec.ReadEnvelope(e.SaveBytes)?.payload ?? throw new InvalidOperationException("No save payload.");

        private static int FirstDifference(string a, string b)
        {
            int n = Math.Min(a.Length, b.Length);
            for (int i = 0; i < n; i++) if (a[i] != b[i]) return i;
            return n;
        }

        private struct Counts
        {
            public int Transforms, Visibility, Relocated, Destroyed;

            public static Counts Read() => new Counts
            {
                Transforms = Object.FindObjectsByType<Transform>(FindObjectsInactive.Include).Length,
                Visibility = Subscribers(typeof(VisionSystem), nameof(VisionSystem.VisibilityChanged)),
                Relocated = Subscribers(typeof(ArmyRegistry), nameof(ArmyRegistry.ArmyRelocated)),
                Destroyed = Subscribers(typeof(BuildingRegistry), nameof(BuildingRegistry.BuildingDestroyed)),
            };

            private static int Subscribers(Type type, string eventName)
            {
                var field = type.GetField(eventName, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                return field?.GetValue(null) is Delegate d ? d.GetInvocationList().Length : 0;
            }
        }
    }
}
#endif
