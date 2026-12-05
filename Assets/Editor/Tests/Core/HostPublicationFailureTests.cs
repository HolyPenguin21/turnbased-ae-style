#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Game.Core;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Turns;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using static Game.EditorTests.TurnTestKit;
using static Game.EditorTests.OnlineTurnTestKit;

namespace Game.EditorTests
{
    // The host's own snapshots that the others wait for (Protocol.md §3.4, §3.10): a final map that cannot be captured is
    // tried again a bounded number of times and then the others are told the match stopped; a remote human's turn whose
    // start canon cannot be captured stops the match for everyone instead of waiting for a lease that never goes out.
    // Loopback sessions, fake snapshots, no controller.
    public sealed class HostPublicationFailureTests
    {
        private static readonly NetPeerId HolderPeer = new NetPeerId(2);

        private SessionTestKit kit;
        private ClientSession holder;
        private FakeMatchSnapshots snapshots;
        private OnlineTurnCoordinator host;
        private List<PlayerSetupData> previousPlayers;
        private readonly List<INetMessage> toHolder = new List<INetMessage>();
        private readonly List<string> exits = new List<string>();
        private PlayerSetupData a, b;

        [SetUp] public void SetUp()
        {
            NetMatchContext.End();
            previousPlayers = GameSession.Players;
            a = Human("a");
            b = Human("b");
            a.Control = PlayerControl.LocalHuman;
            b.Control = PlayerControl.RemoteHuman;
            GameSession.Players = new List<PlayerSetupData> { a, b };
            kit = new SessionTestKit();
            holder = kit.Join(HolderPeer.Value);
            exits.Clear();
            NetMatchContext.Begin(OnlineTurnTestKit.MatchId, "a",
                new Dictionary<string, NetPeerId> { { "a", SessionTestKit.HostPeer }, { "b", HolderPeer } }, isHost: true);
            snapshots = new FakeMatchSnapshots { TracksApply = true };
            host = new OnlineTurnCoordinator(kit.Host, null, snapshots, exits.Add);
            Record(holder, toHolder);
        }

        [TearDown] public void TearDown()
        {
            toHolder.Clear();
            host?.Dispose();
            host = null;
            NetMatchContext.End();
            MultiplayerServices.Shutdown();
            GameSession.Players = previousPlayers;
        }

        private FinalSnapshotDto Map() => new FinalSnapshotDto
            { PerspectivePlayerId = "a", SchemaHash = new string('a', 64), Sha256 = new byte[32], SaveBytes = new byte[] { 7 } };

        [Test] public void FinalMapCaptureIsTriedAgain()
        {
            int calls = 0;
            snapshots.CaptureFinalWith = perspective =>
            {
                if (++calls == 1) throw new InvalidOperationException("not settled yet");
                return Map();
            };
            LogAssert.Expect(LogType.Exception, new Regex("not settled yet"));
            LogAssert.Expect(LogType.Warning, new Regex("trying again"));
            host.OnMatchFinished(b);
            kit.Pump();
            Assert.That(Of<MatchFinished>(toHolder), Is.Empty, "nothing before a map is captured");

            host.Tick(1_000);
            kit.Pump();
            MatchFinished result = Of<MatchFinished>(toHolder).Single();
            Assert.That(result.WinnerPlayerId, Is.EqualTo("b"));
            Assert.That(host.Finished, Is.Not.Null);
            host.Tick(2_000);
            Assert.That(calls, Is.EqualTo(2), "captured once it worked");
            Assert.That(Of<MatchAborted>(toHolder), Is.Empty);
        }

        [Test] public void FinalMapThatCannotBeCapturedStopsTheMatchForTheOthers()
        {
            snapshots.CaptureFinalWith = perspective => throw new InvalidOperationException("broken world");
            for (int i = 0; i < OnlineTurnCoordinator.MaxFinalCaptureAttempts; i++)
                LogAssert.Expect(LogType.Exception, new Regex("broken world"));
            LogAssert.Expect(LogType.Error, new Regex("final map could not be captured"));
            host.OnMatchFinished(null);
            for (int i = 1; i < OnlineTurnCoordinator.MaxFinalCaptureAttempts + 3; i++) host.Tick(i * 100);
            kit.Pump();
            Assert.That(snapshots.FinalCaptures, Is.EqualTo(OnlineTurnCoordinator.MaxFinalCaptureAttempts));
            MatchAborted aborted = Of<MatchAborted>(toHolder).Single();
            Assert.That(aborted.Reason, Is.EqualTo(AbortReason.Error));
            Assert.That(aborted.Text, Is.EqualTo(OnlineTurnCoordinator.FinalCaptureFailedText));
            Assert.That(host.Finished, Is.Null, "never another snapshot in its place");
            Assert.That(exits, Is.Empty, "the host keeps its finished map");
        }

        [Test] public void RemoteTurnWhoseStartCannotBeCapturedStopsTheMatch()
        {
            snapshots.CaptureWith = (phase, h) => throw new InvalidOperationException("no capture");
            LogAssert.Expect(LogType.Exception, new Regex("no capture"));
            LogAssert.Expect(LogType.Error, new Regex("Match stopped"));
            host.OnHumanTurnStarting(b);
            kit.Pump();
            Assert.That(host.Journal.Active, Is.Null, "no lease");
            MatchAborted aborted = Of<MatchAborted>(toHolder).Single();
            Assert.That(aborted.Reason, Is.EqualTo(AbortReason.Error));
            Assert.That(aborted.Text, Is.EqualTo(OnlineTurnCoordinator.TurnStartFailedText));
            Assert.That(exits, Is.Empty, "not inside the turn start");
            host.Tick(1_000);
            Assert.That(exits, Is.EqualTo(new[] { OnlineTurnCoordinator.TurnStartFailedText }), "the host leaves on its next tick");
        }

        [Test] public void HostOwnTurnWhoseStartCannotBeCapturedGoesOn()
        {
            snapshots.CaptureWith = (phase, h) => throw new InvalidOperationException("no capture");
            LogAssert.Expect(LogType.Exception, new Regex("no capture"));
            host.OnHumanTurnStarting(a);
            host.Tick(1_000);
            kit.Pump();
            Assert.That(Of<MatchAborted>(toHolder), Is.Empty, "the others keep the previous canon");
            Assert.That(exits, Is.Empty);
        }
    }
}
#endif
