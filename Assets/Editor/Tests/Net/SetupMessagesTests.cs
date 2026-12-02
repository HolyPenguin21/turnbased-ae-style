#if UNITY_INCLUDE_TESTS
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S09: the launch and placement messages survive the wire; malformed lengths are refused. Pure core.
    public sealed class SetupMessagesTests
    {
        private static T RoundTrip<T>(INetMessage message) where T : INetMessage
        {
            NetMessageCodec codec = SessionTestKit.Codec();
            Assert.IsTrue(codec.TryDecode(codec.Encode(message), out INetMessage decoded, out string error), error);
            return (T)decoded;
        }

        [Test] public void MatchStartRoundTrip()
        {
            var start = new MatchStart
            {
                MatchId = "m1", MapSize = 6, Biome = 2, WeatherProfile = 1, WeatherSeed = -5L << 40, MapSeed = 123456,
                TurnTimerSeconds = 300, FirstCanonSeq = 1,
                Roster = new[]
                {
                    new RosterPlayerDto { PlayerId = "p0", Peer = new NetPeerId(7), Nickname = "Host", ColorIndex = 3,
                        Faction = 4, LoadoutBytes = new byte[] { 1, 2, 3 } },
                    new RosterPlayerDto { PlayerId = "p1", Peer = NetPeerId.None, Nickname = "Bot", ColorIndex = 1,
                        Faction = 0, AiDeckName = "Siege" },
                },
            };
            MatchStart back = RoundTrip<MatchStart>(start);
            Assert.That(back.MatchId, Is.EqualTo("m1"));
            Assert.That(back.MapSize, Is.EqualTo(6));
            Assert.That(back.Biome, Is.EqualTo(2));
            Assert.That(back.WeatherProfile, Is.EqualTo(1));
            Assert.That(back.WeatherSeed, Is.EqualTo(-5L << 40));
            Assert.That(back.MapSeed, Is.EqualTo(123456));
            Assert.That(back.TurnTimerSeconds, Is.EqualTo(300));
            Assert.That(back.FirstCanonSeq, Is.EqualTo(1));
            Assert.That(back.IsContinuation, Is.False);
            Assert.That(back.Roster.Length, Is.EqualTo(2));
            Assert.That(back.Roster[0].Peer, Is.EqualTo(new NetPeerId(7)));
            Assert.That(back.Roster[0].LoadoutBytes, Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(back.Roster[0].Faction, Is.EqualTo(4));
            Assert.That(back.Roster[1].Peer.IsValid, Is.False);
            Assert.That(back.Roster[1].AiDeckName, Is.EqualTo("Siege"));
            Assert.That(back.Roster[1].LoadoutBytes, Is.Null);

            MatchStartAck ack = RoundTrip<MatchStartAck>(new MatchStartAck { MatchId = "m1", LayoutHash = new byte[32] });
            Assert.That(ack.MatchId, Is.EqualTo("m1"));
            Assert.That(ack.LayoutHash.Length, Is.EqualTo(32));
        }

        [Test] public void PlacementMessagesRoundTrip()
        {
            PlacementTurn turn = RoundTrip<PlacementTurn>(new PlacementTurn
                { PlayerId = "p1", ValidHexes = new[] { new HexDto(1, -2), new HexDto(-3, 4) } });
            Assert.That(turn.PlayerId, Is.EqualTo("p1"));
            Assert.That(turn.ValidHexes.Length, Is.EqualTo(2));
            Assert.That(turn.ValidHexes[1].Q, Is.EqualTo(-3));
            Assert.That(turn.ValidHexes[1].R, Is.EqualTo(4));

            PlacementChosen chosen = RoundTrip<PlacementChosen>(new PlacementChosen { PlayerId = "p1", Hex = new HexDto(5, -6) });
            Assert.That(chosen.Hex.Q, Is.EqualTo(5));
            Assert.That(chosen.Hex.R, Is.EqualTo(-6));

            PlacementDone done = RoundTrip<PlacementDone>(new PlacementDone { PlayerId = "p2", Hex = new HexDto(0, 1) });
            Assert.That(done.PlayerId, Is.EqualTo("p2"));
            Assert.That(done.Hex.R, Is.EqualTo(1));

            MatchAborted aborted = RoundTrip<MatchAborted>(new MatchAborted { Reason = AbortReason.Error, Text = "Map" });
            Assert.That(aborted.Reason, Is.EqualTo(AbortReason.Error));
            Assert.That(aborted.Text, Is.EqualTo("Map"));
        }

        [Test] public void OversizedListsAreRefused()
        {
            NetMessageCodec codec = SessionTestKit.Codec();
            var hexes = new HexDto[65];   // HexDto.MaxArray (64) + 1; internal to Game.Net.Core
            Assert.IsFalse(codec.TryDecode(codec.Encode(new PlacementTurn { PlayerId = "p", ValidHexes = hexes }), out _, out _));
            var roster = new RosterPlayerDto[LobbyRules.SlotCount + 1];
            Assert.IsFalse(codec.TryDecode(codec.Encode(new MatchStart { MatchId = "m", Roster = roster }), out _, out _));
        }
    }
}
#endif
