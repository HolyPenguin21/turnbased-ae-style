using System;
using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Core;
using Game.Units;

namespace Game.UI
{
    internal static class CollectionCardDetail
    {
        internal static string Title(CardDefinition card) => card == null ? string.Empty : card.displayName;

        internal static string Type(CardDefinition card)
        {
            if (card == null) return string.Empty;
            var parts = new List<string> { card.cardType.ToString() };
            foreach (var tag in card.unitTypeTags)
            {
                string name = tag.ToString();
                if (!parts.Contains(name, StringComparer.OrdinalIgnoreCase)) parts.Add(name);
            }
            return card.deckPointCost + " points - " + string.Join(" / ", parts);
        }

        internal static string Description(CardDefinition card, IUnitDetailStyle config)
        {
            if (card == null) return string.Empty;
            if (card.cardType == CardType.Equipment)
            {
                string challenge = $"Challenge: {ResearchProductionSystem.RequiredSuccesses(card)}";
                string description = EquipmentCardText.Description(card, config);
                return string.IsNullOrEmpty(description) ? challenge : challenge + "\n" + description;
            }
            if (card.cardType == CardType.Unit || card.cardType == CardType.Hero)
            {
                var unit = UnitData.CreateProjection();
                unit.Name = card.displayName;
                unit.IsHero = card.cardType == CardType.Hero;
                unit.Attack = card.attack;
                unit.Defense = card.defenseRating;
                unit.HitPointsMax = unit.HitPointsCurrent = card.hitPoints;
                unit.Range = card.range;
                unit.MoveMax = unit.MoveCurrent = card.moveMax;
                unit.CommandRating = card.commandRating;
                unit.LuckCurrent = card.luck;
                unit.Initiative = card.initiative;
                unit.IsAviation = card.isAviation;
                unit.TurnsWithoutRefuel = card.turnsWithoutRefuel;
                unit.AirfieldCapacity = card.airfieldCapacity;
                foreach (var tag in card.unitTypeTags) unit.TypeTags.Add(tag);
                foreach (var tag in card.grantedAbilities) unit.Abilities.Add(tag);
                return UnitDetailFormatter.FormatBody(unit, config) ?? string.Empty;
            }

            string abilities = config.FormatAbilitiesDetailed(card.grantedAbilities);
            if (card.cardType == CardType.Base || card.cardType == CardType.Facility)
                return UnitDetailFormatter.StatList("Level 1", $"Defense {card.defenseRating}",
                    $"Structure points {card.hitPoints}", $"Luck {card.luck}") + "\n" + abilities;
            return abilities ?? string.Empty;
        }
    }
}
