using System.Collections.Generic;
using System.Globalization;
using Game.Aviation;
using Game.Cards;
using Game.Core;
using Game.Units;
using TMPro;
using UnityEngine;

namespace Game.UI
{
    // Shared detail text only. Each window supplies its own terrain/building defense bonus.
    //
    // Every card detail view (battle, army, base, research/production, collection) uses one
    // presentation: a centered bold title 2 points above that screen's body text, the type/tag
    // line where the screen has one, then one "• <stat>" line per shown stat in the order of the
    // card face's StatsRow slots (CardUI.RefreshStatsRow / BattleGridCellUI.RefreshCombatStats):
    //   Unit:          Attack, Defense, HP, Move, Range, then Initiative / Fuel / Airfield Capacity;
    //   Hero:          Command Rating, Luck, HP, Move, Initiative, then the screen's extra lines;
    //   Base/Facility: Level, Defense, Structure Points, Luck.
    // Abilities, attachments, costs and the combat record stay separate sections after the list.
    internal static class UnitDetailFormatter
    {
        internal const string StatBullet = "\u2022 ";
        private const float TitleSizeStep = 2f;

        // Title line inside a shared rich-text field. Every tag closes on this line, so the lines
        // after it keep the field's own alignment, weight and size.
        internal static string Title(string name)
            => "<align=center><b><size=+" + TitleSizeStep.ToString(CultureInfo.InvariantCulture) + ">"
                + Escape(name) + "</size></b></align>";

        // A window's own title field: plain text styled through the field itself (bold, centered,
        // 2 points above that window's body text), so no markup is parsed out of the name.
        internal static void ApplyTitle(TMP_Text field, string name, TMP_Text body)
        {
            if (field == null) return;
            field.text = name ?? string.Empty;
            field.fontStyle |= FontStyles.Bold;
            field.horizontalAlignment = HorizontalAlignmentOptions.Center;
            if (body != null) field.fontSize = body.fontSize + TitleSizeStep;
        }

        // One "• <name value>" line per stat, in the order given. Null/empty entries are skipped,
        // so a stat the screen does not show has no line; no stats give an empty string.
        internal static string StatList(IEnumerable<string> lines)
        {
            if (lines == null) return string.Empty;
            var parts = new List<string>();
            foreach (string line in lines)
                if (!string.IsNullOrEmpty(line)) parts.Add(StatBullet + line);
            return string.Join("\n", parts);
        }

        internal static string StatList(params string[] lines) => StatList((IEnumerable<string>)lines);

        // A name in a rich-text field is shown literally, never read as markup.
        internal static string Escape(string text)
            => string.IsNullOrEmpty(text) ? string.Empty
                : "<noparse>" + text.Replace("</noparse>", string.Empty) + "</noparse>";

        // Fallbacks for a null GameConfig; the tunable colors live on GameConfig
        // (statBonusColor/statPenaltyColor).
        private static readonly Color DefaultBonusColor = new Color(0.243f, 0.851f, 0.486f);
        private static readonly Color DefaultPenaltyColor = new Color(1f, 0.361f, 0.361f);

        // `attackRange`: the range this unit attacks with in the current context (a battle's
        // weather, BattleGrid.AttackRange); null outside a battle shows the unit's own Range.
        // `includeName`: false when the window shows the unit's name in its own title field
        // (army modal's DetailArt title) — the text then starts at the type-tag line.
        internal static string Format(UnitData unit, IUnitDetailStyle gameConfig, int defenseBonus, int? attackRange = null,
            bool includeName = true)
            => unit == null ? string.Empty : Format(unit, defenseBonus,
                gameConfig != null ? gameConfig.StatBonusColor : DefaultBonusColor,
                gameConfig != null ? gameConfig.StatPenaltyColor : DefaultPenaltyColor,
                gameConfig != null ? gameConfig.FormatAbilitiesDetailed(unit.Abilities) : null, attackRange, includeName);

        internal static string Format(UnitData unit, int defenseBonus,
            Color bonusColor, Color penaltyColor, string abilities, int? attackRange = null, bool includeName = true)
        {
            if (unit == null) return string.Empty;

            string text = includeName ? Title(unit.Name) + "\n" : string.Empty;
            if (unit.TypeTags.Count > 0)
                text += $"{string.Join(", ", unit.TypeTags)}\n";
            return text + FormatBody(unit, defenseBonus, bonusColor, penaltyColor, abilities, attackRange)
                + FormatCombatRecord(unit.CombatRecord);
        }

        // Stats, then abilities: everything below the name / type-tag header lines. Card templates
        // (FormatCardBody) reuse only this part; a template has no combat record, so the record
        // block is left out there.
        internal static string FormatBody(UnitData unit, IUnitDetailStyle gameConfig)
            => unit == null ? string.Empty : FormatBody(unit, 0,
                gameConfig != null ? gameConfig.StatBonusColor : DefaultBonusColor,
                gameConfig != null ? gameConfig.StatPenaltyColor : DefaultPenaltyColor,
                gameConfig != null ? gameConfig.FormatAbilitiesDetailed(unit.Abilities) : null);

        // A hero's first two slot stats (Command Rating, Luck) — the lines every hero detail starts with.
        internal static string[] HeroLeadStats(int commandRating, int luck)
            => new[] { $"Command Rating {commandRating}", $"Luck {luck}" };

        // Base/Facility stat list in slot order; a null level is skipped (a Base without tiers).
        internal static string BuildingStats(string level, int defense, string structurePoints, int luck)
            => StatList(level, $"Defense {defense}", $"Structure Points {structurePoints}", $"Luck {luck}");

        // Detail body of a card template (collection, research/production): no live body, so no
        // context bonuses and no combat record. Stats, then abilities; Equipment shows its effect
        // (EquipmentCardText.Description). Name, type and costs are the caller's own lines.
        internal static string FormatCardBody(CardDefinition card, IUnitDetailStyle config)
        {
            if (card == null) return string.Empty;
            switch (card.cardType)
            {
                case CardType.Equipment:
                    return EquipmentCardText.Description(card, config);
                case CardType.Unit:
                case CardType.Hero:
                    return FormatBody(Project(card), config);
            }
            string abilities = config != null ? config.FormatAbilitiesDetailed(card.grantedAbilities) : string.Empty;
            if (card.cardType == CardType.Base || card.cardType == CardType.Facility)
                return BuildingStats("Level 1", card.defenseRating, card.hitPoints.ToString(), card.luck) + "\n" + abilities;
            return abilities ?? string.Empty;
        }

        // A template's printed stats on an identity-less body, only for the shared stat text.
        private static UnitData Project(CardDefinition card)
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
            return unit;
        }

        // A live body's lifetime record (UnitCombatRecord), after an empty line like each ability.
        internal static string FormatCombatRecord(UnitCombatRecord record) =>
            $"\n\nBattles survived: {record.BattlesSurvived}" +
            $"\nDamage dealt: {record.DamageDealt}" +
            $"\nDamage taken: {record.DamageTaken}" +
            $"\nKills: {record.Kills}";

        private static string FormatBody(UnitData unit, int defenseBonus,
            Color bonusColor, Color penaltyColor, string abilities, int? attackRange = null)
        {
            int range = attackRange ?? unit.Range;
            string rangeLine = WithPenaltySuffix($"Range {range}", unit.Range - range, penaltyColor);
            string defenseLine = WithBonusSuffix($"Defense {unit.Defense + defenseBonus}", defenseBonus, bonusColor);
            string hpLine = WithPenaltySuffix(
                $"HP {unit.HitPointsCurrent}/{unit.HitPointsMax}", AviationRules.EmergencyHpPenalty(unit), penaltyColor);
            string moveLine = WithPenaltySuffix(
                $"Move {AviationRules.EffectiveMoveCurrent(unit)}/{unit.MoveMax}", AviationRules.EmergencyMovePenalty(unit), penaltyColor);
            // Attack / Defense / Range are omitted for a hero card — a hero fights through
            // Command Rating / Luck / Initiative, not a per-unit combat stat block, so those
            // three numbers are meaningless noise on a hero (per the user's own request).
            // Both orders follow the card face's StatsRow slots (see the class comment).
            var stats = new List<string>();
            if (unit.IsHero)
            {
                stats.AddRange(HeroLeadStats(unit.CommandRating, unit.LuckCurrent));
                stats.Add(hpLine);
                stats.Add(moveLine);
            }
            else
            {
                stats.Add($"Attack {unit.Attack}");
                stats.Add(defenseLine);
                stats.Add(hpLine);
                stats.Add(moveLine);
                stats.Add(rangeLine);
            }
            stats.Add($"Initiative {unit.Initiative}");
            if (unit.IsAviation)
                stats.Add($"Fuel {AviationRules.RemainingFuel(unit)}/{unit.TurnsWithoutRefuel}");
            if (unit.AirfieldCapacity > 0)
                stats.Add($"Airfield Capacity {unit.AirfieldCapacity}");
            string text = StatList(stats);
            // Full name + description per ability here (detail panel), as opposed to the
            // abbreviated one-line form shown on the card itself (see
            // GameConfig.FormatAbilitiesDetailed vs FormatAbilities).
            if (!string.IsNullOrEmpty(abilities))
                text += $"\n{abilities}";
            // The attached Equipment card's own name — its effect is already folded into
            // the abilities/stats above by EquipmentSystem.Apply, this just names the source.
            // The attachment lines form one block after an empty line, like each ability.
            string attachments = string.Empty;
            if (unit.Equipment != null)
                attachments += $"\nEquipment: {unit.Equipment.displayName}";
            if (unit.Mutator != null)
                attachments += $"\nMutator: {unit.Mutator.displayName}";
            if (unit.TransportCarrier != null)
                attachments += $"\nTransport: {unit.TransportCarrier.Name} (base Move {unit.PermanentMoveMax})";
            if (attachments.Length > 0)
                text += "\n" + attachments;
            return text;
        }

        // TMP rich-text suffix for a stat line's parenthesized modifier — e.g. "Defense 9 (+3)" for a
        // hex/building bonus, "Move 3/6 (-3)" for an aviation emergency penalty. Only the "(+N)"/"(-N)"
        // portion gets colored. bonus may be positive or negative; 0 renders nothing.
        private static string WithBonusSuffix(string baseText, int bonus, Color color)
        {
            return bonus == 0 ? baseText : $"{baseText} <color=#{ColorUtility.ToHtmlStringRGB(color)}>({bonus:+0;-0})</color>";
        }

        // penalty is a positive magnitude (amount lost to an aviation emergency); always renders
        // as "(-N)". 0 (or less) renders nothing, e.g. once the aircraft has landed/refueled.
        private static string WithPenaltySuffix(string baseText, int penalty, Color color)
        {
            return penalty <= 0 ? baseText : $"{baseText} <color=#{ColorUtility.ToHtmlStringRGB(color)}>(-{penalty})</color>";
        }
    }
}
