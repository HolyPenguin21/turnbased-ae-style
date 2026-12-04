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

        // The collection shows the research/production challenge before an Equipment card's effect;
        // everything else is the shared template body (UnitDetailFormatter.FormatCardBody).
        internal static string Description(CardDefinition card, IUnitDetailStyle config)
        {
            if (card == null) return string.Empty;
            string body = UnitDetailFormatter.FormatCardBody(card, config);
            if (card.cardType != CardType.Equipment) return body;
            string challenge = $"Challenge: {ResearchProductionSystem.RequiredSuccesses(card)}";
            return string.IsNullOrEmpty(body) ? challenge : challenge + "\n" + body;
        }
    }
}
