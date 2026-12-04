using System.Collections.Generic;
using Game.HexGrid;
using Game.Net;

namespace Game.Multiplayer
{
    // The turn feed's decisions in pure form (S14a): the inputs are the answers of the visibility rules for one viewer
    // (ArmyVisibility.CanSee, VisionSystem.IsVisible), the result is the event that viewer may get — or null. Never
    // reveals more than the viewer sees: a step out of sight shows only WHERE the army went (as
    // MapObservationSystem.CaptureDeparture does), a strike's unseen end is not sent at all.
    public static class TurnFeedFilter
    {
        public static FeedEventDto? Step(int armyId, string ownerId, bool sawBefore, bool seesAfter,
            HexCoord from, HexCoord to, byte[] appearanceIfNew)
        {
            if (!sawBefore && !seesAfter) return null;
            if (!sawBefore) return new FeedEventDto
            {
                Kind = FeedEventKind.ArmyAppeared, ArmyId = armyId, PlayerId = ownerId, Appearance = appearanceIfNew,
                Hexes = new[] { Hex(to) },
            };
            if (seesAfter) return new FeedEventDto
            {
                Kind = FeedEventKind.ArmyPath, ArmyId = armyId, PlayerId = ownerId, Hexes = new[] { Hex(to) },
            };
            return Gone(armyId, ArmyGoneReason.LeftView, to);
        }

        public static FeedEventDto? Strike(bool seesFrom, bool seesTo, HexCoord from, HexCoord to, byte kind)
        {
            if (!seesFrom && !seesTo) return null;
            var hexes = new List<HexDto>(2);
            if (seesFrom) hexes.Add(Hex(from));
            if (seesTo) hexes.Add(Hex(to));
            return new FeedEventDto
            {
                Kind = FeedEventKind.Strike, HasFrom = seesFrom, HasTo = seesTo, Hexes = hexes.ToArray(), Subkind = kind,
            };
        }

        // winnerOrNull: null = the battle starts; "" = it ended without a winner; otherwise the winner's player id.
        public static FeedEventDto? Battle(bool seesHex, HexCoord hex, string attacker, string defender, string winnerOrNull)
        {
            if (!seesHex) return null;
            return new FeedEventDto
            {
                Kind = FeedEventKind.BattleAt, Hexes = new[] { Hex(hex) }, PlayerId = attacker, OtherPlayerId = defender,
                WinnerPlayerId = winnerOrNull,
            };
        }

        // An army the viewer saw is removed from the map (destroyed, merged).
        public static FeedEventDto? Removed(bool sawBefore, int armyId, ArmyGoneReason reason, HexCoord hex) =>
            sawBefore ? Gone(armyId, reason, hex) : (FeedEventDto?)null;

        // A building's visible state changed on a hex: ownerId null = it is gone; kindKey names what stands there.
        public static FeedEventDto? Building(bool seesHex, HexCoord hex, string ownerId, string kindKey)
        {
            if (!seesHex) return null;
            return new FeedEventDto { Kind = FeedEventKind.BuildingChanged, Hexes = new[] { Hex(hex) }, PlayerId = ownerId, Text = kindKey };
        }

        private static FeedEventDto Gone(int armyId, ArmyGoneReason reason, HexCoord hex) => new FeedEventDto
        {
            Kind = FeedEventKind.ArmyGone, ArmyId = armyId, Subkind = (byte)reason, Hexes = new[] { Hex(hex) },
        };

        internal static HexDto Hex(HexCoord hex) => new HexDto(hex.Q, hex.R);
    }
}
