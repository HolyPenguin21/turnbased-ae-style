#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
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
using static Game.EditorTests.OnlineTurnTestKit;

namespace Game.EditorTests
{
    // S12, the S11b acceptance on both apply paths: the lease holder's winning hand-in (TurnSubmitted.Final) reaches the
    // real host coordinator, which checks it and applies it into the open scene (a) in place, (b) through the fallback to
    // the reload (a failure injected after the reset; the loaded scene is the real scene owner on a fresh scene). Both
    // times the relaxed mode (FinalTurnSubmission) reaches every decode, the restore completes and exactly one
    // MatchFinished goes out. Native fixture: MatchSaveTestWorld; Loopback session.
    public sealed class FinalSubmissionApplyPathsTests : MatchSaveTestWorld
    {
        private static readonly NetPeerId HolderPeer = new NetPeerId(2);

        private SessionTestKit kit;
        private ClientSession holder;
        private OnlineTurnCoordinator host;
        private WorldSnapshots snapshots;
        private readonly List<INetMessage> toHolder = new List<INetMessage>();
        private readonly List<MatchSaveValidation> reloads = new List<MatchSaveValidation>();
        // The scene the host shows now: the outgoing one, or the loaded one after a fallback.
        private HexMap shownMap;
        private GameTurnController shownTurns;
        private HexSelectionController shownSelection;

        [TearDown] public void EndOnlineMatch()
        {
            toHolder.Clear();
            reloads.Clear();
            NetMatchContext.End();
            MultiplayerServices.Shutdown();
            TurnAuthoritySlot.Clear();
        }

        // The host's snapshots on this native world: the real checks and the real in-place apply.
        private sealed class WorldSnapshots : IMatchSnapshots
        {
            public GameConfig Config;
            public Func<InPlaceApplyScene> Scene;
            public Func<string, FinalSnapshotDto> CaptureFinalWith;
            public readonly List<MatchSaveValidation> Checks = new List<MatchSaveValidation>();
            public int FinalCaptures;

            public MatchSnapshotEnvelope Capture(SnapshotPhase phase, string leaseHolderPlayerId, MatchSaveValidation validation) =>
                throw new NotSupportedException("The host captures no turn in this test.");

            public MatchSnapshotService.AcceptResult Check(MatchSnapshotEnvelope e, MatchSaveValidation validation,
                out IMatchRestoreSource source, out string error)
            {
                Checks.Add(validation);
                return MatchSnapshotService.TryAccept(e, validation, Config, out source, out error);
            }

            public void Apply(MatchSnapshotEnvelope e, bool mayAct, MatchSaveValidation validation) =>
                MatchSnapshotApplier.ApplyInPlace(e, mayAct, validation, false, Scene());

            public void RestoreHostCanon(MatchSnapshotEnvelope e) =>
                MatchSnapshotApplier.ApplyInPlace(e, false, MatchSaveValidation.Settled, true, Scene());

            public FinalSnapshotDto CaptureFinal(string perspectivePlayerId)
            {
                FinalCaptures++;
                return CaptureFinalWith(perspectivePlayerId);
            }

            public MatchSnapshotService.AcceptResult CheckFinal(MatchFinished m, out string error)
            {
                error = null;
                return MatchSnapshotService.AcceptResult.Accepted;
            }

            public void ApplyFinal(MatchFinished m) => throw new NotSupportedException("The host applies no final map.");
        }

        private InPlaceApplyScene Scene(Action afterReset) => new InPlaceApplyScene
        {
            Config = config, Map = shownMap, Turns = shownTurns, Selection = shownSelection, AfterReset = afterReset,
            Reload = (e, mayAct, validation, hostRollback) =>
            {
                reloads.Add(validation);
                MatchSnapshotService.ApplyByReload(e, mayAct, validation, hostRollback, config, LoadScene);
            },
        };

        // The loaded Game scene: the production scene owner restores the prepared source under the coordinator.
        private void LoadScene()
        {
            CitadelSetupController setup = PrepareScene(GameSession.PendingRestore, out HexMap map, out GameTurnController turns,
                out HexSelectionController selection);
            turns.TurnAuthority = host;
            host.Attach(turns);
            shownMap = map; shownTurns = turns; shownSelection = selection;
            Assert.That(RestoreThroughSceneOwner(setup), Is.True, GameSession.SetupError);
        }

        // The host's running match on the remote human's leased turn, and the holder's winning hand-in: the AI and the
        // host have fallen in it, "human" is the one survivor.
        private TurnSubmitted LeasedTurnHandedIn(Action afterReset)
        {
            CaptureFile();
            PlayerSetupData localHost = AddLocalViewerForRemoteTurn();
            shownMap = outgoingMap; shownTurns = outgoingTurns; shownSelection = outgoingSelection;
            kit = new SessionTestKit();
            holder = kit.Join(HolderPeer.Value);
            NetMatchContext.Begin(GameSession.MatchId, "host",
                new Dictionary<string, NetPeerId> { { "host", SessionTestKit.HostPeer }, { "human", HolderPeer } }, isHost: true);
            snapshots = new WorldSnapshots
            {
                Config = config, Scene = () => Scene(afterReset),
                // The final map's own capture is FinalReviewApplyTests' (the restored test markers are not authored content).
                CaptureFinalWith = perspective => new FinalSnapshotDto
                {
                    PerspectivePlayerId = perspective, SchemaHash = new string('a', 64), Sha256 = new byte[32], SaveBytes = new byte[] { 7 },
                },
            };
            host = new OnlineTurnCoordinator(kit.Host, null, snapshots);
            NetMatchContext.UseTurnCoordinator(host);
            outgoingTurns.TurnAuthority = host;
            host.Attach(outgoingTurns);
            Record(holder, toHolder);

            MatchSnapshotEnvelope start = MatchSnapshotService.PublishCanon(MatchSnapshotService.Capture(SnapshotPhase.Settled,
                "human", config, outgoingMap, outgoingTurns, outgoingSelection));
            host.GrantLease("human", start);
            kit.Pump();

            outgoingAi.IsEliminated = true;
            localHost.IsEliminated = true;
            MatchSnapshotEnvelope handIn = MatchSnapshotService.Capture(SnapshotPhase.Settled, "human", config, outgoingMap,
                outgoingTurns, outgoingSelection, MatchSaveValidation.FinalTurnSubmission);
            outgoingAi.IsEliminated = false;
            localHost.IsEliminated = false;
            GameSession.MarkRunning();
            snapshots.Checks.Clear();
            return new TurnSubmitted
            {
                LeaseId = host.Journal.Active.LeaseId, SubmissionId = "s1", BaseCanonSeq = start.CanonSeq, Final = true,
                Envelope = handIn.ToDto(),
            };
        }

        private void HandInAndPresent(TurnSubmitted m)
        {
            holder.Send(m);
            kit.Pump();
            TurnTestKit.LateUpdate(shownTurns);
            TurnTestKit.LateUpdate(shownTurns);
            kit.Pump();
        }

        private void AssertOneResult()
        {
            Assert.That(shownTurns.IsMatchFinished, Is.True);
            Assert.That(Of<TurnAccepted>(toHolder).Single().AcceptedCanonSeq, Is.Zero, "a final hand-in is never a canon");
            MatchFinished finished = Of<MatchFinished>(toHolder).Single();
            Assert.That(finished.WinnerPlayerId, Is.EqualTo("human"));
            Assert.That(snapshots.FinalCaptures, Is.EqualTo(1));
            Assert.That(Of<TurnStarted>(toHolder), Is.Empty, "no next turn");
            Assert.That(MatchSnapshotService.IsApplying, Is.False);
            Assert.That(MatchSnapshotService.IsApplyingInPlace, Is.False);
        }

        [Test] public void FinalHandInAppliesInPlace()
        {
            TurnSubmitted m = LeasedTurnHandedIn(afterReset: null);
            GameTurnController scene = shownTurns;
            HandInAndPresent(m);
            Assert.That(snapshots.Checks, Is.EqualTo(new[] { MatchSaveValidation.FinalTurnSubmission }));
            Assert.That(reloads, Is.Empty, "no reload");
            Assert.That(shownTurns, Is.SameAs(scene), "the open scene took it");
            AssertOneResult();
        }

        [Test] public void FinalHandInFallsBackToTheReload()
        {
            bool failed = false;
            TurnSubmitted m = LeasedTurnHandedIn(() =>
            {
                if (failed) return;
                failed = true;
                throw new InvalidOperationException("injected after the reset");
            });
            GameTurnController scene = shownTurns;
            LogAssert.Expect(LogType.Exception, new Regex("injected after the reset"));
            HandInAndPresent(m);
            Assert.That(snapshots.Checks, Is.EqualTo(new[] { MatchSaveValidation.FinalTurnSubmission }));
            Assert.That(reloads, Is.EqualTo(new[] { MatchSaveValidation.FinalTurnSubmission }),
                "the reload decoded it in the same mode");
            Assert.That(shownTurns, Is.Not.SameAs(scene), "the loaded scene took it");
            AssertOneResult();
        }
    }
}
#endif
