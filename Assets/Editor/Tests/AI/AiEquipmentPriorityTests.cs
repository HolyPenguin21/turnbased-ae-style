#if UNITY_INCLUDE_TESTS
using System;
using System.Linq;
using Game.Ai;
using Game.Ai.V2;
using Game.Cards;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Units;
using NUnit.Framework;

namespace Game.EditorTests
{
    public class AiEquipmentPriorityTests
    {
        private PlayerSetupData player;
        private CardDefinition infantry;

        [SetUp] public void Setup()
        {
            ArmyRegistry.Clear(); BuildingRegistry.Clear(); MissionIntentRegistry.Clear();
            DevelopmentInvestmentGate.Clear(); StrategicTempoBudget.ClearAll();
            player = new PlayerSetupData();
            infantry = new CardDefinition { authoredKey = "test.infantry", displayName = "Infantry",
                cardType = CardType.Unit, attack = 5, defenseRating = 2, hitPoints = 8, moveMax = 3 };
        }
        [TearDown] public void Cleanup()
        { ArmyRegistry.Clear(); BuildingRegistry.Clear(); MissionIntentRegistry.Clear();
            DevelopmentInvestmentGate.Clear(); StrategicTempoBudget.ClearAll(); }

        private UnitData Body(int attack) => new UnitData { Owner = player, OriginatingCard = infantry,
            Attack = attack, Defense = 2, HitPointsCurrent = 8, HitPointsMax = 8, MoveMax = 3, MoveCurrent = 3 };
        private ArmyData Army(params UnitData[] members)
        {
            var a = new ArmyData { Owner = player }; a.Members.AddRange(members); ArmyRegistry.Register(a); return a;
        }
        private WorldSnapshot Snap(params CardData[] hand) => new WorldSnapshot {
            Observer = player, Intents = MissionIntentRegistry.GetOrCreate(player),
            Self = new SelfSnapshot { Hand = hand, Armies = ArmyRegistry.AllForOwner(player)
                .Select(a => WorldAnalysis.ToArmySnapshot(a, player, true, 0, null)).ToList() } };
        private MissionIntent Preparation(int hostId, int copies)
        {
            var attack = new AttackIntent { PrimaryArmyId = hostId, Preparation = true,
                Phase = AttackMissionPhase.Gather, TargetRoster = new System.Collections.Generic.List<StrikeRosterSlot>(),
                Target = AttackTargetRef.For(new HexCoord(4, 0), new PlayerSetupData(), AttackTargetKind.Base) };
            attack.TargetRoster.AddRange(Enumerable.Range(0, copies)
                .Select(_ => new StrikeRosterSlot(infantry.authoredKey, false, 10f, ForceSource.Map)));
            var intent = new MissionIntent { Kind = MissionKind.Attack, Status = IntentStatus.Active,
                Objective = attack, IntentKey = MissionIntentKey.ForAttack(attack.Target) };
            MissionIntentRegistry.GetOrCreate(player).Put(intent); return intent;
        }

        [Test]
        public void PreparationCountsSpecificCopiesAndPrefersTheAlreadyAssignedHost()
        {
            var onHost = Body(1); var strong = Body(8); var spare = Body(4);
            var host = Army(onHost); Army(strong); Army(spare);
            var intent = Preparation(host.Id, 2); var snap = Snap(new CardData(infantry));
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, null, onHost), Is.SameAs(intent));
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, null, strong), Is.SameAs(intent));
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, null, spare), Is.Null);
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, snap.Self.Hand.Single(), null), Is.Null);
            snap.Self.MobilizationHeld = true; snap.Self.StrikeRoster = intent.Attack.TargetRoster;
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, null, onHost), Is.True);
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, null, strong), Is.True);
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, null, spare), Is.False,
                "the mobilized peak must count its already assigned copy, not request another full set");
        }

        [Test]
        public void UnavailableSoloScoutDoesNotConsumePreparationOrPeakCopy()
        {
            var hostBody = Body(1); hostBody.OriginatingCard = new CardDefinition { authoredKey = "test.host" };
            var host = Army(hostBody);
            var solo = Body(10); solo.Abilities.Add(UnitAbilities.R1S4); Army(solo);
            var usable = Body(4); var escort = Body(1); escort.OriginatingCard = hostBody.OriginatingCard;
            Army(usable, escort);
            var intent = Preparation(host.Id, 1); var snap = Snap();
            snap.Self.MobilizationHeld = true; snap.Self.StrikeRoster = intent.Attack.TargetRoster;
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, null, solo), Is.Null);
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, null, usable), Is.SameAs(intent));
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, null, solo), Is.False);
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, null, usable), Is.True);
        }

        [Test]
        public void GarrisonAwayFromPinnedStagingDoesNotDisplaceUsableHandCopy()
        {
            var hostBody = Body(1); hostBody.OriginatingCard = new CardDefinition { authoredKey = "test.host" };
            var host = Army(hostBody);
            var remote = Body(10); var guard = Body(1); guard.OriginatingCard = hostBody.OriginatingCard;
            var garrison = Army(remote, guard); garrison.IsGarrison = true; garrison.Hex = new HexCoord(8, 0);
            var hand = new CardData(infantry); var intent = Preparation(host.Id, 1); var snap = Snap(hand);
            snap.Self.BaseHexes = new[] { host.Hex, garrison.Hex }; intent.Attack.StagingHex = host.Hex;
            snap.Self.MobilizationHeld = true; snap.Self.StrikeRoster = intent.Attack.TargetRoster;
            Assert.That(AiArmyRoles.CanSpareGarrisonMember(player, garrison, remote), Is.True,
                "the remote body is spareable but is not a donor at this operation's staging base");
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, null, remote), Is.Null);
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, hand, null), Is.SameAs(intent));
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, null, remote), Is.False,
                "the global peak must consume the hand copy already selected by this preparation");
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, hand, null), Is.True);
            string initialKey = EquipmentUpgradeValuation.RecipientPriorityFacts(snap);
            snap.Self.Armies.Single(a => a.ArmyId == host.Id).ReachableOwnBaseHexes = new[] { garrison.Hex };
            intent.Attack.StagingHex = garrison.Hex;
            Assert.That(EquipmentUpgradeValuation.RecipientPriorityFacts(snap), Is.Not.EqualTo(initialKey));
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, null, remote), Is.SameAs(intent));
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, hand, null), Is.Null);
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, null, remote), Is.True);
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, hand, null), Is.False);
            // A lost staging base is re-resolved by the same policy as Attack preparation.
            snap.Self.BaseHexes = new[] { host.Hex };
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, null, remote), Is.False);
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, null, remote), Is.Null);
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, hand, null), Is.SameAs(intent));
        }

        [Test]
        public void OnlyTheMissingNumberOfHandCopiesReceivesPreparationPurpose()
        {
            var host = Army(Body(2)); var first = new CardData(infantry); var extra = new CardData(infantry);
            var intent = Preparation(host.Id, 2); var snap = Snap(first, extra);
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, first, null), Is.SameAs(intent));
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, extra, null), Is.Null);
            intent.Status = IntentStatus.Suspended;
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(snap, first, null), Is.Null);
        }

        [TestCase(false, false)] [TestCase(false, true)] [TestCase(true, false)] [TestCase(true, true)]
        public void OnlyOptionalPositiveEquipmentGainYieldsToMissileCompetition(bool missile, bool required)
        {
            var gain = new EquipmentUpgradeValuation.EquipmentDelta(4f, -2f, "signed");
            var calibrated = EquipmentUpgradeValuation.CalibrateRecipientGain(gain, required, missile);
            Assert.That(calibrated.Tactical, Is.EqualTo(-2f), "losses must not be hidden by a discount");
            Assert.That(calibrated.Combat, missile && !required ? Is.LessThan(4f) : Is.EqualTo(4f));
            var veto = new EquipmentUpgradeValuation.EquipmentDelta(-1.5f, 0f, "reject");
            Assert.That(EquipmentUpgradeValuation.CalibrateRecipientGain(veto, required, missile).Total,
                Is.EqualTo(veto.Total));
        }

        [Test]
        public void ExistingScoutDutiesAreRequiredEquipmentRecipients()
        {
            var scout = Body(3); var army = Army(scout);
            var intent = new MissionIntent { Kind = MissionKind.Scout, PreferredMoverArmyId = army.Id,
                Objective = new ScoutIntent { Kind = ScoutTargetKind.DisruptStructure, FocusHex = new HexCoord(3, 0) },
                Status = IntentStatus.Active };
            intent.IntentKey = MissionIntentKey.For(intent); MissionIntentRegistry.GetOrCreate(player).Put(intent);
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(Snap(), null, scout), Is.True);
        }

        [Test]
        public void HeldGatherSupportRetainsPurposeAndOtherOperationsDoNotBorrowIt()
        {
            var support = Body(3); var army = Army(support);
            var intent = Preparation(Army(Body(1)).Id, 1);
            intent.Attack.GatherSupportArmyIds.Add(army.Id);
            Assert.That(EquipmentUpgradeValuation.EquipmentPurpose(Snap(), null, support), Is.SameAs(intent));
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(Snap(), null, support), Is.True);
        }

        // 2026-11-09 (owner, match P6a): strict order — while an army of an active task can use
        // the item, a garrison without a near threat is not offered it (Ysolde T28: Artillery
        // Cannon, Reflex Genome and Incendiary Rifle went to the rear Citadel's garrison).
        [Test]
        public void AnUnthreatenedGarrisonIsNotOfferedAnItemAnActiveTaskArmyCanUse()
        {
            var field = Body(3); var fieldArmy = Army(field); fieldArmy.Hex = new HexCoord(3, 0);
            var rear = Body(3); var rearArmy = Army(rear, Body(3), Body(3)); rearArmy.IsGarrison = true;
            var item = new CardDefinition { authoredKey = "test.p6a.cannon", displayName = "Cannon",
                cardType = CardType.Equipment, attachmentSlot = AttachmentSlot.Equipment, activationApCost = 1,
                equipment = new EquipmentGrant { hostKinds = new System.Collections.Generic.List<EquipmentHostKind> {
                    EquipmentHostKind.Unit } } };
            item.equipment.statChanges.Add(new EquipmentStatChange { stat = EquipmentStat.Attack, amount = 4 });
            var snap = Snap();
            System.Collections.Generic.List<string> Labels() => DevelopmentOpportunityEvaluator.EquipmentOpportunities(
                    ResearchProductionMode.Production, default, item, 1f, null, snap, null, player, null, null,
                    out _, futureAttachment: true)
                .Select(o => o.RecipientLabel).Distinct().ToList();

            var before = Labels();
            Assert.That(before.Any(l => l.StartsWith("garr:")), Is.True, "without an active task the garrison is offered it");

            var scout = new MissionIntent { Kind = MissionKind.Scout, PreferredMoverArmyId = fieldArmy.Id,
                Objective = new ScoutIntent { Kind = ScoutTargetKind.Refresh, FocusHex = new HexCoord(5, 0) },
                Status = IntentStatus.Active };
            scout.IntentKey = MissionIntentKey.For(scout); MissionIntentRegistry.GetOrCreate(player).Put(scout);
            var after = Labels();
            Assert.That(after, Is.Not.Empty);
            Assert.That(after.All(l => l.StartsWith("field:")), Is.True, string.Join(", ", after));
        }

        // 2026-11-09 (owner, match P6a): a garrison is a required recipient only under a near
        // threat (the current threat threshold); an unthreatened one (Ysolde T28's rear Citadel)
        // is the last tier and must not take the upgrades of active tasks.
        [Test]
        public void OnlyANearThreatMakesAGarrisonOrBaseArmyARequiredRecipient()
        {
            var defender = Body(3); var garrison = Army(defender); garrison.IsGarrison = true;
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(Snap(), null, defender), Is.False,
                "the last garrison member without a near threat is the garrison tier, not required");
            garrison.IsGarrison = false; garrison.Hex = new HexCoord(7, 0);
            var snap = Snap(); snap.Self.BaseHexes = new[] { default(HexCoord), garrison.Hex };
            snap.Threat = new ThreatModel { Threats = new[] { new AssetThreatSnapshot {
                Asset = new StrategicAssetSnapshot { Hex = garrison.Hex, Kind = AssetKind.Base }, CanDamage = true,
                EnemyEta = 0, Contact = new EnemyContactSnapshot { Position = new HexCoord(8, 0),
                    Army = new ArmySnapshot { ArmyId = 9, Owner = new PlayerSetupData() } } } } };
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, null, defender), Is.True);
            garrison.IsGarrison = true;
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, null, defender), Is.True,
                "a garrison under a near threat rises to the required tier");
            snap.Threat.Threats = Array.Empty<AssetThreatSnapshot>();
            Assert.That(EquipmentUpgradeValuation.IsRequiredEquipmentRecipient(snap, null, defender), Is.False);
        }

        // A garrison that is a required recipient because of a near threat is priced against
        // that threat (KnownOpposition.OfEnemyArmy, as ActiveDefence prices it), not against the
        // world composition.
        [Test]
        public void ANearThreatenedGarrisonIsPricedAgainstTheThreateningArmy()
        {
            var defender = Body(3); var garrison = Army(defender); garrison.IsGarrison = true;
            garrison.Hex = new HexCoord(7, 0);
            var bio = new Game.Combat.WorthIt.DefenderProfile(4, false, new[] { UnitTypeTag.Bio }, 4, 8);
            var mechanical = new Game.Combat.WorthIt.DefenderProfile(4, false, new[] { UnitTypeTag.Mechanical }, 4, 8);
            var snap = Snap(); snap.Self.BaseHexes = new[] { garrison.Hex };
            snap.TrueWorld = new TrueWorldSnapshot { EnemyArmies = new[] { new ArmySnapshot { Members = new[] { mechanical } } } };
            var pyro = new CardDefinition { cardType = CardType.Equipment, equipment = new EquipmentGrant() };
            pyro.equipment.addAbilities.Add(UnitAbilities.Pyrokinetic);
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(pyro, defender, snap).Total, Is.Zero,
                "no threat: the world composition (Mechanical)");
            string unthreatened = DevelopmentAdmission.RecipientDeltaStamp(snap, defender, null);

            var contact = new EnemyContactSnapshot { Position = new HexCoord(8, 0),
                Army = new ArmySnapshot { ArmyId = 9, Owner = new PlayerSetupData(), Members = new[] { bio } } };
            snap.Threat = new ThreatModel { Contacts = new[] { contact }, Threats = new[] { new AssetThreatSnapshot {
                Asset = new StrategicAssetSnapshot { Hex = garrison.Hex, Kind = AssetKind.Base }, CanDamage = true,
                EnemyEta = 1, Contact = contact } } };
            Assert.That(DevelopmentAdmission.RecipientDeltaStamp(snap, defender, null), Is.Not.EqualTo(unthreatened));
            Assert.That(EquipmentUpgradeValuation.EquipmentDeltaParts(pyro, defender, snap).Total, Is.GreaterThan(0f),
                "the Bio army threatening the base is the garrison's fight");
        }

        // 2026-11-29 (owner: the host's own army must count) — the same body and the same card are
        // priced with the army the body stands in: a speed upgrade buys nothing while a slower
        // member sets the army's pace (EquipmentUpgradeValuation.ApplyOwnArmy, OtherSpeedMin).
        [Test]
        public void TheHostsOwnArmyIsReadByItsValuation()
        {
            var harness = new CardDefinition { cardType = CardType.Equipment, equipment = new EquipmentGrant() };
            harness.equipment.statChanges.Add(new EquipmentStatChange { stat = EquipmentStat.MoveMax, amount = 2 });
            var lone = Body(3); Army(lone);
            var slow = Body(3); slow.MoveMax = 1; slow.MoveCurrent = 1;
            var paced = Body(3); Army(paced, slow);
            WorldSnapshot snap = Snap();
            float aloneGain = EquipmentUpgradeValuation.EquipmentDeltaParts(harness, lone, snap).Tactical;
            Assert.That(aloneGain, Is.GreaterThan(0f), "alone, the faster host moves its army faster");
            float pacedGain = EquipmentUpgradeValuation.EquipmentDeltaParts(harness, paced, snap).Tactical;
            Assert.That(pacedGain, Is.LessThan(aloneGain), "a slower member sets the pace: the speed is worth less");
        }

        [Test]
        public void RecipientVerdictKeyChangesWhenTheTurnStartInvestmentWindowIsObserved()
        {
            var snap = Snap(); snap.Development = new DevelopmentReadiness {
                InvestmentSurplusByType = new ResourceBundle {
                    Human = 100, Energy = 100, Materials = 100, Tech = 100 } };
            for (int turn = 1; turn < AiConfigV2.devInvestmentSurplusTurns; turn++)
            { snap.TurnNumber = turn; DevelopmentInvestmentGate.Observe(player, snap); }
            snap.TurnNumber = AiConfigV2.devInvestmentSurplusTurns;
            string before = DevelopmentAdmission.RecipientVerdictKey(snap, Array.Empty<MissionIntent>(), player, null);
            DevelopmentInvestmentGate.Observe(player, snap);
            Assert.That(DevelopmentAdmission.RecipientVerdictKey(snap, Array.Empty<MissionIntent>(), player, null),
                Is.Not.EqualTo(before), "warm-up before Observe must not lend its closed-window verdict to settled enumeration");
        }

        [Test]
        public void PriorityFingerprintSeesAttemptsAndFailedSourceWithoutHandOrBudgetChanges()
        {
            var snap = Snap(); var reservation = new MaterializationReservation();
            using var memo = new EquipmentUpgradeValuation.EquipmentTargetMemo(reservation);
            string first = EquipmentUpgradeValuation.RecipientPriorityFacts(snap);
            reservation.GenerationAttemptsUsed++;
            string attempted = EquipmentUpgradeValuation.RecipientPriorityFacts(snap);
            Assert.That(attempted, Is.Not.EqualTo(first));
            reservation.TriedGeneratorCards.Add("same-source");
            Assert.That(EquipmentUpgradeValuation.RecipientPriorityFacts(snap), Is.Not.EqualTo(attempted));
            string scoped = EquipmentUpgradeValuation.RecipientPriorityFacts(snap);
            StrategicTempoBudget.RecordGenerationAttempt(player, snap.TurnNumber);
            Assert.That(EquipmentUpgradeValuation.RecipientPriorityFacts(snap), Is.Not.EqualTo(scoped),
                "the live count still matters when a supplied reservation is stale");
            string quota = EquipmentUpgradeValuation.RecipientPriorityFacts(snap);
            StrategicTempoBudget.For(player, snap.TurnNumber).TotalTempoActionsUsed++;
            Assert.That(EquipmentUpgradeValuation.RecipientPriorityFacts(snap), Is.Not.EqualTo(quota));
        }

        [Test]
        public void PriorityFingerprintChangesWithRosterMultiplicityAndStatus()
        {
            var host = Army(Body(2)); var intent = Preparation(host.Id, 1); var snap = Snap();
            string first = EquipmentUpgradeValuation.RecipientPriorityFacts(snap);
            intent.Attack.TargetRoster.Add(intent.Attack.TargetRoster[0]);
            string second = EquipmentUpgradeValuation.RecipientPriorityFacts(snap);
            Assert.That(second, Is.Not.EqualTo(first));
            intent.Status = IntentStatus.Suspended;
            Assert.That(EquipmentUpgradeValuation.RecipientPriorityFacts(snap), Is.Not.EqualTo(second));
        }
    }
}
#endif
