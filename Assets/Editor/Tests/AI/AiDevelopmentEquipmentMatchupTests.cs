#if UNITY_INCLUDE_TESTS
using Game.Ai;
using Game.Ai.V2;
using Game.Cards;
using Game.Combat;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using System.Collections.Generic;
using Game.Units;
using NUnit.Framework;

namespace Game.EditorTests
{
    // Regression coverage for the existing DevelopmentOpportunityEvaluator, not another scorer.
    public sealed class AiDevelopmentEquipmentMatchupTests
    {
        [Test]
        public void HandEquipmentMatchupRewardsARealCounterNotUnrelatedMobility()
        {
            var host = new CardData(new CardDefinition
            {
                cardType = CardType.Unit,
                attack = 2, defenseRating = 2, hitPoints = 8, initiative = 2,
            });
            var weapon = new EquipmentGrant();
            weapon.statChanges.Add(new EquipmentStatChange
            {
                stat = EquipmentStat.Attack, amount = 20,
            });
            var opportunity = new DevelopmentOpportunity
            {
                Card = new CardDefinition { cardType = CardType.Equipment, equipment = weapon },
                RecipientKind = DevRecipientKind.HandCard,
                RecipientCard = host,
            };
            var enemy = new ArmySnapshot
            {
                Members = new[]
                {
                    new WorthIt.DefenderProfile(defense: 14, hasCeramicArmor: false,
                        attack: 5, hitPoints: 8, initiative: 2),
                },
            };
            var snap = new WorldSnapshot
            {
                TrueWorld = new TrueWorldSnapshot { EnemyArmies = new[] { enemy } },
            };

            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat, Is.GreaterThan(0f),
                "A weapon that makes an otherwise impenetrable enemy damageable must improve fit");

            var mobility = new EquipmentGrant();
            mobility.statChanges.Add(new EquipmentStatChange
            {
                stat = EquipmentStat.MoveMax, amount = 3,
            });
            opportunity.Card = new CardDefinition
            {
                cardType = CardType.Equipment, equipment = mobility,
            };
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat, Is.Zero,
                "Movement alone cannot masquerade as an improvement in the battle roster");
            Assert.That(host.Equipment, Is.Null,
                "Valuation must not attach the preview to the actual card");
        }

        [Test]
        public void HandDefensiveEquipmentCanImproveMatchupAfterPenetrationAlreadyExists()
        {
            var host = new CardData(new CardDefinition
            {
                cardType = CardType.Unit,
                attack = 20, defenseRating = 1, hitPoints = 8, initiative = 2,
            });
            var armor = new EquipmentGrant();
            armor.statChanges.Add(new EquipmentStatChange
            {
                stat = EquipmentStat.Defense, amount = 20,
            });
            var opportunity = new DevelopmentOpportunity
            {
                Card = new CardDefinition { cardType = CardType.Equipment, equipment = armor },
                RecipientKind = DevRecipientKind.HandCard,
                RecipientCard = host,
            };
            var snap = new WorldSnapshot
            {
                TrueWorld = new TrueWorldSnapshot
                {
                    EnemyArmies = new[]
                    {
                        new ArmySnapshot
                        {
                            Members = new[]
                            {
                                new WorthIt.DefenderProfile(defense: 5, hasCeramicArmor: false,
                                    attack: 20, hitPoints: 8, initiative: 2),
                            },
                        },
                    },
                },
            };

            Assert.That(WorthIt.CanDamageAll(
                new[] { new WorthIt.DefenderProfile(1, false, attack: 20, hitPoints: 8, initiative: 2) },
                snap.TrueWorld.EnemyArmies[0].Members), Is.True,
                "The host must already have penetration so this regression exercises defensive value");
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat, Is.GreaterThan(0f),
                "A large defensive improvement must be visible through the active contextual combat delta");
            Assert.That(host.Equipment, Is.Null,
                "Projected defensive valuation must not mutate the hand card");
        }

        [Test]
        public void DeployedEquipmentMatchupUsesActualRosterWithoutMutatingItsRecipient()
        {
            var unit = new UnitData
            {
                Attack = 1, Defense = 2, Initiative = 2,
                HitPointsCurrent = 8, HitPointsMax = 8,
            };
            var army = new ArmyData();
            army.Members.Add(unit);
            var weapon = new EquipmentGrant();
            weapon.statChanges.Add(new EquipmentStatChange
            {
                stat = EquipmentStat.Attack, amount = 20,
            });
            var opportunity = new DevelopmentOpportunity
            {
                Card = new CardDefinition { cardType = CardType.Equipment, equipment = weapon },
                RecipientKind = DevRecipientKind.FieldUnit,
                RecipientUnit = unit,
            };
            var snap = new WorldSnapshot
            {
                TrueWorld = new TrueWorldSnapshot
                {
                    EnemyArmies = new[]
                    {
                        new ArmySnapshot
                        {
                            Members = new[]
                            {
                                new WorthIt.DefenderProfile(defense: 14, hasCeramicArmor: false,
                                    attack: 5, hitPoints: 8, initiative: 2),
                            },
                        },
                    },
                },
            };
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientUnit, snap).Combat, Is.GreaterThan(0f),
                "An existing field unit should benefit when its real army gains a new counter");

            var mobility = new EquipmentGrant();
            mobility.statChanges.Add(new EquipmentStatChange
            {
                stat = EquipmentStat.MoveMax, amount = 3,
            });
            opportunity.Card = new CardDefinition
            {
                cardType = CardType.Equipment, equipment = mobility,
            };
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientUnit, snap).Combat, Is.Zero,
                "Movement must not be mistaken for a combat improvement in a deployed roster");
            Assert.That(unit.Attack, Is.EqualTo(1));
            Assert.That(unit.Equipment, Is.Null);
            Assert.That(army.Members.Count, Is.EqualTo(1));
        }

        [Test]
        public void RecipientStatusDoesNotCreateValueWithoutARealDifference()
        {
            var hand = new DevelopmentOpportunity
            {
                RecipientKind = DevRecipientKind.HandCard,
                ExpectedGain = 10f,
            };
            var garrison = new DevelopmentOpportunity
            {
                RecipientKind = DevRecipientKind.GarrisonUnit,
                ExpectedGain = 10f,
            };
            var field = new DevelopmentOpportunity
            {
                RecipientKind = DevRecipientKind.FieldUnit,
                ExpectedGain = 10f,
            };

            float handValue = EquipmentUpgradeValuation.EquipmentUpgradeValue(hand);
            float garrisonValue = EquipmentUpgradeValuation.EquipmentUpgradeValue(garrison);
            float fieldValue = EquipmentUpgradeValuation.EquipmentUpgradeValue(field);

            Assert.That(garrisonValue, Is.EqualTo(handValue).Within(0.0001f));
            Assert.That(fieldValue, Is.EqualTo(handValue).Within(0.0001f),
                "Hand/garrison/field status must not recreate the removed fixed recipient multipliers");
        }

        [Test]
        public void KnownNeutralCompositionAffectsFitButUnknownNeutralAndHiddenHexDoNot()
        {
            var host = new CardData(new CardDefinition
            {
                cardType = CardType.Unit, attack = 1, defenseRating = 2, hitPoints = 8,
            });
            var weapon = new EquipmentGrant();
            weapon.statChanges.Add(new EquipmentStatChange
            {
                stat = EquipmentStat.Attack, amount = 20,
            });
            var opportunity = new DevelopmentOpportunity
            {
                Card = new CardDefinition { cardType = CardType.Equipment, equipment = weapon },
                RecipientKind = DevRecipientKind.HandCard, RecipientCard = host,
            };
            var defenders = new[]
            {
                new WorthIt.DefenderProfile(defense: 14, hasCeramicArmor: false,
                    attack: 5, hitPoints: 8),
            };
            var neutral = new ArmySnapshot
            {
                ArmyId = 77,
                Hex = new HexCoord(8, -3),
                Members = defenders,
            };
            var snap = new WorldSnapshot
            {
                Known = new KnownSnapshot
                {
                    NeutralSightings = new[]
                    {
                        new AiMapMemory.KnownEnemySighting(
                            new HexCoord(1, 1), null, "known neutral", 1, 14f, 5f,
                            defenders, armyId: 77),
                    },
                },
                TrueWorld = new TrueWorldSnapshot
                {
                    EnemyArmies = System.Array.Empty<ArmySnapshot>(),
                    NeutralArmies = new[] { neutral },
                },
            };

            float known = EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat;
            Assert.That(known, Is.GreaterThan(0f),
                "A legitimately sighted neutral may contribute its current composition to Production valuation");

            neutral.Hex = new HexCoord(-20, 19);
            float movedBehindFog = EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat;
            Assert.That(movedBehindFog, Is.EqualTo(known).Within(0.0001f),
                "The neutral's hidden live Hex must not enter Production valuation once identity is known");

            snap.Known.NeutralSightings = System.Array.Empty<AiMapMemory.KnownEnemySighting>();
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat, Is.EqualTo(AiEquipmentTestMath.IntrinsicAttack(20)).Within(0.0001f),
                "An unknown neutral must not become a Production threat merely because TrueWorld can see it (the efficiency value stands, no fabricated threat)");
        }

        [Test]
        public void KnownEventGuardImprovesEquipmentFitWithoutExposingAnUnknownEvent()
        {
            var host = new CardData(new CardDefinition
            {
                cardType = CardType.Unit, attack = 1, defenseRating = 2, hitPoints = 8,
            });
            var weapon = new EquipmentGrant();
            weapon.statChanges.Add(new EquipmentStatChange
            {
                stat = EquipmentStat.Attack, amount = 20,
            });
            var opportunity = new DevelopmentOpportunity
            {
                Card = new CardDefinition { cardType = CardType.Equipment, equipment = weapon },
                RecipientKind = DevRecipientKind.HandCard, RecipientCard = host,
            };
            var defenders = new[]
            {
                new WorthIt.DefenderProfile(defense: 14, hasCeramicArmor: false,
                    attack: 5, hitPoints: 8),
            };
            var guard = new AiMapMemory.GuardStrength(14f, 5f, defenders, "event guard");
            var snap = new WorldSnapshot
            {
                Known = new KnownSnapshot
                {
                    EventGuards = new[]
                    {
                        new KnownEventGuardSnapshot(new HexCoord(3, 4), guard, "event guard", 1),
                    },
                },
            };

            float visible = EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat;
            Assert.That(visible, Is.GreaterThan(0f),
                "An honestly observed event guard is a legitimate neutral composition witness");
            snap.Known.EventGuards = new[]
            {
                new KnownEventGuardSnapshot(new HexCoord(-15, 12), guard, "event guard", 1),
            };
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat, Is.EqualTo(visible).Within(0.0001f),
                "Location must not leak from an event witness into production valuation");

            snap.Known.EventGuards = System.Array.Empty<KnownEventGuardSnapshot>();
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat, Is.EqualTo(AiEquipmentTestMath.IntrinsicAttack(20)).Within(0.0001f),
                "An undiscovered event must not be fabricated as a Production target (the efficiency value stands, no fabricated threat)");
        }

        [Test]
        public void AirEnemyCompositionParticipatesInEquipmentMatchupValuation()
        {
            var host = new CardData(new CardDefinition
            {
                cardType = CardType.Unit, attack = 1, defenseRating = 2, hitPoints = 8,
                grantedAbilities = new List<string> { UnitAbilities.AntiAir },
            });
            var weapon = new EquipmentGrant();
            weapon.statChanges.Add(new EquipmentStatChange
            {
                stat = EquipmentStat.Attack, amount = 20,
            });
            var opportunity = new DevelopmentOpportunity
            {
                Card = new CardDefinition { cardType = CardType.Equipment, equipment = weapon },
                RecipientKind = DevRecipientKind.HandCard, RecipientCard = host,
            };
            var airArmy = new ArmySnapshot
            {
                IsAir = true,
                ArmyId = 501,
                Hex = new HexCoord(12, -7),
                Members = new[]
                {
                    new WorthIt.DefenderProfile(defense: 14, hasCeramicArmor: false,
                        typeTags: new[] { UnitTypeTag.Aircraft }, attack: 5, hitPoints: 8),
                },
            };
            var snap = new WorldSnapshot
            {
                TrueWorld = new TrueWorldSnapshot { EnemyArmies = new[] { airArmy } },
            };

            float withAir = EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat;
            Assert.That(withAir, Is.GreaterThan(0f),
                "Enemy aviation composition must reach the same contextual combat valuation as ground composition");

            airArmy.ArmyId = 999;
            airArmy.Hex = new HexCoord(-30, 22);
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat, Is.EqualTo(withAir).Within(0.0001f),
                "Aviation composition may affect valuation, but its hidden identity/position must not");

            snap.TrueWorld.EnemyArmies = System.Array.Empty<ArmySnapshot>();
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat, Is.LessThan(withAir),
                "Without the aviation witness AA falls back to the default share of air enemies");
        }

        [Test]
        public void HiddenEnemyCoordinatesAndIdentityCannotAffectCompositionOnlyFit()
        {
            var host = new CardData(new CardDefinition
            {
                cardType = CardType.Unit, attack = 1, defenseRating = 2, hitPoints = 8,
            });
            var weapon = new EquipmentGrant();
            weapon.statChanges.Add(new EquipmentStatChange
            {
                stat = EquipmentStat.Attack, amount = 20,
            });
            var opportunity = new DevelopmentOpportunity
            {
                Card = new CardDefinition { cardType = CardType.Equipment, equipment = weapon },
                RecipientKind = DevRecipientKind.HandCard, RecipientCard = host,
            };
            var enemy = new ArmySnapshot
            {
                ArmyId = 1, Hex = new HexCoord(3, 4),
                Members = new[]
                {
                    new WorthIt.DefenderProfile(defense: 14, hasCeramicArmor: false,
                        attack: 5, hitPoints: 8),
                },
            };
            var snap = new WorldSnapshot
            {
                TrueWorld = new TrueWorldSnapshot { EnemyArmies = new[] { enemy } },
            };
            float before = EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat;
            enemy.ArmyId = 900;
            enemy.Hex = new HexCoord(-10, 11);
            float after = EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat;
            Assert.That(after, Is.EqualTo(before).Within(0.0001f),
                "Only composition is permitted to reach equipment valuation, not a hidden target");

            snap.TrueWorld = null;
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(opportunity.Card, opportunity.RecipientCard, snap).Combat, Is.EqualTo(AiEquipmentTestMath.IntrinsicAttack(20)).Within(0.0001f),
                "With no composition available the original intrinsic equipment score must stand (the efficiency value stands, no fabricated threat)");
        }

        private static CardDefinition PolicyGear(EquipmentStat stat, int amount, bool flat = false)
        {
            var grant = new EquipmentGrant();
            grant.statChanges.Add(new EquipmentStatChange { stat = stat, amount = amount, isOverride = flat });
            return new CardDefinition { cardType = CardType.Equipment, equipment = grant };
        }

        private static CardDefinition PolicySkill(string ability)
        {
            var grant = new EquipmentGrant(); grant.addAbilities.Add(ability);
            return new CardDefinition { cardType = CardType.Equipment, equipment = grant };
        }

        private static WorldSnapshot PolicyWorld(params WorthIt.DefenderProfile[] opposition) =>
            new WorldSnapshot
            {
                Self = new SelfSnapshot { Deck = new[] { new CardDefinition
                    { cardType = CardType.Unit, attack = 6, defenseRating = 6, hitPoints = 6 } } },
                TrueWorld = new TrueWorldSnapshot { EnemyArmies = opposition.Length == 0
                    ? System.Array.Empty<ArmySnapshot>() : new[] { new ArmySnapshot { Members = opposition } } },
            };

        [Test]
        public void EquipmentWithoutFateChangeIsScoredWithoutProjectedFateKey()
        {
            var host = new CardData(new CardDefinition { cardType = CardType.Unit,
                attack = 3, defenseRating = 3, hitPoints = 5 });
            Assert.DoesNotThrow(() =>
                EquipmentUpgradeValuation.EquipmentDeltaParts(PolicyGear(EquipmentStat.Attack, 2), host));
        }

        [TestCase(AttachmentSlot.Equipment, false)]
        [TestCase(AttachmentSlot.Mutator, false)]
        [TestCase(AttachmentSlot.Equipment, true)]
        [TestCase(AttachmentSlot.Mutator, true)]
        public void FirstLiveAttachmentHasFullStatsAndIsScoredAgainstOpposition(AttachmentSlot slot, bool hero)
        {
            var unit = AttachmentSlotTests.Body(AttachmentSlotTests.Host(hero: hero));
            unit.HitPointsCurrent = 4; unit.MoveCurrent = 1; unit.LuckCurrent = 1;
            var attachment = AttachmentSlotTests.Attachment(slot,
                hero ? EquipmentStat.Luck : EquipmentStat.Attack, 2);
            var predicted = EquipmentSystem.PredictAttachment(attachment, unit);
            Assert.That(predicted.Stats.Keys, Is.EquivalentTo(
                EquipmentSystem.DefinitionStats(unit.OriginatingCard).Keys));
            Assert.That(predicted.Stats[EquipmentStat.HitPoints], Is.EqualTo(unit.HitPointsMax));
            Assert.That(predicted.Stats[EquipmentStat.Defense], Is.EqualTo(unit.Defense));
            var snap = PolicyWorld(new WorthIt.DefenderProfile(3, false, attack: 3, hitPoints: 5));
            var delta = EquipmentUpgradeValuation.EquipmentDeltaParts(attachment, unit, snap);
            Assert.That(delta.Total, Is.GreaterThan(0f));
            Assert.That(unit.Equipment, Is.Null);
            Assert.That(unit.Mutator, Is.Null);
            Assert.That(unit.HitPointsCurrent, Is.EqualTo(4));
            Assert.That(unit.MoveCurrent, Is.EqualTo(1));
            Assert.That(unit.LuckCurrent, Is.EqualTo(1));
            EquipmentSystem.ApplyAttachments(unit,
                slot == AttachmentSlot.Equipment ? attachment : null,
                slot == AttachmentSlot.Mutator ? attachment : null);
            Assert.That(unit.Attack, Is.EqualTo(predicted.Stats[EquipmentStat.Attack]));
            Assert.That(unit.LuckMax, Is.EqualTo(predicted.Stats[EquipmentStat.Luck]));
            Assert.That(unit.LuckCurrent, Is.EqualTo(hero ? 3 : 1));
            Assert.That(unit.HitPointsCurrent, Is.EqualTo(4));
            Assert.That(unit.MoveCurrent, Is.EqualTo(1));
        }

        [Test]
        public void AbsolutePenetrationBeatsSmallPercentageGainOnWeakScout()
        {
            var scout = new CardData(new CardDefinition { cardType = CardType.Unit,
                attack = 1, defenseRating = 1, hitPoints = 4 });
            var snap = PolicyWorld(new WorthIt.DefenderProfile(6, false, attack: 5, hitPoints: 6));
            float small = EquipmentUpgradeValuation.EquipmentDeltaParts(PolicyGear(EquipmentStat.Attack, 1), scout, snap).Total;
            float flat = EquipmentUpgradeValuation.EquipmentDeltaParts(PolicyGear(EquipmentStat.Attack, 8, true), scout, snap).Total;
            Assert.That(flat, Is.GreaterThan(small * 4f));
        }

        [Test]
        public void AlreadyArmouredBodyPrefersPenetrationOverSurplusArmour()
        {
            var body = new CardData(new CardDefinition { cardType = CardType.Unit,
                attack = 2, defenseRating = 12, hitPoints = 6 });
            var snap = PolicyWorld(new WorthIt.DefenderProfile(5, false, attack: 5, hitPoints: 6));
            float armour = EquipmentUpgradeValuation.EquipmentDeltaParts(PolicyGear(EquipmentStat.Defense, 3), body, snap).Total;
            float weapon = EquipmentUpgradeValuation.EquipmentDeltaParts(PolicyGear(EquipmentStat.Attack, 6), body, snap).Total;
            Assert.That(weapon, Is.GreaterThan(armour * 4f));
        }

        [Test]
        public void StrongAttackRealisesSplashButSeparateSingleBodyArmiesDoNot()
        {
            var body = new CardData(new CardDefinition { cardType = CardType.Unit,
                attack = 12, defenseRating = 4, hitPoints = 6 });
            var enemy = new WorthIt.DefenderProfile(3, false, attack: 4, hitPoints: 8);
            var snap = PolicyWorld(enemy, enemy, enemy);
            float splash = EquipmentUpgradeValuation.EquipmentDeltaParts(PolicySkill(UnitAbilities.Splash), body, snap).Total;
            float attack = EquipmentUpgradeValuation.EquipmentDeltaParts(PolicyGear(EquipmentStat.Attack, 1), body, snap).Total;
            Assert.That(splash, Is.GreaterThan(attack));
            snap.TrueWorld.EnemyArmies = new[] { new ArmySnapshot { Members = new[] { enemy } },
                new ArmySnapshot { Members = new[] { enemy } }, new ArmySnapshot { Members = new[] { enemy } } };
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(PolicySkill(UnitAbilities.Splash), body, snap).Total, Is.Zero);
        }

        [Test]
        public void PyrokineticNeedsBioAndDuplicateSkillHasNoMarginalValue()
        {
            var body = new CardData(new CardDefinition { cardType = CardType.Unit,
                attack = 8, defenseRating = 4, hitPoints = 6 });
            var pyro = PolicySkill(UnitAbilities.Pyrokinetic);
            var bio = PolicyWorld(new WorthIt.DefenderProfile(4, false, new[] { UnitTypeTag.Bio }, 4, 8));
            var machine = PolicyWorld(new WorthIt.DefenderProfile(4, false, new[] { UnitTypeTag.Mechanical }, 4, 8));
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(pyro, body, bio).Total, Is.GreaterThan(0));
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(pyro, body, machine).Total, Is.Zero);
            body.Definition.grantedAbilities.Add(UnitAbilities.Pyrokinetic);
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(pyro, body, bio).Total, Is.Zero);
        }

        [Test]
        public void UsefulReserveUpgradeDoesNotNeedKnownEnemyButStockDoesNotValueEmptyGear()
        {
            var body = new CardData(new CardDefinition { cardType = CardType.Unit,
                attack = 2, defenseRating = 4, hitPoints = 6 });
            var snap = PolicyWorld();
            var gain = EquipmentUpgradeValuation.EquipmentDeltaParts(PolicyGear(EquipmentStat.Attack, 8, true), body, snap);
            Assert.That(EquipmentUpgradeValuation.EquipmentUpgradeValue(gain), Is.GreaterThan(0));
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(new CardDefinition
                { cardType = CardType.Equipment, equipment = new EquipmentGrant() }, body, snap).Total, Is.Zero);
            snap.Development = new DevelopmentReadiness { UpgradeTargetCount = 1, SurplusFraction = 1 };
            Assert.That(ForceNeedModel.DevelopmentNeed(snap), Is.GreaterThan(0));
            Assert.That(ForceNeedModel.JustifiedForceNeed(snap).Witnessed, Is.False);
        }

        [Test]
        public void HeroPrefersFateMoveAndRecceToOrdinaryAttackOrCommand()
        {
            var hero = new CardData(new CardDefinition { cardType = CardType.Hero, luck = 2, moveMax = 2 });
            var snap = PolicyWorld();
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(PolicyGear(EquipmentStat.Attack, 10), hero, snap).Total, Is.Zero);
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(PolicyGear(EquipmentStat.CommandRating, 5), hero, snap).Total, Is.Zero);
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(PolicyGear(EquipmentStat.Luck, 1), hero, snap).Total, Is.GreaterThan(0));
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(PolicyGear(EquipmentStat.MoveMax, 1), hero, snap).Total, Is.GreaterThan(0));
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(PolicySkill("r1s2"), hero, snap).Total, Is.GreaterThan(0));
        }

        [Test]
        public void ExchangeExpectationMatchesExhaustiveTokensIncludingSecondaryArmour()
        {
            for (int a = 0; a <= 5; a++) for (int d = 0; d <= 5; d++)
            {
                var attackAbilities = new[] { UnitAbilities.CriticalDamage, UnitAbilities.Pyrokinetic };
                var tags = new[] { UnitTypeTag.Bio };
                var armour = new[] { UnitAbilities.CeramicArmor };
                double sum = 0, side = 0, hits = 0;
                int possibilities = 1 << (a + d);
                for (int mask = 0; mask < possibilities; mask++)
                {
                    int raw = 0;
                    for (int i = 0; i < a; i++) if ((mask & (1 << i)) != 0) raw++;
                    for (int i = 0; i < d; i++) if ((mask & (1 << (a + i))) != 0) raw--;
                    int damage = ChallengeResult.ApplyAbilityModifiers(System.Math.Max(0, raw), attackAbilities, tags, armour, AbilityMagnitudes.Default);
                    sum += System.Math.Min(damage, 6); if (damage > 0) hits++;
                    side += System.Math.Min(BattleSimulationKernel.SecondaryDamage(damage, armour, AbilityMagnitudes.Default), 6);
                }
                float expectation = BattleSimulationKernel.ExpectedExchangeDamage(a, d, attackAbilities, tags, armour, 6, out float chance);
                Assert.That(expectation, Is.EqualTo(sum / possibilities).Within(0.00001));
                Assert.That(chance, Is.EqualTo(hits / possibilities).Within(0.00001));
                float secondary = BattleSimulationKernel.ExpectedExchangeDamage(a, d, attackAbilities, tags, armour, 6, out _, true, armour);
                Assert.That(secondary, Is.EqualTo(side / possibilities).Within(0.00001));
            }
        }

        [Test]
        public void PreparationUsesItsKnownTargetAndChangingItInvalidatesAdmission()
        {
            var player = new PlayerSetupData();
            var body = new CardData(new CardDefinition { authoredKey = "scout", cardType = CardType.Unit,
                attack = 8, defenseRating = 4, hitPoints = 6 });
            var firstHex = new HexCoord(0, 0); var secondHex = new HexCoord(2, 0);
            var bio = new WorthIt.DefenderProfile(4, false, new[] { UnitTypeTag.Bio }, 4, 8);
            var mechanical = new WorthIt.DefenderProfile(4, false, new[] { UnitTypeTag.Mechanical }, 4, 8);
            var intent = new MissionIntent { Kind = MissionKind.Attack, Status = IntentStatus.Active,
                Objective = new AttackIntent { Preparation = true,
                    Target = AttackTargetRef.For(firstHex, new PlayerSetupData(), AttackTargetKind.Base),
                    TargetRoster = new List<StrikeRosterSlot> { new StrikeRosterSlot("scout", false, 1, ForceSource.Hand) } } };
            intent.IntentKey = MissionIntentKey.For(intent);
            try
            {
                MissionIntentRegistry.GetOrCreate(player).Put(intent);
                var snap = PolicyWorld(); snap.Observer = player;
                // The preparation picks its roster copies from physical units and hand cards.
                snap.Self.Hand = new[] { body };
                snap.Intents = MissionIntentRegistry.GetOrCreate(player);
                snap.Known = new KnownSnapshot { EventGuards = new[] {
                    new KnownEventGuardSnapshot(firstHex, new AiMapMemory.GuardStrength(4, 4, new[] { bio }), "bio", 1),
                    new KnownEventGuardSnapshot(secondHex, new AiMapMemory.GuardStrength(4, 4, new[] { mechanical }), "mechanical", 1) } };
                var pyro = PolicySkill(UnitAbilities.Pyrokinetic);
                string before = DevelopmentAdmission.Facts(snap, new[] { intent });
                Assert.That(EquipmentUpgradeValuation.EquipmentPurposeLabel(snap, body, null), Is.EqualTo("Attack"));
                float bioOnly = EquipmentUpgradeValuation.EquipmentDeltaParts(pyro, body, snap).Total;
                Assert.That(bioOnly, Is.GreaterThan(0));
                intent.Attack.Target = AttackTargetRef.For(secondHex, new PlayerSetupData(), AttackTargetKind.Base);
                Assert.That(DevelopmentAdmission.Facts(snap, new[] { intent }), Is.Not.EqualTo(before));
                Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(pyro, body, snap).Total, Is.Zero);
                intent.Attack.Target = AttackTargetRef.None;
                float noTarget = EquipmentUpgradeValuation.EquipmentDeltaParts(pyro, body, snap).Total;
                Assert.That(noTarget, Is.GreaterThan(0f).And.LessThan(bioOnly),
                    "An absent target is not a real objective at hex 0,0: the known compositions (one Bio, one "
                    + "Mechanical) are averaged, so Pyrokinetic pays on half of them only");
            }
            finally { MissionIntentRegistry.Clear(); }
        }

        // An Attack recipient is priced against the fight the Attack itself prices
        // (KnownOpposition.OnHex): an enemy army last seen on its own Base is still that site's
        // defender after its sighting expired. The old copy saw nothing on the hex and fell back
        // to the world composition.
        [Test]
        public void AttackRecipientIsPricedAgainstTheRememberedResidentOfTheTargetBase()
        {
            var player = new PlayerSetupData();
            var enemy = new PlayerSetupData { PlayerId = "enemy" };
            var body = new CardData(new CardDefinition { authoredKey = "scout", cardType = CardType.Unit,
                attack = 8, defenseRating = 4, hitPoints = 6 });
            var site = new HexCoord(3, 0);
            var bio = new WorthIt.DefenderProfile(4, false, new[] { UnitTypeTag.Bio }, 4, 8);
            var mechanical = new WorthIt.DefenderProfile(4, false, new[] { UnitTypeTag.Mechanical }, 4, 8);
            var intent = new MissionIntent { Kind = MissionKind.Attack, Status = IntentStatus.Active,
                Objective = new AttackIntent { Preparation = true,
                    Target = AttackTargetRef.For(site, enemy, AttackTargetKind.Base),
                    TargetRoster = new List<StrikeRosterSlot> { new StrikeRosterSlot("scout", false, 1, ForceSource.Hand) } } };
            intent.IntentKey = MissionIntentKey.For(intent);
            try
            {
                MissionIntentRegistry.GetOrCreate(player).Put(intent);
                var snap = PolicyWorld(mechanical); snap.Observer = player;
                snap.Self.Hand = new[] { body };
                snap.Intents = MissionIntentRegistry.GetOrCreate(player);
                snap.Known = new KnownSnapshot
                {
                    Buildings = new[] { new AiMapMemory.KnownBuilding(site, enemy, false, null, null, 0,
                        isBase: true, seenTurn: 2) },
                };
                var pyro = PolicySkill(UnitAbilities.Pyrokinetic);
                Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(pyro, body, snap).Total, Is.Zero,
                    "nothing known on the site: the world composition (Mechanical) gives Pyrokinetic nothing");
                string before = DevelopmentAdmission.Facts(snap, new[] { intent });
                snap.Known.RememberedArmies = new List<ReconObservation> { new ReconObservation {
                    ArmyId = 5, Owner = enemy, LastObservedHex = site, LastObservedTurn = 3,
                    Defenders = new[] { bio } } };
                Assert.That(DevelopmentAdmission.Facts(snap, new[] { intent }), Is.Not.EqualTo(before),
                    "the remembered resident is an input of the cached verdict");
                Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(pyro, body, snap).Total, Is.GreaterThan(0f),
                    "the remembered Bio resident is the Attack's fight");
            }
            finally { MissionIntentRegistry.Clear(); }
        }

        [Test]
        public void DeckBenchmarkAndScoutRequirementAreExactAdmissionInputs()
        {
            var player = new PlayerSetupData(); var snap = PolicyWorld(); snap.Observer = player;
            snap.Intents = MissionIntentRegistry.GetOrCreate(player);
            var intent = new MissionIntent { Kind = MissionKind.Scout, Status = IntentStatus.Active,
                PreferredMoverArmyId = 1, Objective = new ScoutIntent { Kind = ScoutTargetKind.Explore } };
            try
            {
                MissionIntentRegistry.GetOrCreate(player).Put(intent);
                string original = DevelopmentAdmission.Facts(snap, new[] { intent });
                snap.Self.Deck[0].defenseRating++;
                string deckChanged = DevelopmentAdmission.Facts(snap, new[] { intent });
                Assert.That(deckChanged, Is.Not.EqualTo(original));
                intent.Scout.RequiresStealth = true;
                Assert.That(DevelopmentAdmission.Facts(snap, new[] { intent }), Is.Not.EqualTo(deckChanged));
            }
            finally { MissionIntentRegistry.Clear(); }
        }

        [Test]
        public void ScoutAttachmentRouteInputsInvalidateDevelopmentAdmission()
        {
            var player = new PlayerSetupData();
            var actor = new ArmySnapshot { ArmyId = 1, Hex = new HexCoord(0, 0),
                IsSoloRecce = true, MemberCount = 1, CurrentMovement = 3, MaxMovement = 3 };
            var focus = new HexCoord(4, 0);
            var map = new MapKnowledgeSnapshot { AllHexes = new[] { actor.Hex, focus },
                ScoutHardBlockedHexes = new HashSet<HexCoord>(),
                VisibleArrivalBlockedHexes = new HashSet<HexCoord>() };
            var snap = new WorldSnapshot { Observer = player, Self = new SelfSnapshot { Armies = new[] { actor } },
                MapKnowledge = map };
                snap.Intents = MissionIntentRegistry.GetOrCreate(player);
            var intent = new MissionIntent { Kind = MissionKind.Scout, Status = IntentStatus.Active,
                PreferredMoverArmyId = actor.ArmyId,
                Objective = new ScoutIntent { Kind = ScoutTargetKind.Explore, FocusHex = focus } };
            try
            {
                MissionIntentRegistry.GetOrCreate(player).Put(intent);
                string before = DevelopmentAdmission.Facts(snap, new[] { intent });
                actor.Hex = new HexCoord(1, 0);
                string moved = DevelopmentAdmission.Facts(snap, new[] { intent });
                Assert.That(moved, Is.Not.EqualTo(before));
                actor.CurrentMovement = 0;
                string spent = DevelopmentAdmission.Facts(snap, new[] { intent });
                Assert.That(spent, Is.Not.EqualTo(moved));
                intent.Scout.FocusHex = new HexCoord(5, 0);
                string retargeted = DevelopmentAdmission.Facts(snap, new[] { intent });
                Assert.That(retargeted, Is.Not.EqualTo(spent), "a payload change must not rely on a rewritten intent key");
                map.VisibleArrivalBlockedHexes.Add(focus);
                string blocked = DevelopmentAdmission.Facts(snap, new[] { intent });
                Assert.That(blocked, Is.Not.EqualTo(retargeted));
                map.ExplorableUnknownFrac = 0.5f;
                string coverage = DevelopmentAdmission.Facts(snap, new[] { intent });
                Assert.That(coverage, Is.Not.EqualTo(blocked));
                snap.MapPathingVersion++;
                string terrain = DevelopmentAdmission.Facts(snap, new[] { intent });
                Assert.That(terrain, Is.Not.EqualTo(coverage));
                map.AllHexes = new[] { focus, new HexCoord(0, 0) };
                Assert.That(DevelopmentAdmission.Facts(snap, new[] { intent }), Is.EqualTo(terrain),
                    "enumeration order is not a route fact");
                snap.Known = new KnownSnapshot { EnemySightings = new[] {
                    new AiMapMemory.KnownEnemySighting(focus, player, "known", 1, 1, 1, null) } };
                string blind = DevelopmentAdmission.Facts(snap, new[] { intent });
                snap.Known.EnemySightings = new[] {
                    new AiMapMemory.KnownEnemySighting(focus, player, "known", 1, 1, 1, null,
                        recceRadius: 1, recceSpotStrength: 4) };
                Assert.That(DevelopmentAdmission.Facts(snap, new[] { intent }), Is.Not.EqualTo(blind),
                    "detector capability can change without changing the combat profile");
            }
            finally { MissionIntentRegistry.Clear(); }
        }

        [Test]
        public void SecondaryEffectsCoordinateBothSlotsAndRespectRemainingTargets()
        {
            var body = new CardData(new CardDefinition { cardType = CardType.Unit,
                attack = 12, defenseRating = 4, hitPoints = 6 });
            body.Equipment = PolicySkill(UnitAbilities.Splash);
            var scorcher = PolicySkill(UnitAbilities.Scorcher); scorcher.attachmentSlot = AttachmentSlot.Mutator;
            var bio = new WorthIt.DefenderProfile(3, false, new[] { UnitTypeTag.Bio }, 4, 8);
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(scorcher, body, PolicyWorld(bio, bio, bio)).Total, Is.Zero,
                "Splash already occupies both available secondary targets");
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(scorcher, body, PolicyWorld(bio, bio, bio, bio)).Total,
                Is.GreaterThan(0), "The remaining target makes Scorcher useful");
        }

        [Test]
        public void UsefulFateCannotCompensateForDisablingAssignedChallengeOperator()
        {
            var player = new PlayerSetupData();
            var definition = new CardDefinition { cardType = CardType.Hero, luck = 2, moveMax = 2 };
            definition.grantedAbilities.Add(UnitAbilities.Researcher);
            var hero = new UnitData { IsHero = true, LuckCurrent = 2, LuckMax = 2, MoveMax = 2, OriginatingCard = definition };
            hero.Abilities.Add(UnitAbilities.Researcher);
            var intent = new MissionIntent { Kind = MissionKind.Development, Status = IntentStatus.Active,
                Objective = new DevelopmentIntent { Hero = hero } };
            try
            {
                MissionIntentRegistry.GetOrCreate(player).Put(intent);
                var snap = PolicyWorld(); snap.Observer = player;
                snap.Intents = MissionIntentRegistry.GetOrCreate(player);
                var gear = PolicyGear(EquipmentStat.Luck, 5);
                Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(gear, hero, snap).Total, Is.GreaterThan(0));
                gear.equipment.removeAbilities.Add(UnitAbilities.Researcher);
                Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(gear, hero, snap).Total, Is.LessThan(0));
            }
            finally { MissionIntentRegistry.Clear(); }
        }

        // 2026-10-07 (user decision) — Regeneration restores 1 HP at the end of its owner's turn, between
        // battles: it is worth 0.5 x (Defense + HP) of its carrier, not a function of the enemy.
        [Test]
        public void RegenerationIsPricedFromTheCarriersDurabilityNotFromTheEnemy()
        {
            var body = new CardData(new CardDefinition { cardType = CardType.Unit,
                attack = 5, defenseRating = 3, hitPoints = 6 });
            var regen = PolicySkill(UnitAbilities.Regeneration);
            float weak = EquipmentUpgradeValuation.EquipmentDeltaParts(regen, body,
                PolicyWorld(new WorthIt.DefenderProfile(3, false, attack: 6, hitPoints: 6))).Total;
            float lethal = EquipmentUpgradeValuation.EquipmentDeltaParts(regen, body,
                PolicyWorld(new WorthIt.DefenderProfile(3, false, attack: 40, hitPoints: 6))).Total;
            Assert.That(weak, Is.GreaterThan(0f), "A wounded survivor heals at the end of its owner's turn");
            Assert.That(lethal, Is.LessThan(weak),
                "Healing pays only while the carrier lives to the tick: a lethal enemy leaves little to heal");
        }
    }
}
#endif
