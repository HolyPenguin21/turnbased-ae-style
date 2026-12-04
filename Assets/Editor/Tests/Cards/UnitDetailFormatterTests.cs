#if UNITY_INCLUDE_TESTS
using Game.UI;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class UnitDetailFormatterTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void DetailNamesBothAttachmentsAndKeepsHeroStatConvention(bool hero)
        {
            var unit = AttachmentSlotTests.Body(AttachmentSlotTests.Host(hero: hero));
            unit.Name = "detail-unit";
            unit.Equipment = AttachmentSlotTests.Attachment(Game.Cards.AttachmentSlot.Equipment);
            unit.Equipment.displayName = "field-kit";
            unit.Mutator = AttachmentSlotTests.Attachment(Game.Cards.AttachmentSlot.Mutator);
            unit.Mutator.displayName = "genome";
            string text = UnitDetailFormatter.Format(unit, 0,
                default(UnityEngine.Color), default(UnityEngine.Color), "Recce details");
            Assert.That(text, Does.Contain("detail-unit").And.Contain("HP 10/10"));
            Assert.That(text, Does.Contain("Equipment: field-kit").And.Contain("Mutator: genome"));
            Assert.That(text, Does.Contain("Recce details"));
            Assert.That(text.Contains("Attack "), Is.EqualTo(!hero));
            Assert.That(text.Contains("Defense "), Is.EqualTo(!hero));
            Assert.That(text.Contains("Command Rating "), Is.EqualTo(hero));
            Assert.That(text.Contains("Luck "), Is.EqualTo(hero));
            Assert.That(text, Does.Not.Contain("Resistance").And.Not.Contain("Activation"));
        }

        [Test]
        public void AttachmentsAndCombatRecordFollowAnEmptyLine()
        {
            var unit = AttachmentSlotTests.Body(AttachmentSlotTests.Host(hero: false));
            unit.Equipment = AttachmentSlotTests.Attachment(Game.Cards.AttachmentSlot.Equipment);
            unit.Equipment.displayName = "field-kit";
            unit.CombatRecord = new Game.Units.UnitCombatRecord { BattlesSurvived = 2, DamageDealt = 9, DamageTaken = 4, Kills = 1 };
            string text = UnitDetailFormatter.Format(unit, 0,
                default(UnityEngine.Color), default(UnityEngine.Color), "\nRecce\n  details");
            Assert.That(text, Does.Contain("details\n\nEquipment: field-kit\n\nBattles survived: 2"
                + "\nDamage dealt: 9\nDamage taken: 4\nKills: 1"));
            Assert.That(text, Does.EndWith("Kills: 1"));

            unit.Equipment = null;
            text = UnitDetailFormatter.Format(unit, 0, default(UnityEngine.Color), default(UnityEngine.Color), null);
            Assert.That(text, Does.Contain("Initiative 2\n\nBattles survived: 2"));
            Assert.That(text, Does.Not.Contain("\n\n\n"));

            Assert.That(UnitDetailFormatter.FormatBody(unit, null), Does.Not.Contain("Battles survived"),
                "A collection card definition has no combat record.");
        }

        [TestCase(false, new[] { "Attack 5", "Defense 3", "HP 10/10", "Move 6/6", "Range 2", "Initiative 2" })]
        [TestCase(true, new[] { "Command Rating 5", "Luck 4", "HP 10/10", "Move 6/6", "Initiative 2" })]
        public void StatsAreBulletedInCardFaceSlotOrderUnderACenteredTitle(bool hero, string[] expected)
        {
            var unit = AttachmentSlotTests.Body(AttachmentSlotTests.Host(hero: hero));
            unit.Name = "<b>detail-unit";
            unit.TypeTags.Clear();
            string text = UnitDetailFormatter.Format(unit, 0,
                default(UnityEngine.Color), default(UnityEngine.Color), null);
            string[] lines = text.Split('\n');

            Assert.That(lines[0], Is.EqualTo(
                "<align=center><b><size=+2><noparse><b>detail-unit</noparse></size></b></align>"));
            Assert.That(lines.Length, Is.GreaterThan(expected.Length));
            for (int i = 0; i < expected.Length; i++)
                Assert.That(lines[i + 1], Is.EqualTo("\u2022 " + expected[i]), $"stat line {i}");
            Assert.That(text.Split(new[] { "detail-unit" }, System.StringSplitOptions.None).Length, Is.EqualTo(2),
                "The name is shown exactly once.");
        }

        [Test]
        public void EquipmentDetailListsStatChangesInUnitSlotOrder()
        {
            var card = AttachmentSlotTests.Attachment(Game.Cards.AttachmentSlot.Equipment, Game.Cards.EquipmentStat.Range, 1);
            card.equipment.hostKinds.Remove(Game.Cards.EquipmentHostKind.Hero);
            card.equipment.statChanges.Add(new Game.Cards.EquipmentStatChange { stat = Game.Cards.EquipmentStat.Initiative, amount = -1 });
            card.equipment.statChanges.Add(new Game.Cards.EquipmentStatChange { stat = Game.Cards.EquipmentStat.HitPoints, amount = 4, isOverride = true });
            card.equipment.statChanges.Add(new Game.Cards.EquipmentStatChange { stat = Game.Cards.EquipmentStat.Attack, amount = 2 });

            Assert.That(EquipmentCardText.Description(card, null),
                Is.EqualTo("\u2022 Attack: +2\n\u2022 HP: 4\n\u2022 Range: +1\n\u2022 Initiative: -1"));
            Assert.That(EquipmentCardText.EffectSummary(card, null),
                Is.EqualTo("Range: +1, Initiative: -1, HP: 4, Attack: +2"), "The compact summary is unchanged.");
        }

        [Test]
        public void TemplateBodyIsSharedAndUsesSlotOrderForHeroesAndBuildings()
        {
            var hero = AttachmentSlotTests.Host(hero: true);
            string heroBody = UnitDetailFormatter.FormatCardBody(hero, null);
            Assert.That(heroBody, Does.StartWith("\u2022 Command Rating 5\n\u2022 Luck 4\n\u2022 HP 10/10\n\u2022 Move 6/6\n\u2022 Initiative 2"));
            Assert.That(heroBody, Does.Not.Contain("Attack ").And.Not.Contain("Battles survived"));
            Assert.That(Game.UI.CollectionCardDetail.Description(hero, null), Is.EqualTo(heroBody),
                "Collection and research/production read the same template body.");

            var building = new Game.Cards.CardDefinition
            {
                cardType = Game.Cards.CardType.Facility, defenseRating = 2, hitPoints = 6, luck = 1,
            };
            Assert.That(UnitDetailFormatter.FormatCardBody(building, null),
                Does.StartWith("\u2022 Level 1\n\u2022 Defense 2\n\u2022 Structure Points 6\n\u2022 Luck 1"));
        }

        [Test]
        public void TitleOwnedNameIsOmittedAndModifierIsSpacedFromStat()
        {
            var unit = AttachmentSlotTests.Body(AttachmentSlotTests.Host(hero: false));
            unit.Name = "detail-unit";
            string text = UnitDetailFormatter.Format(unit, 3,
                default(UnityEngine.Color), default(UnityEngine.Color), null, includeName: false);
            Assert.That(text, Does.Not.Contain("detail-unit"));
            Assert.That(text, Does.Match(@"Defense \d+ <color=#[0-9A-F]{6}>\(\+3\)</color>"));
        }
    }
}
#endif
