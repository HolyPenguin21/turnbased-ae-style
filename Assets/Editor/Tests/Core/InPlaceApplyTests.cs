#if UNITY_INCLUDE_TESTS
using System;
using System.Text.RegularExpressions;
using Game.Core;
using Game.Map;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.Turns;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Game.EditorTests
{
    // S12: a snapshot applied in the open scene (MatchSnapshotApplier) on a real captured match, and its fallback to the
    // reload. The outgoing world of MatchSaveTestWorld is the open scene; a reload is recorded (and, where the test needs
    // it, finished through the real scene owner on a fresh scene). Native fixture: MatchSaveTestWorld.
    public sealed class InPlaceApplyTests : MatchSaveTestWorld
    {
        private RecordingTurnAuthority authority;
        private int loads;

        [TearDown] public void EndOnlineMatch()
        {
            TurnAuthoritySlot.Clear();
            NetMatchContext.End();
        }

        // The host's running match on the remote human's turn and the host's own canon of it.
        private MatchSnapshotEnvelope RunningHostMatch()
        {
            CaptureFile();
            AddLocalViewerForRemoteTurn();
            NetMatchContext.Begin(GameSession.MatchId, "host", null, isHost: true);
            MatchSnapshotEnvelope e = MatchSnapshotService.PublishCanon(MatchSnapshotService.Capture(SnapshotPhase.Settled,
                "human", config, outgoingMap, outgoingTurns, outgoingSelection));
            authority = new RecordingTurnAuthority();
            TurnAuthoritySlot.Set(authority);
            outgoingTurns.TurnAuthority = authority;
            GameSession.MarkRunning();
            loads = 0;
            return e;
        }

        // The authority ends the apply once the restore is complete (the coordinator does it in OnRestoreCompleted).
        private void AssertCompleted()
        {
            Assert.That(authority.Failures, Is.Empty);
            Assert.That(authority.CompletedPhase, Is.EqualTo(SnapshotPhase.Settled), "OnRestoreCompleted");
            Assert.That(MatchSnapshotService.IsApplyingInPlace, Is.False);
            MatchSnapshotService.EndApply(true);
            authority.CompletedPhase = null;
        }

        private InPlaceApplyScene OpenScene(Action afterReset = null) => new InPlaceApplyScene
        {
            Config = config, Map = outgoingMap, Turns = outgoingTurns, Selection = outgoingSelection, AfterReset = afterReset,
            Reload = (e, mayAct, validation, hostRollback) =>
                MatchSnapshotService.ApplyByReload(e, mayAct, validation, hostRollback, config, () => loads++),
        };

        private static Action FailOnce(Action<IMatchRestoreSource> seen = null)
        {
            bool failed = false;
            return () =>
            {
                seen?.Invoke(GameSession.PendingRestore);
                if (failed) return;
                failed = true;
                throw new InvalidOperationException("injected after the reset");
            };
        }

        // The loaded scene the fallback asked for: the production scene owner restores the prepared source.
        private GameTurnController FinishReload()
        {
            Assert.That(GameSession.PendingRestore, Is.Not.Null, "the fallback prepared the restore");
            CitadelSetupController setup = PrepareScene(GameSession.PendingRestore, out _, out GameTurnController turns, out _);
            turns.TurnAuthority = authority;
            Assert.That(RestoreThroughSceneOwner(setup), Is.True, GameSession.SetupError);
            return turns;
        }

        [Test] public void InPlaceApplyRestoresTheSameWorld()
        {
            MatchSnapshotEnvelope e = RunningHostMatch();
            PlayerRoot[] before = PlayerRootRegistry.Roots();
            long generation = GameSession.Generation;
            MatchSnapshotApplier.ApplyInPlace(e, false, MatchSaveValidation.Settled, false, OpenScene());

            Assert.That(loads, Is.Zero, "no reload");
            Assert.That(authority.Attached, Has.Member(outgoingTurns), "the new picture is attached");
            AssertCompleted();
            Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.EqualTo(e.CanonSeq));
            Assert.That(GameSession.Generation, Is.GreaterThan(generation), "the outgoing world's coroutines end");
            Assert.That(GameSession.PendingRestore, Is.Null);
            Assert.That(outgoingTurns.CurrentPlayer.PlayerId, Is.EqualTo("human"));
            Assert.That(VisionSystem.CurrentViewer.PlayerId, Is.EqualTo("host"));
            Assert.That(ArmyRegistry.At(Home), Is.Not.Empty, "the restored army");
            PlayerRoot[] after = PlayerRootRegistry.Roots();
            Assert.That(after.Length, Is.EqualTo(before.Length));
            foreach (PlayerRoot root in before) Assert.That(root == null, Is.True, "the outgoing roots are destroyed");
// (The payload comparison needs the local actor's turn: the tool Verify In-Place Apply, in Unity.)
            Assert.That(ArmyRegistry.At(Hidden), Is.Not.Empty, "the observed army");
            Assert.That(HexEventRegistry.FindAt(Home)?.Skipped, Is.True, "the skipped event");
        }

        // S14b: the turn feed's picture goes with the outgoing world (a canon, the host's rollback, the final map), before
        // the map's markers it stands over.
        [Test] public void TheTurnFeedPictureIsResetWithTheOutgoingWorld()
        {
            CaptureFile();
            var feedObject = new GameObject("turn feed");
            try
            {
                var feed = feedObject.AddComponent<TurnFeedPresenter>();
                InPlaceApplyScene scene = OpenScene();
                scene.Feed = feed;
                var order = new System.Collections.Generic.List<IMatchSceneReset>(MatchSnapshotApplier.ResetOrder(scene));
                Assert.That(order.IndexOf(feed), Is.GreaterThanOrEqualTo(0));
                Assert.That(order.IndexOf(feed), Is.LessThan(order.IndexOf(outgoingSelection)));
            }
            finally { UnityEngine.Object.DestroyImmediate(feedObject); }
        }

        // An error after the completed restore (a listener of OnRestoreCompleted) is not a failed restore: the world is the
        // snapshot's, a reload would restore and complete it a second time.
        [Test] public void ErrorAfterTheCompletedRestoreKeepsTheWorld()
        {
            MatchSnapshotEnvelope e = RunningHostMatch();
            authority.ThrowOnCompleted = new InvalidOperationException("listener after the restore");
            LogAssert.Expect(LogType.Exception, new Regex("listener after the restore"));
            MatchSnapshotApplier.ApplyInPlace(e, false, MatchSaveValidation.Settled, true, OpenScene());

            Assert.That(loads, Is.Zero, "no reload");
            Assert.That(GameSession.PendingRestore, Is.Null, "nothing prepared again");
            Assert.That(GameSession.Stage, Is.EqualTo(MatchSessionStage.Running));
            Assert.That(outgoingTurns.CurrentPlayer.PlayerId, Is.EqualTo("human"));
            AssertCompleted();
        }

        // A failure after the reset falls back to the reload, which decodes the envelope again (a source is consumed
        // once) with the same mode and the same right to act.
        [Test] public void FallbackRedecodes()
        {
            MatchSnapshotEnvelope e = RunningHostMatch();
            IMatchRestoreSource first = null;
            LogAssert.Expect(LogType.Exception, new Regex("injected after the reset"));
            MatchSnapshotApplier.ApplyInPlace(e, false, MatchSaveValidation.Settled, false,
                OpenScene(FailOnce(source => first = source)));

            Assert.That(first, Is.Not.Null, "the in-place apply decoded and prepared it");
            Assert.That(loads, Is.EqualTo(1), "the reload got the envelope");
            Assert.That(GameSession.PendingRestore, Is.Not.Null.And.Not.SameAs(first), "decoded anew");
            Assert.That(GameSession.PendingResumeValidation, Is.EqualTo(MatchSaveValidation.Settled));
            Assert.That(GameSession.PendingResumeMayAct, Is.False);
            Assert.That(MatchSnapshotService.IsApplying, Is.True, "the reload's apply is under way");
            Assert.That(MatchSnapshotService.IsApplyingInPlace, Is.False);
            Assert.That(authority.Failures, Is.Empty, "the fallback is not a failure");
            Assert.That(authority.CompletedPhase, Is.Null);
        }

        // The host's return to its own canon (RestoreHostCanon: no duplicate filter) completes in place and through the
        // fallback; the same envelope without the flag stays a duplicate.
        [Test] public void HostRollbackInPlaceAndFallback()
        {
            MatchSnapshotEnvelope e = RunningHostMatch();
            MatchSnapshotApplier.ApplyInPlace(e, false, MatchSaveValidation.Settled, false, OpenScene());
            AssertCompleted();
            Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.EqualTo(e.CanonSeq));

            // (a) in place.
            MatchSnapshotApplier.ApplyInPlace(e, false, MatchSaveValidation.Settled, true, OpenScene());
            Assert.That(loads, Is.Zero);
            AssertCompleted();

            // (b) a failure after the reset: the fallback keeps the flag, the loaded scene completes the return.
            LogAssert.Expect(LogType.Exception, new Regex("injected after the reset"));
            MatchSnapshotApplier.ApplyInPlace(e, false, MatchSaveValidation.Settled, true, OpenScene(FailOnce()));
            Assert.That(loads, Is.EqualTo(1), "the duplicate filter did not stop the host's return");
            GameTurnController loaded = FinishReload();
            AssertCompleted();
            Assert.That(MatchSnapshotService.LastAppliedCanonSeq, Is.EqualTo(e.CanonSeq));

            // The same envelope as an incoming snapshot: a duplicate, nothing is touched.
            long generation = GameSession.Generation;
            InPlaceApplyScene scene = OpenScene();
            scene.Turns = loaded;
            Assert.That(MatchSnapshotService.TryAccept(e, MatchSaveValidation.Settled, config, out _, out _),
                Is.EqualTo(MatchSnapshotService.AcceptResult.IgnoredDuplicate));
            MatchSnapshotApplier.ApplyInPlace(e, false, MatchSaveValidation.Settled, false, scene);
            Assert.That(GameSession.Generation, Is.EqualTo(generation), "no reset");
            Assert.That(authority.CompletedPhase, Is.Null);
            Assert.That(MatchSnapshotService.IsApplying, Is.False, "neither path took it");
        }
    }
}
#endif
