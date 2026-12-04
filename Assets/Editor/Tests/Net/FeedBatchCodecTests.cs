#if UNITY_INCLUDE_TESTS
using System.Linq;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S14a: the feed's batch survives the wire with every kind of event; malformed data is refused.
    public sealed class FeedBatchCodecTests
    {
        private static FeedEventDto[] AllKinds() => new[]
        {
            new FeedEventDto { Kind = FeedEventKind.TurnActivity, AtMs = 1, PlayerId = "ai", Subkind = 3, Text = "Air operations..." },
            new FeedEventDto { Kind = FeedEventKind.ArmyPath, AtMs = 2, ArmyId = 11, PlayerId = "e",
                Hexes = new[] { new HexDto(1, 2), new HexDto(2, 2), new HexDto(-3, 4) } },
            new FeedEventDto { Kind = FeedEventKind.ArmyAppeared, AtMs = 3, ArmyId = 12, PlayerId = "e",
                Appearance = new byte[] { 1, 2, 3, 4 }, Hexes = new[] { new HexDto(5, 6) } },
            new FeedEventDto { Kind = FeedEventKind.ArmyGone, AtMs = 4, ArmyId = 12, Subkind = (byte)ArmyGoneReason.LeftView,
                Hexes = new[] { new HexDto(5, 7) } },
            new FeedEventDto { Kind = FeedEventKind.BattleAt, AtMs = 5, Hexes = new[] { new HexDto(0, 0) }, PlayerId = "a",
                OtherPlayerId = "d", WinnerPlayerId = "" },
            new FeedEventDto { Kind = FeedEventKind.Strike, AtMs = 6, HasFrom = false, HasTo = true, Hexes = new[] { new HexDto(9, 9) },
                Subkind = (byte)StrikeKind.Bomb },
            new FeedEventDto { Kind = FeedEventKind.BuildingChanged, AtMs = 7, Hexes = new[] { new HexDto(4, 4) }, PlayerId = "e",
                Text = "Base_Outpost" },
            new FeedEventDto { Kind = FeedEventKind.Notice, AtMs = 8, Text = "Something happened" },
        };

        [Test] public void RoundTrip()
        {
            FeedEventDto[] sent = AllKinds();
            FeedBatch batch = SessionTestKit.RoundTrip<FeedBatch>(new FeedBatch { ViewerPlayerId = "v", CanonSeq = 42, Events = sent });

            Assert.That(batch.ViewerPlayerId, Is.EqualTo("v"));
            Assert.That(batch.CanonSeq, Is.EqualTo(42));
            Assert.That(batch.Events.Length, Is.EqualTo(sent.Length));
            Assert.That(batch.Events.Select(e => e.Kind), Is.EqualTo(Enumerable.Range(0, 8).Select(i => (FeedEventKind)i)));
            for (int i = 0; i < sent.Length; i++)
            {
                FeedEventDto a = sent[i], b = batch.Events[i];
                Assert.That(b.AtMs, Is.EqualTo(a.AtMs));
                Assert.That(b.PlayerId, Is.EqualTo(a.PlayerId));
                Assert.That(b.ArmyId, Is.EqualTo(a.ArmyId));
                Assert.That(b.Appearance, Is.EqualTo(a.Appearance));
                Assert.That(b.Hexes, Is.EqualTo(a.Hexes));
                Assert.That(b.HasFrom, Is.EqualTo(a.HasFrom));
                Assert.That(b.HasTo, Is.EqualTo(a.HasTo));
                Assert.That(b.Subkind, Is.EqualTo(a.Subkind));
                Assert.That(b.Text, Is.EqualTo(a.Text));
                Assert.That(b.OtherPlayerId, Is.EqualTo(a.OtherPlayerId));
                Assert.That(b.WinnerPlayerId, Is.EqualTo(a.WinnerPlayerId));
            }
            Assert.That(SessionTestKit.RoundTrip<FeedBatch>(new FeedBatch { ViewerPlayerId = "v" }).Events, Is.Null);
        }

        [Test] public void MalformedFeedRefused()
        {
            NetMessageCodec codec = SessionTestKit.Codec();
            FeedBatch Batch(FeedEventDto e) => new FeedBatch { ViewerPlayerId = "v", Events = new[] { e } };
            Assert.IsFalse(codec.TryDecode(codec.Encode(Batch(new FeedEventDto { Kind = (FeedEventKind)8 })), out _, out _));
            Assert.IsFalse(codec.TryDecode(codec.Encode(Batch(new FeedEventDto { Text = new string('x', 201) })), out _, out _));
            Assert.IsFalse(codec.TryDecode(codec.Encode(Batch(new FeedEventDto
                { Appearance = new byte[FeedEventDto.MaxAppearance + 1] })), out _, out _));
        }
    }
}
#endif
