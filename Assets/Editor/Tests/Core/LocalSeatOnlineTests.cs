#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Game.Core;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S05: online, the seat is the local player (the only LocalHuman); NetMatchContext lives with the session.
    public sealed class LocalSeatOnlineTests
    {
        private List<PlayerSetupData> previousPlayers;

        [SetUp] public void SetUp() { previousPlayers = GameSession.Players; LocalSeat.Reset(); NetMatchContext.End(); }
        [TearDown] public void TearDown() { GameSession.Players = previousPlayers; LocalSeat.Reset(); NetMatchContext.End(); }

        private static PlayerSetupData Player(string id, PlayerControl control) =>
            new PlayerSetupData { PlayerId = id, Nickname = id, Control = control };

        [Test] public void SeatIsTheLocalHuman()
        {
            var a = Player("a", PlayerControl.RemoteHuman);
            var b = Player("b", PlayerControl.LocalHuman);
            GameSession.Players = new List<PlayerSetupData> { b, a };
            Assert.That(LocalSeat.Current, Is.SameAs(b));
            Assert.That(LocalSeat.IsHotseat(GameSession.Players), Is.False);
        }

        [Test] public void ContextFindsPlayersAndPeersInTheSession()
        {
            var a = Player("a", PlayerControl.RemoteHuman);
            var b = Player("b", PlayerControl.LocalHuman);
            GameSession.Players = new List<PlayerSetupData> { a, b };
            var peers = new Dictionary<string, NetPeerId> { ["a"] = new NetPeerId(11), ["b"] = new NetPeerId(22) };
            NetMatchContext.Begin("m1", "b", peers, isHost: false);
            peers["a"] = new NetPeerId(99);   // Begin keeps its own copy

            Assert.That(NetMatchContext.IsOnline, Is.True);
            Assert.That(NetMatchContext.IsHost, Is.False);
            Assert.That(NetMatchContext.MatchId, Is.EqualTo("m1"));
            Assert.That(NetMatchContext.LocalPlayer, Is.SameAs(b));
            Assert.That(NetMatchContext.PeerOf(a), Is.EqualTo(new NetPeerId(11)));
            Assert.That(NetMatchContext.PeerOf("b"), Is.EqualTo(new NetPeerId(22)), "by id (S11a)");
            Assert.That(NetMatchContext.PeerOf((string)null), Is.EqualTo(NetPeerId.None));
            Assert.That(NetMatchContext.PlayerOf(new NetPeerId(22)), Is.SameAs(b));
            Assert.That(NetMatchContext.PlayerOf(new NetPeerId(99)), Is.Null);
            Assert.That(NetMatchContext.PeerOf(Player("x", PlayerControl.Ai)), Is.EqualTo(NetPeerId.None));
        }

        [Test] public void ClearMatchEndsTheContextOnlyWhenItEndsWithTheSession()
        {
            var b = Player("b", PlayerControl.LocalHuman);
            GameSession.Players = new List<PlayerSetupData> { b };
            NetMatchContext.Begin("m1", "b", new Dictionary<string, NetPeerId> { ["b"] = new NetPeerId(22) }, isHost: true);

            NetMatchContext.EndsWithSession = false;   // a reload for a canon (S10b)
            GameSession.ClearMatch();
            Assert.That(NetMatchContext.IsOnline, Is.True);
            Assert.That(NetMatchContext.MatchId, Is.EqualTo("m1"));

            NetMatchContext.EndsWithSession = true;
            GameSession.ClearMatch();
            Assert.That(NetMatchContext.IsOnline, Is.False);
            Assert.That(NetMatchContext.IsHost, Is.False);
            Assert.That(NetMatchContext.MatchId, Is.Null);
            Assert.That(NetMatchContext.LocalPlayerId, Is.Null);
            Assert.That(NetMatchContext.PlayerOf(new NetPeerId(22)), Is.Null);
        }

        [Test] public void EndRestoresEndsWithSession()
        {
            NetMatchContext.EndsWithSession = false;
            NetMatchContext.End();
            Assert.That(NetMatchContext.EndsWithSession, Is.True);
        }
    }
}
#endif
