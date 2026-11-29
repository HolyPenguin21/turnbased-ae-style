#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using Game.Ai.V2;
using Game.Cards;
using Game.Economy;
using Game.HexGrid;
using Game.Map;
using Game.Ai;
using Game.Players;
using Game.Units;
using UnityEngine;
using NUnit.Framework;

namespace Game.EditorTests
{
    // Regression coverage alongside AiProductionScoreAlignmentTests; no separate test harness.
    public sealed class AiIndependentDevelopmentTests
    {
        [TestCase(ResourceType.Human)]
        [TestCase(ResourceType.Energy)]
        [TestCase(ResourceType.Tech)]
        public void FacilityHeadroomIgnoresEveryUnusedResource(ResourceType unused)
        {
            var surplus = new ResourceBundle { Human = 1f, Energy = 1f, Materials = 0.8f, Tech = 1f };
            float before = DevelopmentOpportunityEvaluator.StepResourceHeadroom(surplus, new ResourceCost(materials: 2));
            surplus.Add(unused, -1f);
            Assert.That(DevelopmentOpportunityEvaluator.StepResourceHeadroom(surplus, new ResourceCost(materials: 2)),
                Is.EqualTo(before));
            surplus.Materials = 0f;
            Assert.That(DevelopmentOpportunityEvaluator.StepResourceHeadroom(surplus, new ResourceCost(materials: 2)), Is.Zero);
        }

        [Test]
        public void OperatorHeadroomUsesOnlyItsHumanAndTechBill()
        {
            var surplus = new ResourceBundle { Human = 0.9f, Tech = 0.7f };
            Assert.That(DevelopmentOpportunityEvaluator.StepResourceHeadroom(surplus,
                new ResourceCost(human: 1, tech: 1)), Is.EqualTo(0.7f));
            Assert.That(DevelopmentOpportunityEvaluator.StepResourceHeadroom(default, null), Is.EqualTo(1f),
                "A delivery with no resource bill has no resource blocker");
            Assert.That(DevelopmentOpportunityEvaluator.StepResourceHeadroom(default, new ResourceCost()), Is.EqualTo(1f));
        }

        // 2026-11-20 (owner, match Halden vs Orlan R2b) — Bolt Jax (Assembler, Support, move 2) led
        // #40 [Crawler] at Base (-1,-3); the Citadel Factory's walk priced the whole army every turn
        // and was refused T28-T35. A home hero leading bodies steps out alone; a combat commander
        // still moves its army whole, and a lone hero has nothing to leave behind.
        [Test]
        public void AHomeHeroLeadingBodiesIsDetachedForDelivery_ACombatCommanderIsNot()
        {
            var player = new PlayerSetupData();
            var assembler = new UnitData { Owner = player, IsHero = true, Name = "bolt", CommandRating = 3, MoveMax = 2 };
            assembler.Abilities.Add(UnitAbilities.Assembler);
            var body = new UnitData { Owner = player, Name = "crawler", MoveMax = 2 };
            var army = new ArmyData { Owner = player };
            army.Members.Add(assembler); army.Members.Add(body);
            Assert.That(AiArmyRoles.IsDetachedFieldDelivery(army, assembler), Is.True,
                "the Assembler leaves its Crawler and walks to the Factory alone");

            var commander = new UnitData { Owner = player, IsHero = true, Name = "nadia", CommandRating = 6, MoveMax = 3 };
            var led = new ArmyData { Owner = player };
            led.Members.Add(commander); led.Members.Add(new UnitData { Owner = player, MoveMax = 2 });
            Assert.That(AiArmyRoles.IsDetachedFieldDelivery(led, commander), Is.False,
                "a combat commander still moves its army whole");

            var lone = new ArmyData { Owner = player };
            lone.Members.Add(assembler);
            Assert.That(AiArmyRoles.IsDetachedFieldDelivery(lone, assembler), Is.False);
        }

        // 2026-11-20 (owner, match Halden vs Orlan T24-T27) — the Citadel garrison was full when
        // Bolt Jax reached the hand, and the garrison-only rule left the Factory "no_operator". The
        // game counts an operator in any own army on the hex: a full garrison yields a hero-only
        // bench (a new army there); a garrison with room stays the first place.
        [Test]
        public void FullGarrison_TheOperatorStandsOnAHeroBenchOnTheFacilityHex()
        {
            var player = new PlayerSetupData();
            var hex = new HexCoord(71, -9);
            try
            {
                ArmyRegistry.Clear();
                BuildingRegistry.Clear();
                var citadel = new BuildingData { Owner = player, Hex = hex };
                citadel.Abilities.Add(UnitAbilities.Barracks);
                BuildingRegistry.Register(hex, citadel);
                var commander = new UnitData { Owner = player, IsHero = true, Name = "vector", CommandRating = 2 };
                var garrison = new ArmyData { Owner = player, Hex = hex, IsGarrison = true };
                garrison.Members.Add(commander);
                garrison.Members.Add(new UnitData { Owner = player, Name = "body" });
                ArmyRegistry.Register(garrison);
                var operatorCard = new CardDefinition
                {
                    cardType = CardType.Hero, moveMax = 2, commandRating = 3,
                    requiredBuildingAbility = UnitAbilities.Barracks,
                    grantedAbilities = new List<string> { UnitAbilities.Assembler },
                };

                List<PlacementOption> full = PlacementSelector.FacilityOperatorPlacements(player, hex, operatorCard);
                Assert.That(full.Select(o => o.Kind), Has.No.Member(DeploymentKind.Garrison), "the garrison is full");
                Assert.That(full.Select(o => o.Kind), Has.Member(DeploymentKind.NewArmy),
                    "a hero-only bench on the facility hex");

                garrison.RemoveRosterMember(garrison.Members[1]);
                List<PlacementOption> room = PlacementSelector.FacilityOperatorPlacements(player, hex, operatorCard);
                Assert.That(room[0].Kind, Is.EqualTo(DeploymentKind.Garrison), "the garrison first while it has room");
            }
            finally
            {
                ArmyRegistry.Clear();
                BuildingRegistry.Clear();
            }
        }

        // 2026-11-20 (owner, P6) — a home hero is no combat body: Halden T28 played Bolt Jax for
        // "AGG needs FieldCombatPower" as the commander of a heroless army at Base (-1,-3).
        [Test]
        public void AHomeHeroCardNeverMatchesFieldCombatPower()
        {
            var assembler = new CardDefinition { cardType = CardType.Hero, moveMax = 2,
                grantedAbilities = new System.Collections.Generic.List<string> { UnitAbilities.Assembler } };
            var tagged = new CardDefinition { cardType = CardType.Hero, moveMax = 3 };
            tagged.unitTypeTags.Add(UnitTypeTag.Support);
            var combat = new CardDefinition { cardType = CardType.Hero, moveMax = 3 };
            Assert.That(MaterializationChainMatching.MatchesCapabilityDef(assembler, CapabilityKind.FieldCombatPower), Is.False);
            Assert.That(MaterializationChainMatching.MatchesCapabilityDef(tagged, CapabilityKind.FieldCombatPower), Is.False);
            Assert.That(MaterializationChainMatching.MatchesCapabilityDef(combat, CapabilityKind.FieldCombatPower), Is.True);
            Assert.That(MaterializationChainMatching.MatchesCapabilityDef(assembler, CapabilityKind.Hero), Is.True,
                "it stays a hero for Hero / operator demands");
        }

        [Test]
        public void OnlyANonCommanderHeroOfALedFieldArmyIsDetachedForDelivery()
        {
            var player = new PlayerSetupData();
            // The commander's CommandRating is the army's capacity; the rest must still fit it.
            var lead = new UnitData { Owner = player, IsHero = true, Name = "lead", CommandRating = 4 };
            var support = new UnitData { Owner = player, IsHero = true, Name = "support" };
            var army = new ArmyData { Owner = player };
            army.Members.Add(lead); army.Members.Add(support); army.Members.Add(new UnitData { Owner = player });
            Assert.That(AiArmyRoles.IsDetachedFieldDelivery(army, support), Is.True);
            Assert.That(AiArmyRoles.IsDetachedFieldDelivery(army, lead), Is.False, "the commander stays");
            var single = new ArmyData { Owner = player };
            single.Members.Add(lead);
            Assert.That(AiArmyRoles.IsDetachedFieldDelivery(single, lead), Is.False,
                "a one-hero army still moves whole (IsHeroLed)");
            army.IsGarrison = true;
            Assert.That(AiArmyRoles.IsDetachedFieldDelivery(army, support), Is.False, "garrisons use extraction");
        }

        [Test]
        public void PreparationSupportPathRequiresTheSameQualifiedRole()
        {
            var snapshot = new WorldSnapshot { Development = new DevelopmentReadiness
                { ProductionPreparationViable = true } };
            Assert.That(StrategicCardEvaluator.HasDevelopmentRolePath(snapshot, new[] { UnitAbilities.Assembler }), Is.True);
            Assert.That(StrategicCardEvaluator.HasDevelopmentRolePath(snapshot, new[] { UnitAbilities.Researcher }), Is.False);
            Assert.That(StrategicCardEvaluator.HasDevelopmentRolePath(snapshot, new[] { UnitAbilities.Barracks }), Is.False);
        }

        [Test]
        public void GeneratedOperatorBindingSurvivesAPShortageAndExpiresWithoutLeakingToAnotherSite()
        {
            var state = new MissionIntentState();
            var card = new CardData(new CardDefinition { cardType = CardType.Hero });
            var site = new HexCoord(1, 2);
            state.Development.RememberGeneratedDevelopmentOperator(card, site, ResearchProductionMode.Production, 2);
            Assert.That(state.Development.GeneratedOperatorFor(site, ResearchProductionMode.Production, 3), Is.SameAs(card));
            Assert.That(state.Development.CanUseGeneratedOperatorAt(card, new HexCoord(2, 2), ResearchProductionMode.Production, 3), Is.False);
            Assert.That(state.Development.CanUseGeneratedOperatorAt(card, site, ResearchProductionMode.Research, 3), Is.False);
            Assert.That(state.Development.CanUseGeneratedOperatorAt(card, site, ResearchProductionMode.Production, 3), Is.True);
            int expired = 3 + Math.Max(1, AiConfigV2.commitmentStallTurns);
            Assert.That(state.Development.GeneratedOperatorFor(site, ResearchProductionMode.Production, expired), Is.Null);
            Assert.That(state.Development.CanUseGeneratedOperatorAt(card, new HexCoord(2, 2), ResearchProductionMode.Production, expired), Is.True);
        }

        [Test]
        public void OutputForecastWithoutExecutableSourceIsNotAPreparationStep()
        {
            var output = new DevelopmentOpportunity { Card = new CardDefinition { cardType = CardType.Unit } };
            Assert.That(output.IsPreparation, Is.False);
            var preparation = new DevelopmentOpportunity { PreparationKind = DevelopmentPreparationKind.Operator };
            Assert.That(preparation.IsPreparation, Is.True);
            Assert.That(preparation.Card, Is.Null);
            Assert.That(preparation.RecipientCard, Is.Null);
        }

        [Test]
        public void GeneratedOperatorClaimProtectsOnlyItsExactPhysicalCard()
        {
            var reservation = new MaterializationReservation();
            var def = new CardDefinition { cardType = CardType.Hero };
            var operatorCard = new CardData(def) { ResearchProductionCreated = true };
            var unrelatedCard = new CardData(def) { ResearchProductionCreated = true };
            Assert.That(reservation.ClaimsDevelopmentOperatorCard(operatorCard), Is.False);
            reservation.ClaimDevelopmentOperatorCard(operatorCard);
            Assert.That(reservation.ClaimsDevelopmentOperatorCard(operatorCard), Is.True);
            Assert.That(reservation.ClaimsDevelopmentOperatorCard(unrelatedCard), Is.False,
                "Same-definition Hero copies must remain available for ordinary missions");
            Assert.That(reservation.ClaimsDevelopmentOperatorCard(null), Is.False);
        }

        [Test]
        public void MintedOperatorSurvivesTurnBoundaryAndOnlyItsPhysicalCardIsClaimed()
        {
            var persistent = new MissionIntentState();
            var factory = new HexCoord(3, -2);
            var definition = new CardDefinition { cardType = CardType.Hero };
            var minted = new CardData(definition) { ResearchProductionCreated = true };
            var otherCopy = new CardData(definition) { ResearchProductionCreated = true };
            persistent.Development.RememberGeneratedDevelopmentOperator(minted, factory,
                ResearchProductionMode.Production, 2);
            var nextTurn = new MaterializationReservation(); // not the T2 instance
            foreach (CardData card in persistent.Development.ReconcileGeneratedDevelopmentOperators(3,
                (c, site, mode) => site.Equals(factory)
                    && mode == ResearchProductionMode.Production))
                nextTurn.ClaimDevelopmentOperatorCard(card);
            Assert.That(nextTurn.ClaimsDevelopmentOperatorCard(minted), Is.True);
            Assert.That(nextTurn.ClaimsDevelopmentOperatorCard(otherCopy), Is.False);
        }

        [Test]
        public void MintedOperatorClaimReleasesOnInvalidDestinationAndFiniteExpiry()
        {
            var persistent = new MissionIntentState();
            var minted = new CardData(new CardDefinition { cardType = CardType.Hero });
            var factory = new HexCoord(3, -2);
            persistent.Development.RememberGeneratedDevelopmentOperator(minted, factory,
                ResearchProductionMode.Production, 2);
            var reservation = new MaterializationReservation();
            reservation.ClaimDevelopmentOperatorCard(minted);
            reservation.ReconcileDevelopmentOperatorCards(
                persistent.Development.ReconcileGeneratedDevelopmentOperators(3, (c, site, mode) => false));
            Assert.That(reservation.ClaimsDevelopmentOperatorCard(minted), Is.False,
                "Lost, staffed, contested or full factory must release its Hero");

            persistent.Development.RememberGeneratedDevelopmentOperator(minted, factory,
                ResearchProductionMode.Production, 2);
            int expiredTurn = 2 + System.Math.Max(1, AiConfigV2.commitmentStallTurns) + 1;
            Assert.That(persistent.Development.ReconcileGeneratedDevelopmentOperators(expiredTurn,
                (c, site, mode) => true), Is.Empty,
                "No permanent reservation when AP or structural availability never recovers");
        }

        [Test]
        public void GeneratedOperatorRequiresAuthenticQualifiedHeroAndPositiveChallengeChance()
        {
            var hero = new CardDefinition
            {
                cardType = CardType.Hero, authoredKey = "generated-assembler",
                grantedAbilities = new List<string> { UnitAbilities.Assembler },
            };
            var source = new GenerationStep { CardDef = hero, SuccessChance = 0.5f };
            Assert.That(DevelopmentOpportunityEvaluator.IsGeneratedOperatorCandidate(
                source, ResearchProductionMode.Production), Is.True);
            Assert.That(DevelopmentOpportunityEvaluator.IsGeneratedOperatorCandidate(
                source, ResearchProductionMode.Research), Is.False);

            source.SuccessChance = 0f;
            Assert.That(DevelopmentOpportunityEvaluator.IsGeneratedOperatorCandidate(
                source, ResearchProductionMode.Production), Is.False);
            source.SuccessChance = 0.5f;
            hero.authoredKey = null;
            Assert.That(DevelopmentOpportunityEvaluator.IsGeneratedOperatorCandidate(
                source, ResearchProductionMode.Production), Is.False);
            hero.authoredKey = "generated-assembler";
            hero.cardType = CardType.Unit;
            Assert.That(DevelopmentOpportunityEvaluator.IsGeneratedOperatorCandidate(
                source, ResearchProductionMode.Production), Is.False);
        }

        [Test]
        public void ProspectiveAviationStaysInCanonicalNonCombatLaneAndRequiresRealPlacement()
        {
            var plane = new CardDefinition
            {
                cardType = CardType.Unit, isAviation = true, authoredKey = "candidate-plane",
            };
            Assert.That(NonCombatCardPlayer.LaneFor(plane),
                Is.EqualTo(NonCombatCardPlayer.PlayKind.Aviation));
            float withoutRealFacility = NonCombatCardPlayer.ProjectedAviationInvestmentValue(
                plane, ResearchProductionMode.Production, new HexCoord(0, 0),
                null, null, null, null, null, null);
            Assert.That(withoutRealFacility, Is.EqualTo(float.NegativeInfinity),
                "An aviation-only catalog may justify investment only with a real airfield and operator");
        }

        [TestCase(CardType.Unit, CapabilityKind.FieldCombatPower)]
        [TestCase(CardType.Hero, CapabilityKind.Hero)]
        public void ProspectiveGeneratedBodyUsesCanonicalPlanAndCorrectSurplusCapability(
            CardType type, CapabilityKind expectedCapability)
        {
            var definition = new CardDefinition
            {
                cardType = type, authoredKey = "prospective-asset",
                resourceCost = new ResourceCost { energy = 4, materials = 3, tech = 0 },
            };
            var generation = new GenerationStep
            {
                CardDef = definition, SuccessChance = 0.8f,
                CardKey = "investment-preview:prospective-asset",
            };
            var option = new PlacementOption(new HexCoord(0, 0), DeploymentKind.NewArmy, null);
            var abilities = MaterializationChainMatching.EffectiveAbilities(definition, null);
            var plan = MaterializationPlanFactory.MakeGeneratedPlan(
                MaterializationChainKind.GenerateDeploy, null, generation,
                baseInHand: null, baseIdx: -1, generatedIsEquipment: false,
                opt: option, projected: abilities);
            plan.FinalCapability = MaterializationChainEnumerator.SurplusCapability(
                definition, abilities, option, scoutPortfolioFull: false);

            Assert.That(plan.GeneratedBaseDef, Is.SameAs(definition));
            Assert.That(plan.Generation, Is.SameAs(generation));
            Assert.That(plan.FinalCapability, Is.EqualTo(expectedCapability));
            Assert.That(plan.ResCost.energy, Is.EqualTo(4));
            Assert.That(plan.ResCost.materials, Is.EqualTo(3));
            Assert.That(plan.ResCost.tech, Is.Zero,
                "An irrelevant zero-Tech requirement cannot enter the prospective chain");
            Assert.That(plan.ApCost, Is.GreaterThanOrEqualTo(
                ResearchProductionSystem.AttemptApCost(definition)),
                "Prospective Unit/Hero valuation must include the real Challenge AP");
        }

        [Test]
        public void ResourceCostIgnoresStockpileOfResourceAbsentFromChain()
        {
            var snapshot = new WorldSnapshot
            {
                Self = new SelfSnapshot
                {
                    Stockpile = new ResourceBundle { Human = 12f, Energy = 12f, Materials = 8f },
                    PerTurnIncome = new ResourceBundle { Energy = 1f, Materials = 1f },
                    Hand = Array.Empty<CardData>(),
                    Deck = Array.Empty<CardDefinition>(),
                },
            };
            var cost = new ResourceCost { energy = 4, materials = 3, tech = 0 };
            float noTech = StrategicCardEvaluator.StrategicResourceCostValue(cost, snapshot);
            snapshot.Self.Stockpile = new ResourceBundle
            {
                Human = 12f, Energy = 12f, Materials = 8f, Tech = 100f,
            };
            float abundantTech = StrategicCardEvaluator.StrategicResourceCostValue(cost, snapshot);
            Assert.That(noTech, Is.EqualTo(abundantTech).Within(0.0001f),
                "An irrelevant Tech stockpile must not affect the price of an Energy/Materials chain");
        }

        [Test]
        public void UpgradePlanPricesTheWholeChallengeAndAttachmentExactlyOnce()
        {
            var equipment = new CardDefinition
            {
                cardType = CardType.Equipment,
                activationApCost = 2,
                resourceCost = new ResourceCost { energy = 4, materials = 3 },
            };
            var generation = new GenerationStep
            {
                CardDef = equipment, ProducesEquipment = true, CardKey = "factory:equipment",
            };
            var host = new CardData(new CardDefinition { cardType = CardType.Unit });
            var opportunity = new DevelopmentOpportunity
            {
                Card = equipment, Generation = generation, RecipientCard = host,
                RecipientKind = DevRecipientKind.HandCard, RecipientLabel = "hand:host",
            };
            var demand = new AxisDemand
            {
                RequestingAxis = DesireAxis.Development,
                Capability = CapabilityKind.CardUpgrade,
                DevOpportunity = opportunity,
            };

            MaterializationPlan plan = MaterializationPlanFactory.MakeDevelopmentUpgradePlan(demand);
            Assert.That(plan, Is.Not.Null);
            Assert.That(plan.ApCost, Is.EqualTo(ResearchProductionSystem.AttemptApCost(equipment)));
            Assert.That(plan.DeferredAttachmentAp, Is.EqualTo(2));
            float stagedScore = StrategicCardEvaluator.ScoreGeneratedEquipmentUpgrade(
                opportunity, plan, null, null, null, null);
            plan.ApCost += plan.DeferredAttachmentAp;
            plan.DeferredAttachmentAp = 0;
            Assert.That(StrategicCardEvaluator.ScoreGeneratedEquipmentUpgrade(
                opportunity, plan, null, null, null, null), Is.EqualTo(stagedScore).Within(0.0001f),
                "Splitting funding across turns must not discount the full prospective cost");
            Assert.That(plan.ResCost, Is.Not.Null);
            Assert.That(plan.ResCost.energy, Is.EqualTo(4));
            Assert.That(plan.ResCost.materials, Is.EqualTo(3));
            Assert.That(plan.ResCost.human, Is.Zero);
            Assert.That(plan.ResCost.tech, Is.Zero);
            Assert.That(plan.UpgradeTargetCard, Is.SameAs(host));
            Assert.That(plan.Generation, Is.SameAs(generation));
        }

    }

    // Requires the Unity runtime: verifies actual registry/preflight/admission contracts.
    // It does not simulate authoritative Challenge or movement transactions.
    public sealed class AiProductionStagedPreparationTests
    {
        private GameObject _selectorObject;
        private static readonly HexCoord Site = new HexCoord(91, -17);
        private PlayerSetupData _player;
        private PlayerRoot _root;
        private AiHandData _hand;
        private WorldSnapshot _snapshot;
        private AiTurnContext _ctx;
        private BuildingData _base;
        private ArmyData _garrison;
        private CardData _facility, _operator;
        private ResearchProductionCatalog _catalog;
        private FactionCardCatalog _cards;

        [SetUp]
        public void SetUp()
        {
            ArmyRegistry.Clear(); BuildingRegistry.Clear(); PlayerRootRegistry.Clear();
            MissionIntentRegistry.Clear(); DevelopmentInvestmentGate.Clear();
            StrategicResourceReservationLedger.ClearAll();
            _player = new PlayerSetupData();
            _root = PlayerRoot.Create(_player, "staged production test");
            PlayerRootRegistry.Register(_player, _root); _root.ActionPoints = 20;
            _base = new BuildingData { Owner = _player, Hex = Site, IsBase = true };
            _base.Abilities.Add(UnitAbilities.Barracks); BuildingRegistry.Register(Site, _base);
            _garrison = new ArmyData { Owner = _player, Hex = Site, IsGarrison = true };
            ArmyRegistry.Register(_garrison);
            _hand = new AiHandData(null, default, 0);
            _facility = new CardData(new CardDefinition
            {
                cardType = CardType.Facility, authoredKey = "test-factory",
                grantedAbilities = new List<string> { UnitAbilities.Production },
                resourceCost = new ResourceCost(materials: 2),
            });
            _operator = new CardData(new CardDefinition
            {
                cardType = CardType.Hero, authoredKey = "test-assembler", commandRating = 6,
                requiredBuildingAbility = UnitAbilities.Barracks,
                grantedAbilities = new List<string> { UnitAbilities.Assembler },
            });
            _hand.AddCard(_facility); _hand.AddCard(_operator);
            // A deployable output needs no attachment recipient or affordable future spend today.
            var output = new CardDefinition
                { cardType = CardType.Unit, authoredKey = "test-output", resourceCost = new ResourceCost(tech: 99) };
            _cards = ScriptableObject.CreateInstance<FactionCardCatalog>(); _cards.cards.Add(output);
            _catalog = ScriptableObject.CreateInstance<ResearchProductionCatalog>(); _catalog.cardCatalogs.Add(_cards);
            _catalog.productionCards.Add(new ResearchProductionEntry { cardKey = output.authoredKey });
            // The deployment preflight that qualifies a hand operator needs the scene's controller.
            _selectorObject = new GameObject("staged preparation deployment controller"); _selectorObject.SetActive(false);
            _ctx = new AiTurnContext { TurnNumber = 2, ResearchProductionCatalog = _catalog,
                HexSelection = _selectorObject.AddComponent<HexSelectionController>() };
            _snapshot = new WorldSnapshot
            {
                Observer = _player, TurnNumber = 2,
                Self = new SelfSnapshot { BaseHexes = new[] { Site }, Armies = Array.Empty<ArmySnapshot>(),
                    Hand = _hand.Hand, Deck = Array.Empty<CardDefinition>() },
                Development = new DevelopmentReadiness(),
                Economy = new EconomyStanding { PerType = Array.Empty<EconomyResourceStanding>() },
            };
        }

        [TearDown]
        public void TearDown()
        {
            ArmyRegistry.Clear(); BuildingRegistry.Clear(); PlayerRootRegistry.Clear();
            MissionIntentRegistry.Clear(); DevelopmentInvestmentGate.Clear();
            StrategicResourceReservationLedger.ClearAll(); ResourceStarvationRegistry.Clear();
            if (_catalog != null) UnityEngine.Object.DestroyImmediate(_catalog);
            if (_cards != null) UnityEngine.Object.DestroyImmediate(_cards);
            if (_root != null) UnityEngine.Object.DestroyImmediate(_root.gameObject);
            if (_selectorObject != null) UnityEngine.Object.DestroyImmediate(_selectorObject);
        }

        private List<DevelopmentOpportunity> Facts(IReadOnlyList<MissionIntent> intents = null) =>
            DevelopmentOpportunityEvaluator.PreparationFacts(_snapshot, _player, _root, _hand, _ctx, intents);

        [Test, Category("UnityEngine")]
        public void ReservedBaseWaitingForDeliveryCreatesNoFalseCardApDemand()
        {
            _hand.Hand.Clear();
            var card = new CardData(new CardDefinition { cardType = CardType.Base, apCost = 4 });
            _hand.AddCard(card);
            var reservation = new MaterializationReservation();
            reservation.ClaimedEconomyBuildCards.Add(card);
            _snapshot.Self.Hand = _hand.Hand;
            _root.ActionPoints = 14;
            var inv = CapabilityInventory.Build(_snapshot, _player, null);
            float work = MaterializationCandidateBuilder.PhaseBWitnessedApWorkload(_snapshot, _player,
                _root, _hand, _ctx, inv, null, reservation, out int usefulCards, turnEndMeasurement: true) ?? 0f;
            var measure = ApTurnPressure.Measure(_player, _root, _hand, _ctx, 18, null, work, usefulCards);
            Assert.That(work, Is.Zero);
            Assert.That(measure.CardsUnmet, Is.Zero);
            Assert.That(measure.Demand, Is.EqualTo(4f));
        }

        [TestCase(false)]
        [TestCase(true)]
        [Category("UnityEngine")]
        public void EndTurnCardWorkRelaxesApButPreservesPhysicalResources(bool lacksTech)
        {
            var controllerObject = new GameObject("AP workload deployment dependency");
            controllerObject.SetActive(false);
            try
            {
                _ctx.HexSelection = controllerObject.AddComponent<HexSelectionController>();
                _hand.Hand.Clear();
                var card = new CardData(new CardDefinition { cardType = CardType.Unit,
                    authoredKey = "test.useful-work", attack = 5, defenseRating = 2, hitPoints = 5,
                    moveMax = 2, range = 2, initiative = 2, apCost = 2, activationApCost = 1,
                    requiredBuildingAbility = UnitAbilities.Barracks,
                    resourceCost = lacksTech ? new ResourceCost(tech: 99) : null });
                _hand.AddCard(card); _snapshot.Self.Hand = _hand.Hand; _root.ActionPoints = 0;
                Assert.That(CardPlayExecutor.Preflight(_player, _root, _hand, _ctx,
                    CardPlayPlan.Into(card, Site, DeploymentKind.Garrison, _garrison),
                    out string preflightReason, resourceForecast: true), Is.True, preflightReason);
                var inv = CapabilityInventory.Build(_snapshot, _player, null);
                float work = MaterializationCandidateBuilder.PhaseBWitnessedApWorkload(_snapshot, _player,
                    _root, _hand, _ctx, inv, null, new MaterializationReservation(),
                    out int usefulCards, turnEndMeasurement: true) ?? 0f;
                Assert.That(work > 0f, Is.EqualTo(!lacksTech));
                Assert.That(usefulCards, Is.EqualTo(lacksTech ? 0 : 1));
            }
            finally
            {
                _ctx.HexSelection = null;
                UnityEngine.Object.DestroyImmediate(controllerObject);
            }
        }
        private List<DevelopmentOpportunity> Admitted() => DevelopmentOpportunityEvaluator.Enumerate(
            _snapshot, _player, _root, _hand, _ctx, null);
        private void OpenMaterialsWindow()
        {
            _snapshot.Development.InvestmentSurplusByType.Materials = 1f;
            _snapshot.TurnNumber = 1; DevelopmentInvestmentGate.Observe(_player, _snapshot);
            _snapshot.TurnNumber = 2; DevelopmentInvestmentGate.Observe(_player, _snapshot);
        }

        [Test]
        public void BothFirstStepsExistWithoutSpecificProductOrRecipient()
        {
            var steps = Facts();
            Assert.That(steps.Select(o => o.PreparationKind), Is.EquivalentTo(new[]
                { (DevelopmentPreparationKind?)DevelopmentPreparationKind.Facility, DevelopmentPreparationKind.Operator }));
            Assert.That(steps.All(o => o.Card == null && o.RecipientCard == null && o.RecipientUnit == null), Is.True);
            Assert.That(steps.Single(o => o.PreparationKind == DevelopmentPreparationKind.Facility).StageResourceCost.tech, Is.Zero);
            // The operator card's effective play cost: present but empty for a free card.
            Assert.That(StrategicCardEvaluator.ResourceCostSum(steps.Single(o =>
                o.PreparationKind == DevelopmentPreparationKind.Operator).StageResourceCost), Is.Zero);
        }

        [TestCase(false, false)]
        [TestCase(true, true)]
        public void MutatorPreparationRequiresCompatibleHostIncludingTheRemainingDeck(bool bio, bool viable)
        {
            var output = AttachmentSlotTests.Attachment(AttachmentSlot.Mutator);
            output.authoredKey = "test-output";
            _cards.cards[0] = output;
            _snapshot.Self.Deck = new[] { AttachmentSlotTests.Host(bio: bio) };
            Assert.That(Facts().Count > 0, Is.EqualTo(viable));
            Assert.That(DevelopmentOpportunityEvaluator.SelectedPreparationSite(ResearchProductionMode.Production,
                _snapshot, _player, _hand, _ctx, Array.Empty<MissionIntent>()), Is.Null,
                "Without a standing operator no site is pinned merely by potential hosts.");
        }

        [Test]
        public void MutatorPreparationUsesTheResolvedOutputAndAFreeHandSlot()
        {
            var output = AttachmentSlotTests.Attachment(AttachmentSlot.Mutator);
            output.authoredKey = "resolved-mutator";
            _cards.cards.Add(output);
            _catalog.productionCards[0].resultCardKey = output.authoredKey;
            var host = new CardData(AttachmentSlotTests.Host());
            _hand.AddCard(host);
            Assert.That(Facts(), Is.Not.Empty);
            host.Mutator = output;
            Assert.That(Facts(), Is.Empty,
                "A deployable blueprint must not hide an unusable attachment result.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OperatorInTransitLosesItsPurposeWhenTheLastCompatibleHostDisappears(bool facilityBuilt)
        {
            AiHandRegistry.Clear();
            try
            {
                var output = AttachmentSlotTests.Attachment(AttachmentSlot.Mutator);
                output.authoredKey = "test-output";
                _cards.cards[0] = output;
                if (facilityBuilt)
                {
                    var facility = new FacilityData(); facility.Abilities.Add(UnitAbilities.Production);
                    _base.FacilitySlots[0] = facility;
                }
                AiHandData liveHand = AiHandRegistry.GetOrCreate(_player, null, 0);
                liveHand.AddCard(_facility);
                var host = new CardData(AttachmentSlotTests.Host()); liveHand.AddCard(host);
                var hero = new UnitData { Owner = _player, IsHero = true, Name = "incoming assembler",
                    HitPointsMax = 6, HitPointsCurrent = 6, MoveMax = 3, MoveCurrent = 3, ActivationApCost = 1 };
                hero.Abilities.Add(UnitAbilities.Assembler);
                var army = new ArmyData { Owner = _player, Hex = new HexCoord(90, -17) };
                army.Members.Add(hero); ArmyRegistry.Register(army);
                var target = new DevelopmentMissionTarget { FacilityHex = Site,
                    Mode = ResearchProductionMode.Production, Hero = hero,
                    HeroKey = GenerationSource.StableHeroKey(hero), SourceArmyId = army.Id };
                var intent = new MissionIntent { Kind = MissionKind.Development, Status = IntentStatus.Active,
                    PreferredMoverArmyId = army.Id, CreatedTurn = 2, Objective = new DevelopmentIntent {
                        FacilityHex = Site, Mode = target.Mode, Hero = hero, HeroKey = target.HeroKey } };
                intent.IntentKey = MissionIntentKey.For(intent);
                MissionIntentState state = MissionIntentRegistry.GetOrCreate(_player); state.Put(intent);
                _snapshot.Intents = state;
                _snapshot.Self.Armies = new[] { WorldAnalysis.ToArmySnapshot(army, _player, true, 0, null) };
                var pm = new ProvisionedMission { Kind = MissionKind.Development,
                    MoverArmyId = army.Id, DevelopmentTarget = target };
                Assert.That(MissionRevalidator.Validate(_player, _root, _ctx, pm), Is.EqualTo(MissionValidity.Valid));
                Assert.That(MissionContinuityLayer.ResolveActive(_player, _snapshot,
                    ctx: _ctx, refreshSafeRoutes: false), Does.Contain(intent));

                var blocker = new ArmyData { Owner = new PlayerSetupData(), Hex = Site };
                blocker.Members.Add(new UnitData { Owner = blocker.Owner, HitPointsMax = 5, HitPointsCurrent = 5 });
                ArmyRegistry.Register(blocker);
                Assert.That(MissionRevalidator.Validate(_player, _root, _ctx, pm),
                    Is.EqualTo(MissionValidity.StaleUnaffordable), "a contest waits while the structural purpose survives");
                Assert.That(MissionContinuityLayer.ResolveActive(_player, _snapshot,
                    ctx: _ctx, refreshSafeRoutes: false), Does.Contain(intent));
                ArmyRegistry.Unregister(blocker);

                liveHand.RemoveCard(host);
                int ap = _root.ActionPoints, movement = army.CurrentMovement;
                Assert.That(MissionRevalidator.Validate(_player, _root, _ctx, pm),
                    Is.EqualTo(MissionValidity.StaleTargetInvalidated));
                Assert.That(MissionContinuityLayer.ResolveActive(_player, _snapshot,
                    ctx: _ctx, refreshSafeRoutes: false), Has.No.Member(intent));
                Assert.That(state.All, Is.Empty, "the pointless delivery must stop claiming its actor");
                Assert.That(_root.ActionPoints, Is.EqualTo(ap));
                Assert.That(army.CurrentMovement, Is.EqualTo(movement));
            }
            finally { AiHandRegistry.Clear(); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StalePreparationCardDemandCannotSpendAfterPurposeDisappears(bool operatorCard)
        {
            var output = AttachmentSlotTests.Attachment(AttachmentSlot.Mutator);
            output.authoredKey = "test-output"; _cards.cards[0] = output;
            var host = new CardData(AttachmentSlotTests.Host()); _hand.AddCard(host);
            _facility.Definition.resourceCost = new ResourceCost();
            _facility.Definition.apCost = 0;
            DevelopmentOpportunity opportunity = Facts().Single(o => o.PreparationKind == (operatorCard
                ? DevelopmentPreparationKind.Operator : DevelopmentPreparationKind.Facility));
            var demand = new AxisDemand { RequestingAxis = DesireAxis.Development,
                Capability = operatorCard ? CapabilityKind.DevelopmentOperator : CapabilityKind.DevelopmentInfrastructure,
                TargetHex = Site, DevelopmentOperatorMode = ResearchProductionMode.Production,
                DevOpportunity = opportunity };
            var candidate = typeof(InfrastructureFulfillment).GetMethod(operatorCard
                ? "BuildDevelopmentOperatorCandidate" : "BuildDevelopmentCandidate",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            object[] args = { _snapshot, _player, _root, _hand, _ctx, demand,
                operatorCard ? (object)new MaterializationReservation() : Array.Empty<MissionIntent>(),
                null /* witnessedUsefulApDemand */ };
            Assert.That(candidate.Invoke(null, args), Is.Not.Null, "the original demand has a legal funded candidate");
            int ap = _root.ActionPoints;
            _hand.RemoveCard(host);
            Assert.That(candidate.Invoke(null, args), Is.Null,
                "a prior demand must re-read applicability after another action removed the last host");
            Assert.That(_hand.Hand, Does.Contain(operatorCard ? _operator : _facility));
            Assert.That(_root.ActionPoints, Is.EqualTo(ap));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void GeneratedOperatorClaimTracksStructuralPurposeWithoutWaitingForExpiry(bool facilityBuilt)
        {
            var output = AttachmentSlotTests.Attachment(AttachmentSlot.Mutator);
            output.authoredKey = "test-output"; _cards.cards[0] = output;
            if (facilityBuilt)
            {
                var facility = new FacilityData(); facility.Abilities.Add(UnitAbilities.Production);
                _base.FacilitySlots[0] = facility;
            }
            var host = new CardData(AttachmentSlotTests.Host()); _hand.AddCard(host);
            _operator.ResearchProductionCreated = true;
            var state = new MissionIntentState();
            state.Development.RememberGeneratedDevelopmentOperator(_operator, Site,
                ResearchProductionMode.Production, _ctx.TurnNumber);
            var reservation = new MaterializationReservation();
            _root.ActionPoints = 0;
            InfrastructureFulfillment.RestoreGeneratedOperatorClaims(_player, state, _hand,
                _ctx.TurnNumber, reservation, _ctx);
            Assert.That(reservation.ClaimsDevelopmentOperatorCard(_operator), Is.True,
                "temporary lack of AP must not release a structurally justified card");
            _hand.RemoveCard(host);
            InfrastructureFulfillment.RestoreGeneratedOperatorClaims(_player, state, _hand,
                _ctx.TurnNumber, reservation, _ctx);
            Assert.That(reservation.ClaimsDevelopmentOperatorCard(_operator), Is.False);
            Assert.That(state.Development.GeneratedOperatorFor(Site,
                ResearchProductionMode.Production, _ctx.TurnNumber), Is.Null,
                "loss of purpose releases the durable binding in the same turn, without waiting for TTL");
            Assert.That(_hand.Hand, Does.Contain(_operator));
            Assert.That(_root.ActionPoints, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DeferredDevelopmentExtractionRechecksPurposeAndContestBeforeAnyMutation(bool contested)
        {
            AiHandRegistry.Clear();
            try
            {
                var output = AttachmentSlotTests.Attachment(AttachmentSlot.Mutator);
                output.authoredKey = "test-output"; _cards.cards[0] = output;
                AiHandData liveHand = AiHandRegistry.GetOrCreate(_player, null, 0);
                liveHand.AddCard(_facility);
                var host = new CardData(AttachmentSlotTests.Host()); liveHand.AddCard(host);
                var source = new ArmyData { Owner = _player, Hex = new HexCoord(90, -17), IsGarrison = true };
                var hero = new UnitData { Owner = _player, IsHero = true, Name = "delivery", CommandRating = 12,
                    HitPointsMax = 6, HitPointsCurrent = 6, MoveMax = 3, MoveCurrent = 3 };
                hero.Abilities.Add(UnitAbilities.Assembler); source.Members.Add(hero);
                for (int i = 0; i < AiConfig.secureBaseMinNonHeroUnits; i++)
                    source.Members.Add(new UnitData { Owner = _player, HitPointsMax = 5, HitPointsCurrent = 5 });
                ArmyRegistry.Register(source);
                Assert.That(AiArmyRoles.CanSpareGarrisonMember(_player, source, hero), Is.True);
                Assert.That(DevelopmentOpportunityEvaluator.IsPreparationSite(_player, Site,
                    ResearchProductionMode.Production, ctx: _ctx), Is.True);
                var pm = new ProvisionedMission { Kind = MissionKind.Development, ExecutionHex = source.Hex,
                    EconomyExtractionGarrisonArmyId = source.Id,
                    EconomyExtractionPlan = ReusableArmySelector.GarrisonExtractionCandidate.Yes(
                        ReusableArmySelector.GarrisonExtractionTier.Create, hero, null, ArmyActions.CreateArmyApCost),
                    ClaimedAp = ArmyActions.CreateArmyApCost,
                    DevelopmentTarget = new DevelopmentMissionTarget { FacilityHex = Site,
                        Mode = ResearchProductionMode.Production, Hero = hero } };
                if (contested)
                {
                    var blocker = new ArmyData { Owner = new PlayerSetupData(), Hex = Site };
                    blocker.Members.Add(new UnitData { Owner = blocker.Owner, HitPointsMax = 5, HitPointsCurrent = 5 });
                    ArmyRegistry.Register(blocker);
                }
                else liveHand.RemoveCard(host);
                int ap = _root.ActionPoints, armies = ArmyRegistry.AllForOwner(_player).Count();
                int version = WorldDeltaLifecycle.Current;
                var result = new ExecutionResult();
                Assert.That(DevelopmentExecutor.TryApplyPendingExtraction(_player, _root, _ctx, pm, result, ap),
                    Is.True);
                Assert.That(result.StopReason, Is.EqualTo(contested
                    ? ExecutionStopReason.NoSafeStep : ExecutionStopReason.TargetInvalidated));
                Assert.That(result.ActorMaterialized, Is.False);
                Assert.That(source.Members, Does.Contain(hero));
                Assert.That(ArmyRegistry.AllForOwner(_player).Count(), Is.EqualTo(armies));
                Assert.That(_root.ActionPoints, Is.EqualTo(ap));
                Assert.That(WorldDeltaLifecycle.Current, Is.EqualTo(version));
            }
            finally { AiHandRegistry.Clear(); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FreeOperatorCanComeFirstWhenFacilityIsUnaffordableOrStillInDeck(bool facilityInDeck)
        {
            if (facilityInDeck)
            {
                _hand.RemoveCard(_facility); _snapshot.Self.Deck = new[] { _facility.Definition };
            }
            var steps = Admitted();
            Assert.That(steps, Has.Count.EqualTo(1));
            Assert.That(steps[0].PreparationKind, Is.EqualTo(DevelopmentPreparationKind.Operator));
            Assert.That(ResearchProductionSystem.IsEligible(_player, Site, ResearchProductionMode.Production, out _), Is.False);
        }

        // 2026-10-08 — the walk of an existing hero is a TaskScore: the card-scale facility value
        // (nonCombatFacilityValue) must be read through the one conversion, or the 2 AP container
        // alone (2 TaskScore) always outweighs it (1.1) and the delivery is never admitted.
        [Test]
        public void RemoteOperatorDeliveryIsValuedOnTheTaskScoreScale()
        {
            var farHex = new HexCoord(Site.Q + 1, Site.R);
            var facility = new FacilityData(); facility.Abilities.Add(UnitAbilities.Production);
            _base.FacilitySlots[0] = facility;
            _hand.RemoveCard(_operator); _hand.RemoveCard(_facility);
            // Movement to walk the one hex; a 0-MP hero has no route to the site.
            var hero = new UnitData { Owner = _player, IsHero = true, Name = "remote", MoveMax = 2, MoveCurrent = 2 };
            hero.Abilities.Add(UnitAbilities.Assembler);
            var far = new ArmyData { Owner = _player, Hex = farHex, IsGarrison = true };
            far.Members.Add(hero); far.Members.Add(new UnitData { Owner = _player });
            ArmyRegistry.Register(far);
            var mapObject = new GameObject("TestHexMap");
            try
            {
                var map = mapObject.AddComponent<HexMap>();
                var data = new Dictionary<HexCoord, Game.Terrain.TerrainTypeEntry>
                {
                    [Site] = new Game.Terrain.TerrainTypeEntry { moveCost = 1 },
                    [farHex] = new Game.Terrain.TerrainTypeEntry { moveCost = 1 },
                };
                map.SetData(10, 1f, data);
                _ctx.Map = map;
                DevelopmentOpportunity step = Admitted().SingleOrDefault(o => o.IsPreparation);
                Assert.That(step, Is.Not.Null, "A free operator one hex away is a worthwhile delivery");
                Assert.That(step.PreparationExistingHero, Is.SameAs(hero));
                float benefit = ActionPrice.CardScoreToTaskScore(AiConfigV2.nonCombatFacilityValue);
                Assert.That(step.WorldTaskScore.Value, Is.LessThan(benefit),
                    "the delivery's net is its benefit minus a real price");
                Assert.That(step.WorldTaskScore.Value, Is.GreaterThan(0f));
            }
            finally { UnityEngine.Object.DestroyImmediate(mapObject); }
        }

        // 2026-11-29 (owner) — every Development opportunity ranks by the card score Phase A decides
        // it by. Before, a READY output ranked by an uncosted world value capped at 8, so two equally
        // strong outputs tied and the authored key chose the one the Economy forecast carried.
        [Test]
        public void ReadyOutputsRankByTheirCardScoreAndTheForecastCarriesTheBestOne()
        {
            var facility = new FacilityData(); facility.Abilities.Add(UnitAbilities.Production);
            _base.FacilitySlots[0] = facility;
            _hand.RemoveCard(_operator); _hand.RemoveCard(_facility);
            var hero = new UnitData { Owner = _player, IsHero = true, Name = "assembler" };
            hero.Abilities.Add(UnitAbilities.Assembler);
            UnitData body = AttachmentSlotTests.Body(); body.Owner = _player;
            var crew = new ArmyData { Owner = _player, Hex = Site };
            crew.Members.Add(hero); crew.Members.Add(body);
            ArmyRegistry.Register(crew);
            // The same gain; the dear one comes first by its key, the cheap one by its card score.
            CardDefinition dear = AttachmentSlotTests.Attachment(AttachmentSlot.Equipment, amount: 30);
            dear.authoredKey = "a-dear"; dear.resourceCost = new ResourceCost(tech: 4);
            CardDefinition cheap = AttachmentSlotTests.Attachment(AttachmentSlot.Equipment, amount: 30);
            cheap.authoredKey = "b-cheap"; cheap.resourceCost = new ResourceCost(materials: 1);
            _cards.cards.Clear(); _cards.cards.Add(dear); _cards.cards.Add(cheap);
            _catalog.productionCards.Clear();
            _catalog.productionCards.Add(new ResearchProductionEntry { cardKey = dear.authoredKey });
            _catalog.productionCards.Add(new ResearchProductionEntry { cardKey = cheap.authoredKey });
            foreach (ResourceType t in ResourceBundle.All)
            {
                _root.AddResource(t, 10);
                _snapshot.Development.InvestmentSurplusByType.Add(t, 1f);
            }
            _snapshot.TurnNumber = 1; DevelopmentInvestmentGate.Observe(_player, _snapshot);
            _snapshot.TurnNumber = 2; DevelopmentInvestmentGate.Observe(_player, _snapshot);

            List<DevelopmentOpportunity> ready = Admitted().Where(o => !o.IsPreparation).ToList();
            Assert.That(ready.Select(o => o.Card), Is.EquivalentTo(new[] { dear, cheap }), "both outputs are offered");
            Assert.That(ready[0].Card, Is.SameAs(cheap), "the cheaper output of the same gain ranks first");
            Assert.That(ready[0].Rank, Is.GreaterThan(ready[1].Rank));
            Assert.That(ResourceStarvationRegistry.ForecastOperationalNeed(_player, _snapshot.TurnNumber).Tech,
                Is.Zero, "the forecast carries the best output's bill, not the first key's");
        }

        [Test]
        public void CardStepsAreRankedByTheirCardScoreAndCarryNoWorldTaskScore()
        {
            _hand.RemoveCard(_facility); _snapshot.Self.Deck = new[] { _facility.Definition };
            DevelopmentOpportunity step = Admitted().Single();
            Assert.That(step.PreparationKind, Is.EqualTo(DevelopmentPreparationKind.Operator));
            Assert.That(step.PreparationCardScore, Is.Not.Null.And.GreaterThan(0f),
                "A hand operator is admitted on its positive card score");
            Assert.That(step.PreparationRank, Is.EqualTo(step.PreparationCardScore.Value).Within(0.0001f),
                "The rank is the card score itself, not another bonus on top of it");
            Assert.That(step.WorldTaskScore.Value, Is.Zero,
                "No fixed infrastructure TaskScore rides along with a card step");
        }

        [Test]
        public void FacilityCanComeFirstWithQualifiedOperatorOnlyInDeck()
        {
            _hand.RemoveCard(_operator); _snapshot.Self.Deck = new[] { _operator.Definition };
            _root.AddResource(ResourceType.Materials, 2); OpenMaterialsWindow();
            var steps = Admitted();
            Assert.That(steps, Has.Count.EqualTo(1));
            Assert.That(steps[0].PreparationKind, Is.EqualTo(DevelopmentPreparationKind.Facility));
            Assert.That(steps[0].PreparationExistingHero, Is.Null);
            Assert.That(ResearchProductionSystem.FindActor(_player, Site, ResearchProductionMode.Production), Is.Null);
        }

        [Test]
        public void PreparedOperatorFinishesDeliveryButDoesNotAuthorizeProductionBeforeFacility()
        {
            var hero = new UnitData { Owner = _player, IsHero = true }; hero.Abilities.Add(UnitAbilities.Assembler);
            _garrison.AppendRosterMember(hero);
            Assert.That(DevelopmentOpportunityEvaluator.OperatorPreparedAt(_player, hero, Site, ResearchProductionMode.Production), Is.True);
            Assert.That(ResearchProductionSystem.IsEligible(_player, Site, ResearchProductionMode.Production, out _), Is.False);
            Assert.That(Facts().All(o => o.PreparationKind == DevelopmentPreparationKind.Facility), Is.True);
            var facility = new FacilityData(); facility.Abilities.Add(UnitAbilities.Production); _base.FacilitySlots[0] = facility;
            Assert.That(ResearchProductionSystem.IsEligible(_player, Site, ResearchProductionMode.Production, out _), Is.True);
            Assert.That(Facts(), Is.Empty);
            _base.Owner = new PlayerSetupData();
            Assert.That(DevelopmentOpportunityEvaluator.OperatorPreparedAt(_player, hero, Site, ResearchProductionMode.Production), Is.False);
        }

        [Test]
        public void CompletedPreparationKeepsOneSitePerModeAndNeverPullsTheOperatorToASecondBase()
        {
            var second = new HexCoord(92, -17);
            var secondBase = new BuildingData { Owner = _player, Hex = second, IsBase = true };
            secondBase.Abilities.Add(UnitAbilities.Barracks); BuildingRegistry.Register(second, secondBase);
            var secondGarrison = new ArmyData { Owner = _player, Hex = second, IsGarrison = true };
            ArmyRegistry.Register(secondGarrison);
            _snapshot.Self = new SelfSnapshot { BaseHexes = new[] { Site, second }, Armies = Array.Empty<ArmySnapshot>(),
                Hand = _hand.Hand, Deck = Array.Empty<CardDefinition>() };
            var hero = new UnitData { Owner = _player, IsHero = true }; hero.Abilities.Add(UnitAbilities.Assembler);
            _garrison.AppendRosterMember(hero);
            Assert.That(DevelopmentOpportunityEvaluator.SelectedPreparationSite(ResearchProductionMode.Production,
                _snapshot, _player, _hand, _ctx, null), Is.EqualTo((HexCoord?)Site));
            Assert.That(Facts().All(o => o.FacilityHex.Equals(Site)), Is.True,
                "the prepared base is the only site still offered; the other base yields");
            Assert.That(Facts().Any(o => o.PreparationKind == DevelopmentPreparationKind.Operator), Is.False,
                "its qualified operator is not sold again as a delivery to the second base");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ProjectedPreparationStaffingUsesReplacementRosterAndOutsideOperators(bool outsideOperator)
        {
            var op = new UnitData { Owner = _player, IsHero = true, CommandRating = 6 };
            op.Abilities.Add(UnitAbilities.Assembler);
            var preview = ArmyData.CreateVisualSnapshot();
            preview.Owner = _player; preview.Hex = Site; preview.Members.Add(op);
            Assert.That(DevelopmentOpportunityEvaluator.SelectedPreparationSite(ResearchProductionMode.Production,
                _snapshot, _player, _hand, _ctx, null), Is.Null);
            var projectedSite = DevelopmentOpportunityEvaluator.SelectedPreparationSite(
                ResearchProductionMode.Production, _snapshot, _player, _hand, _ctx, null, preview);
            Assert.That(projectedSite, Is.EqualTo((HexCoord?)Site),
                "the new hero staffs the preparation site before its card is paid");
            var live = new ArmyData { Owner = _player, Hex = Site };
            live.Members.Add(op); ArmyRegistry.Register(live);
            var replacement = ArmyData.CreateVisualSnapshot(); replacement.Owner = _player; replacement.Hex = Site;
            if (outsideOperator)
            {
                var other = new UnitData { Owner = _player, IsHero = true };
                other.Abilities.Add(UnitAbilities.Assembler); _garrison.AppendRosterMember(other);
            }
            Assert.That(DevelopmentOpportunityEvaluator.SelectedPreparationSite(ResearchProductionMode.Production,
                _snapshot, _player, _hand, _ctx, null, replacement, live),
                Is.EqualTo(outsideOperator ? (HexCoord?)Site : null),
                "a removed operator does not survive in the replaced live container");
            Assert.That(DevelopmentOpportunityEvaluator.OperatorDutyBlocksDeparture(_player, preview, null,
                mode => DevelopmentOpportunityEvaluator.SelectedPreparationSite(mode, _snapshot,
                    _player, _hand, _ctx, null, preview, live)), Is.EqualTo(!outsideOperator));
        }

        // 2026-11-18 (match Draven vs Halden) — a solo Assembler projected into the base elected it as
        // the Production site on a Factory that was only in the deck, so every Economy delivery of
        // that hero was refused operator_leaves_served_facility for 11 turns. Selection (Development's
        // staging) still elects the site; the duty veto needs the Facility stage playable now.
        [TestCase(false)]
        [TestCase(true)]
        public void PreparationDutyBindsTheOperatorOnlyWhileTheFacilityIsInHand(bool facilityInDeck)
        {
            if (facilityInDeck)
            {
                _hand.RemoveCard(_facility); _snapshot.Self.Deck = new[] { _facility.Definition };
            }
            var op = new UnitData { Owner = _player, IsHero = true, CommandRating = 6, Name = "op" };
            op.Abilities.Add(UnitAbilities.Assembler);
            var preview = ArmyData.CreateVisualSnapshot();
            preview.Owner = _player; preview.Hex = Site; preview.Members.Add(op);
            Assert.That(DevelopmentOpportunityEvaluator.SelectedPreparationSite(ResearchProductionMode.Production,
                _snapshot, _player, _hand, _ctx, null, preview), Is.EqualTo((HexCoord?)Site),
                "Development keeps staging the site either way (operator may come first)");
            Assert.That(DevelopmentOpportunityEvaluator.PreparationDutySite(ResearchProductionMode.Production,
                _snapshot, _player, _hand, _ctx, null, preview),
                Is.EqualTo(facilityInDeck ? null : (HexCoord?)Site));
            Assert.That(DevelopmentOpportunityEvaluator.OperatorDutyBlocksDeparture(_player, preview, null,
                mode => DevelopmentOpportunityEvaluator.PreparationDutySite(mode, _snapshot,
                    _player, _hand, _ctx, null, preview)), Is.EqualTo(!facilityInDeck),
                "a deck-only Factory is no duty: the sole operator may leave for Economy");
            var field = new ArmyData { Owner = _player, Hex = Site };
            field.Members.Add(op); ArmyRegistry.Register(field);
            Assert.That(DevelopmentOpportunityEvaluator.OperatorDutyBlocksDeparture(_player, field, _hand, _ctx,
                null, null), Is.EqualTo(!facilityInDeck), "the live re-check reads the same duty rule");
        }

        [TestCase(false)]
        [TestCase(true)]
        [Category("UnityEngine")]
        public void EconomyHeroPreflightRejectsNewSolePreparationOperatorBeforePayment(bool outsideOperator)
        {
            AiHandRegistry.Clear();
            var mapObject = new GameObject("projected-operator-delivery");
            try
            {
                var liveHand = AiHandRegistry.GetOrCreate(_player, null, 0);
                liveHand.AddCard(_facility); liveHand.AddCard(_operator);
                _operator.Definition.moveMax = 3;
                _operator.Definition.hitPoints = 6;
                _operator.Definition.activationApCost = 1;
                var target = new HexCoord(Site.Q + 1, Site.R);
                _ctx.Map = mapObject.AddComponent<HexMap>();
                _ctx.Map.SetData(2, 1f, new Dictionary<HexCoord, Game.Terrain.TerrainTypeEntry>
                {
                    [Site] = new Game.Terrain.TerrainTypeEntry { moveCost = 1 },
                    [target] = new Game.Terrain.TerrainTypeEntry { moveCost = 1 },
                });
                _snapshot.Map = _ctx.Map;
                _snapshot.Self.Hand = liveHand.Hand;
                Assert.That(_snapshot.Development.PreparationSiteFor(ResearchProductionMode.Production), Is.Null);
                if (outsideOperator)
                {
                    var other = new UnitData { Owner = _player, IsHero = true };
                    other.Abilities.Add(UnitAbilities.Assembler); _garrison.AppendRosterMember(other);
                }
                var plan = new MaterializationPlan { BaseCardInHand = _operator,
                    Deploy = new PlacementOption(Site, DeploymentKind.NewArmy, null) };
                var demand = new AxisDemand { RequestingAxis = DesireAxis.Economy,
                    Capability = CapabilityKind.Hero, TargetHex = target, Value = 1000f,
                    EconomySiteValue = 1000f, EconomyBuildApCost = 1,
                    // An extraction build: founding a Base also needs a ground escort body
                    // (2026-10-18), which would reject the solo hero for a different reason.
                    EconomyResourceType = Game.Economy.ResourceType.Materials,
                    EconomyBuildCard = new CardData(new CardDefinition { cardType = CardType.Facility }) };
                int apBefore = _root.ActionPoints;
                var result = MaterializationDeliveryPolicy.AssessDemandOperationally(plan, demand,
                    _snapshot, _player, _ctx);
                Assert.That(result.CanDeliver, Is.EqualTo(outsideOperator), result.ToString());
                if (!outsideOperator)
                    Assert.That(result.FailureReason,
                        Is.EqualTo(MaterializationDeliveryPolicy.DeliveryFailureReason.InsufficientSafeEscort));
                Assert.That(_root.ActionPoints, Is.EqualTo(apBefore));
                Assert.That(liveHand.Hand, Does.Contain(_operator));
            }
            finally { AiHandRegistry.Clear(); _ctx.Map = null; UnityEngine.Object.DestroyImmediate(mapObject); }
        }

        [Test]
        public void WholeArmyDepartureIsBlockedOnlyWhenNoQualifiedOperatorStaysOutsideIt()
        {
            var facility = new FacilityData(); facility.Abilities.Add(UnitAbilities.Production); _base.FacilitySlots[0] = facility;
            var lead = new UnitData { Owner = _player, IsHero = true }; lead.Abilities.Add(UnitAbilities.Assembler);
            var field = new ArmyData { Owner = _player, Hex = Site };
            field.Members.Add(lead); ArmyRegistry.Register(field);
            Assert.That(AiArmyRoles.DepartureStripsOperator(_player, field), Is.True,
                "the army's only hero is the facility's only operator");
            var other = new UnitData { Owner = _player, IsHero = true }; other.Abilities.Add(UnitAbilities.Assembler);
            _garrison.AppendRosterMember(other);
            Assert.That(AiArmyRoles.DepartureStripsOperator(_player, field), Is.False,
                "another qualified operator stays on the hex outside the leaving army");
            _garrison.RemoveRosterMember(other); field.AppendRosterMember(other);
            Assert.That(AiArmyRoles.DepartureStripsOperator(_player, field), Is.True,
                "an operator inside the leaving army is not a kept operator");
            field.Hex = new HexCoord(5, 5);
            Assert.That(AiArmyRoles.DepartureStripsOperator(_player, field), Is.False,
                "an army away from the facility serves nothing");
        }

        [Test]
        public void SoleCommanderOperatorCannotStayHomeSoTheWholeDepartureIsBlocked()
        {
            var facility = new FacilityData(); facility.Abilities.Add(UnitAbilities.Production); _base.FacilitySlots[0] = facility;
            var op = new UnitData { Owner = _player, IsHero = true, Name = "op" }; op.Abilities.Add(UnitAbilities.Assembler);
            var field = new ArmyData { Owner = _player, Hex = Site };
            field.Members.Add(op); ArmyRegistry.Register(field);
            Assert.That(LocalOperatorRelease.CanKeepOperatorsHome(_player, field, null, null, out string why), Is.False);
            Assert.That(why, Does.Contain("only legal commander"));
            Assert.That(DevelopmentOpportunityEvaluator.OperatorDutyBlocksDeparture(_player, field, null, null), Is.True,
                "no second legal commander: Economy must not take the only operator away");
            field.Hex = new HexCoord(5, 5);
            Assert.That(DevelopmentOpportunityEvaluator.OperatorDutyBlocksDeparture(_player, field, null, null), Is.False,
                "away from the served hex nothing is blocked");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void OperatorWithASecondLegalCommanderMayStayHomeSoEconomyCanUseTheArmy(bool operatorLeads)
        {
            var facility = new FacilityData(); facility.Abilities.Add(UnitAbilities.Production); _base.FacilitySlots[0] = facility;
            var op = new UnitData { Owner = _player, IsHero = true, Name = "op", CommandRating = 5 };
            op.Abilities.Add(UnitAbilities.Assembler);
            var lead = new UnitData { Owner = _player, IsHero = true, Name = "lead", CommandRating = 3 };
            var field = new ArmyData { Owner = _player, Hex = Site };
            if (operatorLeads) { field.Members.Add(op); field.Members.Add(lead); }
            else { field.Members.Add(lead); field.Members.Add(op); }
            ArmyRegistry.Register(field);
            Assert.That(AiArmyRoles.DepartureStripsOperator(_player, field), Is.True);
            Assert.That(LocalOperatorRelease.CanKeepOperatorsHome(_player, field, null, null, out string why), Is.True, why);
            Assert.That(DevelopmentOpportunityEvaluator.OperatorDutyBlocksDeparture(_player, field, null, null), Is.False,
                "the operator can be left in the free local garrison: the remaining army is a valid builder");
            Assert.That(AiArmyRoles.IsHeroLed(field), Is.False, "the live multi-hero rule is unchanged");
            Assert.That(LocalOperatorRelease.CanKeepOperatorsHome(_player, field, null, null,
                out why, out ArmyData departure), Is.True, why);
            Assert.That(departure.Commander, Is.SameAs(lead));
            Assert.That(departure.Members, Is.EquivalentTo(new[] { lead }));
            Assert.That(field.Members.Count, Is.EqualTo(2), "planning never changes the real roster");
            Assert.That(ProvisioningManager.IsMobileEconomyHero(field, _player), Is.True,
                "Provisioning admits the legal departing roster, not the original two-hero shape");
            Assert.That(ProvisioningManager.IsMobileEconomyHero(field, _player, departureNeeded: false), Is.False);
            var facts = WorldAnalysis.ToArmySnapshot(field, _player, true, 0, MissionIntentRegistry.GetOrCreate(_player));
            facts.EconomyDeparture = WorldAnalysis.ToArmySnapshot(departure, _player, true, 0,
                MissionIntentRegistry.GetOrCreate(_player));
            facts.EconomyDeparture.ArmyId = field.Id;
            _snapshot.Self.Armies = new[] { facts };
            var route = new EconomyBuilderRouteSnapshot { ArmyId = field.Id, TravelCost = 1,
                MaxMovement = 1, CurrentMovement = 1, RouteThreats = Array.Empty<AiMapMemory.KnownEnemySighting>() };
            Assert.That(EconomyBuilderSelection.EconomyBuilderCandidateRejection(_snapshot, new HexCoord(92, -17),
                new[] { route }, field.Id, Array.Empty<MissionIntent>(), null),
                Is.EqualTo("ranking_rejected (suitability or loan gate)"), "the structural Demand gate passes");
            var choice = EconomyBuilderSelection.AssessEconomyArmy(_snapshot, new HexCoord(92, -17), route,
                facts, 0f, false, requiresFoundingGarrison: false);
            Assert.That(choice.Army, Is.SameAs(facts.EconomyDeparture),
                "AP, commander and escort assessment use the departing roster");
            int apBefore = _root.ActionPoints;
            Assert.That(LocalOperatorRelease.ReleaseBeforeDeparture(_player, _ctx, field, null), Is.EqualTo(1));
            Assert.That(field.Commander, Is.SameAs(lead));
            Assert.That(AiArmyRoles.IsHeroLed(field), Is.True);
            Assert.That(_garrison.Members, Does.Contain(op));
            Assert.That(_root.ActionPoints, Is.EqualTo(apBefore));
        }

        [Test]
        public void SingleGarrisonExtractionCountsAnotherOperatorInTheSameGarrisonAsStaying()
        {
            var fast = new UnitData { Owner = _player, IsHero = true, Name = "A", CommandRating = 12 };
            var backup = new UnitData { Owner = _player, IsHero = true, Name = "B", CommandRating = 12 };
            fast.Abilities.Add(UnitAbilities.Assembler); backup.Abilities.Add(UnitAbilities.Assembler);
            _garrison.AppendRosterMember(fast); _garrison.AppendRosterMember(backup);
            for (int i = 0; i < AiConfig.secureBaseMinNonHeroUnits; i++)
                _garrison.AppendRosterMember(new UnitData { Owner = _player });
            Func<ResearchProductionMode, HexCoord?> site = mode =>
                mode == ResearchProductionMode.Production ? Site : (HexCoord?)null;
            Assert.That(AiArmyRoles.FacilityNeedsHero(_player, _garrison, fast, site), Is.True);
            Assert.That(AiArmyRoles.FacilityNeedsHero(_player, _garrison, fast, site, new[] { fast }), Is.False);
            Assert.That(AiArmyRoles.BestSparableEconomyHero(_player, _garrison, site), Is.Not.Null,
                "the remaining operator protects preparation without rejecting the entire garrison");
            _garrison.RemoveRosterMember(backup);
            Assert.That(AiArmyRoles.BestSparableEconomyHero(_player, _garrison, site), Is.Null);
            var free = new UnitData { Owner = _player, IsHero = true, Name = "free", CommandRating = 12 };
            _garrison.AppendRosterMember(free);
            Assert.That(AiArmyRoles.BestSparableEconomyHero(_player, _garrison, site), Is.SameAs(free),
                "a blocked operator is filtered before ranking; another legal hero remains available");
        }

        [TestCase("claimed")]
        [TestCase("activation")]
        [TestCase("full")]
        public void EconomyDepartureProjectionCannotBypassLocalGarrisonConstraints(string obstacle)
        {
            var facility = new FacilityData(); facility.Abilities.Add(UnitAbilities.Production);
            _base.FacilitySlots[0] = facility;
            var op = new UnitData { Owner = _player, IsHero = true, Name = "op", CommandRating = 5 };
            op.Abilities.Add(UnitAbilities.Assembler);
            var lead = new UnitData { Owner = _player, IsHero = true, Name = "lead", CommandRating = 3 };
            var field = new ArmyData { Owner = _player, Hex = Site };
            field.Members.Add(lead); field.Members.Add(op); ArmyRegistry.Register(field);
            var commitments = new ActorCommitments();
            if (obstacle == "claimed") commitments.Claim(_garrison.Id);
            if (obstacle == "activation") _garrison.MarkActivated();
            if (obstacle == "full")
                for (int i = 0; i < 5; i++) _garrison.AppendRosterMember(new UnitData { Owner = _player });
            Assert.That(LocalOperatorRelease.CanKeepOperatorsHome(_player, field, commitments, null,
                out _, out _), Is.False);
            Assert.That(ProvisioningManager.IsMobileEconomyHero(field, _player, commitments), Is.False);
            Assert.That(field.Members.Count, Is.EqualTo(2));
            Assert.That(_root.ActionPoints, Is.EqualTo(20));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DeferredEconomyExtractionRechecksPinnedOperatorBeforeAnyMutation(bool facilityBuilt)
        {
            AiHandRegistry.Clear();
            try
            {
                var op = new UnitData { Owner = _player, IsHero = true, Name = "pinned", CommandRating = 12 };
                op.Abilities.Add(UnitAbilities.Assembler); _garrison.AppendRosterMember(op);
                for (int i = 0; i < AiConfig.secureBaseMinNonHeroUnits; i++)
                    _garrison.AppendRosterMember(new UnitData { Owner = _player });
                Assert.That(AiArmyRoles.CanSpareGarrisonMember(_player, _garrison, op), Is.True);
                var plan = ReusableArmySelector.GarrisonExtractionCandidate.Yes(
                    ReusableArmySelector.GarrisonExtractionTier.Create, op, null, ArmyActions.CreateArmyApCost);
                // Duty appears AFTER binding: either a ready facility or its selected preparation site.
                if (facilityBuilt)
                {
                    var facility = new FacilityData(); facility.Abilities.Add(UnitAbilities.Production);
                    _base.FacilitySlots[0] = facility;
                }
                else
                {
                    AiHandRegistry.GetOrCreate(_player, null, 0).AddCard(_facility);
                    Assert.That(DevelopmentOpportunityEvaluator.SelectedPreparationSite(
                        ResearchProductionMode.Production, _player, AiHandRegistry.Peek(_player), _ctx, MissionIntentRegistry.Peek(_player)), Is.EqualTo(Site));
                }
                var pm = new ProvisionedMission { Kind = MissionKind.Economy,
                    EconomyExtractionGarrisonArmyId = _garrison.Id, EconomyExtractionPlan = plan,
                    EconomyTarget = new EconomyMissionTarget { Kind = EconomyTaskKind.BuildExtraction,
                        TargetHex = new HexCoord(92, -17) },
                    EconomyExtractionPreparation = ProvisioningManager.EconomyCompletionPlan.Yes(null, null,
                        new List<UnitData>(), new List<UnitData>(), true, true, null, 0f, null) };
                var result = new ExecutionResult();
                int apBefore = _root.ActionPoints;
                int armiesBefore = ArmyRegistry.AllForOwner(_player).Count();
                int versionBefore = WorldDeltaLifecycle.Current;
                var apply = typeof(EconomyExecutor).GetMethod("ApplyPreparation",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                Assert.That(apply.Invoke(null, new object[] { _player, _root, _ctx, pm, result,
                    apBefore, _snapshot }), Is.EqualTo(false));
                Assert.That(result.StopReason, Is.EqualTo(ExecutionStopReason.TargetInvalidated));
                Assert.That(result.ActualActorArmyId, Is.EqualTo(_garrison.Id));
                Assert.That(_garrison.Members, Does.Contain(op));
                Assert.That(ArmyRegistry.AllForOwner(_player).Count(), Is.EqualTo(armiesBefore));
                Assert.That(_root.ActionPoints, Is.EqualTo(apBefore));
                Assert.That(WorldDeltaLifecycle.Current, Is.EqualTo(versionBefore));
            }
            finally { AiHandRegistry.Clear(); }
        }

        [Test]
        public void BoundIncomingOperatorPreventsDuplicatePreparationForSameSiteAndRole()
        {
            var hero = new UnitData { Owner = _player, IsHero = true }; hero.Abilities.Add(UnitAbilities.Assembler);
            var army = new ArmyData { Owner = _player, Hex = new HexCoord(90, -17) };
            army.Members.Add(hero); ArmyRegistry.Register(army);
            var intent = new MissionIntent { Kind = MissionKind.Development, Status = IntentStatus.Active,
                Objective = new DevelopmentIntent { Hero = hero, FacilityHex = Site, Mode = ResearchProductionMode.Production } };
            Assert.That(Facts(new[] { intent }).Select(o => o.PreparationKind),
                Is.EquivalentTo(new[] { (DevelopmentPreparationKind?)DevelopmentPreparationKind.Facility }));
        }
    }
}
#endif

