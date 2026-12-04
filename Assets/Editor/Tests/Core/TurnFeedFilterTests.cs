#if UNITY_INCLUDE_TESTS
using Game.HexGrid;
using Game.Multiplayer;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    // S14a: the feed's decisions for one viewer, from the answers of the visibility rules (no world needed).
    public sealed class TurnFeedFilterTests
    {
        private static readonly HexCoord From = new HexCoord(1, 2), To = new HexCoord(2, 2);
        private static readonly byte[] Look = { 7, 8, 9 };

        [Test] public void FogToFogNothing()
        {
            Assert.That(TurnFeedFilter.Step(5, "e", sawBefore: false, seesAfter: false, From, To, Look), Is.Null);
        }

        [Test] public void EnterViewAppears()
        {
            FeedEventDto e = TurnFeedFilter.Step(5, "e", sawBefore: false, seesAfter: true, From, To, Look).Value;

            Assert.That(e.Kind, Is.EqualTo(FeedEventKind.ArmyAppeared));
            Assert.That(e.ArmyId, Is.EqualTo(5));
            Assert.That(e.PlayerId, Is.EqualTo("e"));
            Assert.That(e.Appearance, Is.EqualTo(Look));
            Assert.That(e.Hexes, Is.EqualTo(new[] { new HexDto(2, 2) }), "where it appeared, never where it came from");
        }

        [Test] public void InViewStepIsAPathWithoutAppearance()
        {
            FeedEventDto e = TurnFeedFilter.Step(5, "e", sawBefore: true, seesAfter: true, From, To, null).Value;

            Assert.That(e.Kind, Is.EqualTo(FeedEventKind.ArmyPath));
            Assert.That(e.Appearance, Is.Null, "the viewer already knows the army");
            Assert.That(e.Hexes, Is.EqualTo(new[] { new HexDto(2, 2) }));
        }

        [Test] public void LeaveViewEndpoint()
        {
            FeedEventDto e = TurnFeedFilter.Step(5, "e", sawBefore: true, seesAfter: false, From, To, Look).Value;

            Assert.That(e.Kind, Is.EqualTo(FeedEventKind.ArmyGone));
            Assert.That(e.Subkind, Is.EqualTo((byte)ArmyGoneReason.LeftView));
            Assert.That(e.Hexes, Is.EqualTo(new[] { new HexDto(2, 2) }), "where it stepped, as CaptureDeparture remembers it");
            Assert.That(e.Appearance, Is.Null);
            Assert.That(e.PlayerId, Is.Null);
        }

        [Test] public void StrikeFromFogHidesOrigin()
        {
            FeedEventDto e = TurnFeedFilter.Strike(seesFrom: false, seesTo: true, From, To, (byte)StrikeKind.Missile).Value;

            Assert.That(e.Kind, Is.EqualTo(FeedEventKind.Strike));
            Assert.That(e.HasFrom, Is.False);
            Assert.That(e.HasTo, Is.True);
            Assert.That(e.Hexes, Is.EqualTo(new[] { new HexDto(2, 2) }));
            Assert.That(e.Subkind, Is.EqualTo((byte)StrikeKind.Missile));
        }

        [Test] public void StrikeIntoFogHidesTarget()
        {
            FeedEventDto e = TurnFeedFilter.Strike(seesFrom: true, seesTo: false, From, To, (byte)StrikeKind.Air).Value;

            Assert.That(e.HasFrom, Is.True);
            Assert.That(e.HasTo, Is.False);
            Assert.That(e.Hexes, Is.EqualTo(new[] { new HexDto(1, 2) }));
            Assert.That(TurnFeedFilter.Strike(false, false, From, To, (byte)StrikeKind.Bomb), Is.Null);
        }

        [Test] public void BattleInFogNothing()
        {
            Assert.That(TurnFeedFilter.Battle(seesHex: false, To, "a", "d", null), Is.Null);
            FeedEventDto e = TurnFeedFilter.Battle(seesHex: true, To, "a", "d", "a").Value;
            Assert.That(e.Kind, Is.EqualTo(FeedEventKind.BattleAt));
            Assert.That(e.PlayerId, Is.EqualTo("a"));
            Assert.That(e.OtherPlayerId, Is.EqualTo("d"));
            Assert.That(e.WinnerPlayerId, Is.EqualTo("a"));
        }

        [Test] public void RemovalAndBuildingFollowSight()
        {
            Assert.That(TurnFeedFilter.Removed(false, 5, ArmyGoneReason.Destroyed, To), Is.Null);
            Assert.That(TurnFeedFilter.Removed(true, 5, ArmyGoneReason.Destroyed, To).Value.Subkind, Is.EqualTo((byte)ArmyGoneReason.Destroyed));
            Assert.That(TurnFeedFilter.Building(false, To, "e", "base"), Is.Null);
            FeedEventDto b = TurnFeedFilter.Building(true, To, null, null).Value;
            Assert.That(b.Kind, Is.EqualTo(FeedEventKind.BuildingChanged));
            Assert.That(b.PlayerId, Is.Null, "the building is gone");
        }
    }
}
#endif
