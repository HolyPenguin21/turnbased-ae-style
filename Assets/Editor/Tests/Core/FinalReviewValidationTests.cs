#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core;
using Game.Map;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using Game.Saves;
using Game.Setup;
using Game.Turns;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S11b: the finished match's map (FinalReview) and the checks of a MatchFinished on a real captured match. A winning
    // host or AI, a draw, no current turn — accepted; another match, a damaged map, another round, the wrong winner or a
    // second survivor — refused before the world is touched; an ordinary save of a finished match stays impossible.
    // Native fixture: MatchSaveTestWorld.
    public sealed class FinalReviewValidationTests : MatchSaveTestWorld
    {
        [TearDown] public void EndOnlineMatch() => NetMatchContext.End();

        private MatchFinished Finished(PlayerSetupData perspective, string winner)
        {
            FinishOutgoingMatch();
            FinalSnapshotDto map = MatchSnapshotService.CaptureFinal(perspective, config, outgoingMap, outgoingTurns, outgoingSelection);
            return new MatchFinished { MatchId = GameSession.MatchId, WinnerPlayerId = winner, Round = 7, Snapshot = map };
        }

        private static MatchFinished Copy(MatchFinished m, Action<MatchFinished> change)
        {
            var copy = new MatchFinished
            {
                MatchId = m.MatchId, WinnerPlayerId = m.WinnerPlayerId, Round = m.Round,
                Snapshot = new FinalSnapshotDto
                {
                    PerspectivePlayerId = m.Snapshot.PerspectivePlayerId, SchemaHash = m.Snapshot.SchemaHash,
                    Sha256 = (byte[])m.Snapshot.Sha256.Clone(), SaveBytes = (byte[])m.Snapshot.SaveBytes.Clone(),
                },
            };
            change(copy);
            return copy;
        }

        private MatchSnapshotService.AcceptResult Accept(MatchFinished m, out IMatchRestoreSource source) =>
            MatchSnapshotService.TryAcceptFinal(m, config, out source, out _);

        [Test] public void AiWinAcceptedAndEveryMismatchRefusedBeforeTheWorld()
        {
            CaptureFile();
            outgoingHuman.IsEliminated = true;
            NetMatchContext.Begin(GameSession.MatchId, "human", null, isHost: false);
            MatchFinished m = Finished(outgoingHuman, "ai");
            Assert.That(outgoingTurns.CurrentPlayer, Is.Null, "no current turn");
            Assert.That(Accept(m, out var source), Is.EqualTo(MatchSnapshotService.AcceptResult.Accepted));
            Assert.That(source.Players.Single(p => !p.IsEliminated).PlayerId, Is.EqualTo("ai"));
            Assert.That(source.Players.Single(p => p.PlayerId == "human").Control, Is.EqualTo(PlayerControl.LocalHuman));

            List<PlayerSetupData> players = GameSession.Players;
            var spoiled = new List<(string, MatchFinished)>
            {
                ("draw announced", Copy(m, x => x.WinnerPlayerId = null)),
                ("the loser announced", Copy(m, x => x.WinnerPlayerId = "human")),
                ("round", Copy(m, x => x.Round = 8)),
                ("match", Copy(m, x => x.MatchId = "another-match")),
                ("checksum", Copy(m, x => x.Snapshot.Sha256[0] ^= 1)),
                ("bytes", Copy(m, x => x.Snapshot.SaveBytes = x.Snapshot.SaveBytes.Take(x.Snapshot.SaveBytes.Length - 1).ToArray())),
                ("structure", Copy(m, x => x.Snapshot.SchemaHash = MatchSaveSchema.LegacyV2Hash)),
                ("perspective", Copy(m, x => x.Snapshot.PerspectivePlayerId = "ai")),
            };
            foreach ((string name, MatchFinished bad) in spoiled)
            {
                Assert.That(Accept(bad, out var none), Is.EqualTo(MatchSnapshotService.AcceptResult.Rejected), name);
                Assert.That(none, Is.Null, name);
            }
            Assert.That(GameSession.Players, Is.SameAs(players), "the world is untouched");
            Assert.That(ArmyRegistry.AllAt(Home), Does.Contain(outgoingArmy));
            NetMatchContext.End();
            NetMatchContext.Begin("another-match", "human", null, isHost: false);
            Assert.That(Accept(m, out _), Is.EqualTo(MatchSnapshotService.AcceptResult.Rejected), "another online match");
        }

        [Test] public void DrawAccepted()
        {
            CaptureFile();
            outgoingHuman.IsEliminated = true;
            outgoingAi.IsEliminated = true;
            NetMatchContext.Begin(GameSession.MatchId, "human", null, isHost: false);
            MatchFinished m = Finished(outgoingHuman, null);
            Assert.That(Accept(m, out _), Is.EqualTo(MatchSnapshotService.AcceptResult.Accepted));
            Assert.That(Accept(Copy(m, x => x.WinnerPlayerId = "ai"), out _), Is.EqualTo(MatchSnapshotService.AcceptResult.Rejected));
        }

        // Online, three participants: the host wins; its map is read by the remote loser, whose turn the match ended on.
        [Test] public void HostWinAccepted()
        {
            CaptureFile();
            PlayerSetupData host = AddLocalViewerForRemoteTurn();
            outgoingHuman.IsEliminated = true;
            outgoingAi.IsEliminated = true;
            MatchFinished m = Finished(host, "host");
            NetMatchContext.Begin(GameSession.MatchId, "human", null, isHost: false);
            Assert.That(Accept(m, out var source), Is.EqualTo(MatchSnapshotService.AcceptResult.Accepted));
            Assert.That(source.Turn.CurrentPlayerId, Is.EqualTo("human"), "the position the match ended on, an eliminated one");
            Assert.That(source.Players.Single(p => p.PlayerId == "human").Control, Is.EqualTo(PlayerControl.LocalHuman));
            Assert.That(source.Players.Single(p => p.PlayerId == "host").Control, Is.EqualTo(PlayerControl.RemoteHuman));
        }

        [Test] public void SecondSurvivorRefused()
        {
            CaptureFile();
            FinishOutgoingMatch();
            Assert.Throws<NotSupportedException>(() =>
                MatchSnapshotService.CaptureFinal(outgoingHuman, config, outgoingMap, outgoingTurns, outgoingSelection),
                "two living: not a finished map");
        }

        [Test] public void OrdinarySaveOfAFinishedMatchRefused()
        {
            CaptureFile();
            outgoingAi.IsEliminated = true;
            FinishOutgoingMatch();
            Assert.That(outgoingTurns.CanSaveMatch(out _), Is.False);
            Assert.Throws<InvalidOperationException>(() => MatchSaveCodec.Capture(config, outgoingMap, outgoingTurns, outgoingSelection));
            NetMatchContext.Begin(GameSession.MatchId, "human", null, isHost: false);
            MatchFinished m = Finished(outgoingHuman, "human");
            Assert.Throws<NotSupportedException>(() => MatchSaveCodec.Decode(m.Snapshot.SaveBytes, config, MatchSaveValidation.Settled),
                "a finished map is never a save or a canon");
        }
    }
}
#endif
