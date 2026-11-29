using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Combat;
using Game.Economy;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Units;
using UnityEngine;

namespace Game.Ai.V2
{
    // ===========================================================================================
    //  DEVELOPMENT OPPORTUNITY EVALUATOR
    // ===========================================================================================
    // One admission for preparation and ready production. A prerequisite opens a capability:
    // only its own current cost, delivery and displacement are evaluated. Missing facility and
    // operator are peer alternatives; neither pins a future product or recipient. Preparation
    // uses structural evidence in hand/map/deck, never predicted future output value.
    // A staffed facility selects actual outputs through the canonical card/recipient scorers.
    // Today's resource-window and spendable-bank gates apply only to today's step.
    // A card step (facility, hand/generated operator) carries PreparationCardScore: the ONE
    // intrinsic score of StrategicCardEvaluator (DevelopmentPreparationScorer), already net of the
    // current price, which Phase A's arbiter ranks; admission needs it positive. Only the walk of an
    // existing hero is a world task on WorldTaskScore. PreparationRank only orders peer steps.
    public enum DevRecipientKind { HandCard, GarrisonUnit, FieldUnit }
    // Identities are persisted in logs/fingerprints: Facility=0, Operator=1; new kinds go last.
    // CapacityUnlock is the stand-alone step "buy the Base's next level" for a full Base whose
    // Research/Production Facility card waits in hand: the card is only its witness, never consumed.
    public enum DevelopmentPreparationKind { Facility, Operator, CapacityUnlock }

    public sealed class DevelopmentOpportunity
    {
        public ResearchProductionMode Mode;
        public DevelopmentPreparationKind? PreparationKind;
        public HexCoord FacilityHex;
        public CardDefinition Card;
        public bool ProducesEquipment;
        public float SuccessChance;
        // READY only: the exact facility/operator source. null => a PREPARE opportunity.
        public GenerationStep Generation;
        // PREPARE only: the resources this step consumes; null for a walking hero.
        public ResourceCost StageResourceCost;
        // Ordering key between peer prerequisite steps, never added to a final score. A card step
        // (facility, hand operator, generated operator) ranks by PreparationCardScore; a walk of an
        // existing hero ranks by its TaskScore, read in card units through ActionPrice.
        internal float PreparationRank;
        // PREPARE card step only: StrategicCardEvaluator's intrinsic NetScore of exactly this
        // action (benefit - current price) from DevelopmentPreparationScorer, the same number the
        // Phase A arbiter ranks. null for an existing hero's delivery (a world task).
        public float? PreparationCardScore;
        // CapacityUnlock only: the Base tier this step buys because every unlocked slot of FacilityHex is
        // taken (it IS the whole StageResourceCost / AP of the step; the Facility placement is a later,
        // separately evaluated action).
        public BaseUpgradeTier PreparationCapacityTier;
        // Facility: the card to place. CapacityUnlock: the exact hand card the opened slot will take - a
        // structural witness, not consumed. Planning-only: its own price is the later placement's bill.
        public CardData PreparationFacilityCard;
        // CapacityUnlock plan identity, re-confirmed immediately before payment.
        public int PreparationExpectedLevel;
        public CardData PreparationOperatorCard;
        // Only an existing, eligible staffed source can mint an operator. The resulting card
        // goes into the hand first; deployment remains the usual DevelopmentOperator action.
        public GenerationStep PreparationOperatorGeneration;
        // Existing qualified hero selected for delivery, never misrepresented as an on-site
        // actor. Continuity pins this exact object until arrival or structural cancellation.
        public UnitData PreparationExistingHero;
        public int? PreparationSourceArmyId;
        public int PreparationTravelCost;

        public DevRecipientKind RecipientKind;
        public CardData RecipientCard;
        public UnitData RecipientUnit;
        // Stable owning-army identity captured at recipient selection.
        public int? RecipientArmyId;
        public string RecipientLabel;

        // Equipment: signed marginal gain on the recipient (AiPower units). Deployable: projected net
        // value of the output, already discounted by the operator-generation chance.
        public float ExpectedGain;
        // Equipment only: the tactical share of ExpectedGain (Move/Range/AP/Command/roles, AiPower
        // units) — the part EquipmentUpgradeValuation.EquipmentUpgradeValue never matchup-gates.
        public float TacticalGain;
        // Legacy preview helper result; not used to admit or rank prerequisite steps.
        public float Ev;
        // The canonical world-task value of this opportunity (see the header).
        public TaskScore WorldTaskScore;
        public float BaseValue => WorldTaskScore.Value;
        public string Explain = "";

        // Forecast-only cost beyond cards already counted in hand/deck. Never a spend authority.
        internal ResourceCost ForecastExtraCost;
        internal int ForecastUses = 1;
        public bool IsPreparation => PreparationKind.HasValue;

    }

    public static class DevelopmentOpportunityEvaluator
    {
        // Every admitted opportunity for the current settled state, best first. Empty while the
        // investment window is closed. Demand (and the capacity-upgrade look-ahead) consume this
        // list; they never re-admit with a different predicate.
        // `preparationOnly` - the PREPARE opportunities only (a staffed facility's catalog is not
        // priced) and no development forecast is published: the capacity-upgrade look-ahead reads
        // CapacityUnlock steps, which AddPreparation alone produces, and must not overwrite the
        // forecast Demand published from the complete enumeration.
        public static List<DevelopmentOpportunity> Enumerate(WorldSnapshot snap, PlayerSetupData player,
            PlayerRoot root, AiHandData hand, AiTurnContext ctx,
            IReadOnlyList<MissionIntent> activeIntents, bool preparationOnly = false)
        {
            var result = new List<DevelopmentOpportunity>();
            // No pacer: the routine never yields, so the enumeration completes right here.
            System.Collections.IEnumerator run = EnumerateRoutine(snap, player, root, hand, ctx,
                activeIntents, result, null, preparationOnly);
            while (run.MoveNext()) { }
            return result;
        }

        // The same enumeration with a frame checkpoint before every (mode, site) evaluation
        // (`pacer`; null = one synchronous run). Fills `into`, best first, when it completes.
        internal static System.Collections.IEnumerator EnumerateRoutine(WorldSnapshot snap,
            PlayerSetupData player, PlayerRoot root, AiHandData hand, AiTurnContext ctx,
            IReadOnlyList<MissionIntent> activeIntents, List<DevelopmentOpportunity> into,
            FramePacer pacer, bool preparationOnly = false)
        {
            var result = new List<DevelopmentOpportunity>();
            var forecasts = new List<DevelopmentOpportunity>();
            if (player != null && snap != null && !preparationOnly)
                ResourceStarvationRegistry.ReplaceOperationalForecast(player, snap.TurnNumber,
                    "development", null);
            if (snap?.Self?.BaseHexes == null || snap.Development == null || player == null
                || root == null || hand?.Hand == null || ctx?.ResearchProductionCatalog == null)
                yield break;
            // Exact staffed sources, including those rejected only by today's resources/window.
            // Executable enumeration elsewhere keeps its original gates.
            List<GenerationStep> forecastSources;
            CapabilityInventory inv;
            using (new Game.Core.ProfileScope("AI/Dev.Sources"))
            {
                forecastSources = preparationOnly ? new List<GenerationStep>()
                    : GenerationSource.Enumerate(player, root, ctx,
                        hand, null, null, resourceForecast: true);
                inv = CapabilityInventory.Build(snap, player, null);
            }
            ActorCommitments occupied = ActorCommitments.FromIntents(activeIntents, snap, null);
            // One settled evaluation has one immutable set of available operator sources.
            List<GenerationStep> generatedOperatorSources = null;
            // A staffed facility's catalog is priced against every recipient: reuse the verdicts of
            // an earlier Enumerate of this turn while nothing they read has changed. The key is
            // built only when a staffed facility exists; otherwise (and for the preparation-only
            // look-ahead) the verdicts are memoised for this call alone, as before.
            using var recipientMemo = new RecipientEvaluationMemo(
                !preparationOnly && snap.Development.AnyFacilityWithHero
                    ? RecipientEvaluationMemo.StoreWithDeltaScope(player,
                        DevelopmentAdmission.RecipientVerdictKey(snap, activeIntents, player, hand), snap, hand)
                    : new RecipientEvaluationMemo.VerdictStore());
            using var targetMemo = new EquipmentUpgradeValuation.EquipmentTargetMemo();
            IEnumerable<HexCoord> sites = snap.Self.BaseHexes
                .Concat(snap.Development.Facilities.Select(f => f.Hex))
                .Distinct().OrderBy(h => h.Q).ThenBy(h => h.R).ToList();

            foreach (ResearchProductionMode mode in AiArmyRoles.DevelopmentModes)
            foreach (HexCoord hex in sites)
            {
                if (pacer != null) yield return pacer.Checkpoint();
                BuildingData building = OwnWorld.Of(player).BuildingAt(hex);
                if (building == null || building.Owner != player)
                    continue;
                bool facilityReady = building.HasFacilityWithAbility(
                    ResearchProductionSystem.FacilityAbility(mode));
                UnitData actor = ResearchProductionSystem.FindActor(player, hex, mode);
                if (preparationOnly && facilityReady && actor != null)
                    continue;
                string reason = facilityReady && actor != null
                    ? AddReady(result, forecasts, forecastSources, mode, hex, snap, inv, occupied, player, root, hand, ctx)
                    : AddPreparation(result, forecasts, mode, hex, facilityReady, actor, snap, inv, occupied,
                        player, root, hand, ctx, activeIntents, ref generatedOperatorSources);
                AiDebugLog.WriteDeduped($"site:{mode}:{hex.Q},{hex.R}",
                    $"[AI][V2][Dev] site {mode} @({hex.Q},{hex.R}) "
                    + $"stage={(facilityReady && actor != null ? "READY" : "PREPARE")} {reason}");
            }

            // One best useful action, not the sum of a catalog or mutually exclusive recipients.
            DevelopmentOpportunity forecast = preparationOnly ? null : forecasts.OrderByDescending(o => o.IsPreparation ? o.PreparationRank : o.BaseValue)
                .ThenBy(o => o.Card?.authoredKey, System.StringComparer.Ordinal).FirstOrDefault();
            if (forecast != null)
            {
                int uses = Mathf.Max(1, Mathf.Min(AiConfigV2.devFacilityExpectedUses,
                    forecast.IsPreparation ? 1 : forecast.ProducesEquipment ? forecast.ForecastUses
                        : AiConfigV2.devFacilityExpectedUses));
                var cost = new ResourceBundle();
                foreach (ResourceType t in ResourceBundle.All)
                    cost.Add(t, Mathf.Max(0, (forecast.IsPreparation ? forecast.StageResourceCost : forecast.Card?.resourceCost)?.Get(t) ?? 0) * uses
                        + Mathf.Max(0, forecast.ForecastExtraCost?.Get(t) ?? 0));
                ResourceStarvationRegistry.ReplaceOperationalForecast(player, snap.TurnNumber,
                    "development", new Dictionary<string, ResourceBundle> { ["development"] = cost });
            }

            result = result.OrderByDescending(o => o.BaseValue)
                .ThenBy(o => (int)o.Mode).ThenBy(o => o.FacilityHex.Q).ThenBy(o => o.FacilityHex.R)
                .ThenBy(o => o.Card?.authoredKey, System.StringComparer.Ordinal)
                .ThenBy(o => o.Generation?.CardKey, System.StringComparer.Ordinal)
                .ThenBy(o => RecipientKey(o), System.StringComparer.Ordinal).ToList();
            foreach (DevelopmentOpportunity op in result)
                AiDebugLog.WriteDeduped(
                    $"op:{op.Mode}:{op.FacilityHex.Q},{op.FacilityHex.R}:{op.PreparationKind}:{op.Card?.authoredKey}",
                    $"[AI][V2][Dev]   {(op.IsPreparation ? "prepare" : "ready")} "
                    + $"{op.Explain} base {op.BaseValue:0.0}");
            into.AddRange(result);
        }

        // Fills this turn's (equipment, recipient) verdict store ahead of Demand, one offered
        // equipment card at a time with a frame checkpoint in between, so the first READY
        // enumeration of a turn does not price the whole catalog against every recipient inside
        // one frame (2026-10-17 profile: 75 ms, 211 deltas). Same sources, key and verdict code
        // as Enumerate; when the key no longer matches at Enumerate time the warm-up was merely
        // wasted, never wrong.
        internal static System.Collections.IEnumerator WarmVerdicts(WorldSnapshot snap,
            PlayerSetupData player, PlayerRoot root, AiHandData hand, AiTurnContext ctx,
            IReadOnlyList<MissionIntent> activeIntents, FramePacer pacer)
        {
            if (snap?.Self?.BaseHexes == null || snap.Development?.AnyFacilityWithHero != true
                || player == null || root == null || hand?.Hand == null
                || ctx?.ResearchProductionCatalog == null)
                yield break;
            RecipientEvaluationMemo.VerdictStore store = RecipientEvaluationMemo.StoreWithDeltaScope(player,
                DevelopmentAdmission.RecipientVerdictKey(snap, activeIntents, player, hand), snap, hand);
            List<GenerationStep> sources = GenerationSource.Enumerate(player, root, ctx,
                hand, null, null, resourceForecast: true);
            CapabilityInventory inv = CapabilityInventory.Build(snap, player, null);
            EquipmentUpgradeValuation.EquipmentTargetMemo targets =
                EquipmentUpgradeValuation.EquipmentTargetMemo.Detached();
            var warmed = new HashSet<CardDefinition>();
            // Fate-bearing outputs last: their hero verdicts run the operator look-ahead, which
            // prices every leaf output against every recipient inside ONE verdict. Warmed first,
            // those leaf verdicts are already in the shared store, one card per frame.
            foreach (GenerationStep source in sources.OrderBy(s =>
                s.CardDef?.equipment?.statChanges?.Any(c => c.stat == EquipmentStat.Fate) == true))
            {
                if (!source.ProducesEquipment || source.CardDef?.equipment == null
                    || !warmed.Add(source.CardDef))
                    continue;
                // One recipient per checkpoint: a single card against every recipient is itself
                // several frames of work (2026-10-24 profile: 32 verdicts, 534 ms in one frame).
                // The recipient list is taken once per card; nothing mutates the world in between.
                // EquipmentOpportunities' order: the in-advance recipients only while no required
                // one is accepted, so nothing is priced that Enumerate never reads.
                List<(CardData Card, UnitData Unit, ArmyData Army, bool InAdvance)> recipients;
                using (targets.Enter())
                    recipients = PricingOrder(snap, hand.Hand, player);
                bool requiredAccepted = false;
                foreach (var (card, unit, _, inAdvance) in recipients)
                {
                    if (inAdvance && requiredAccepted)
                        break;
                    if (pacer != null)
                        yield return pacer.Checkpoint();
                    using (new RecipientEvaluationMemo(store))
                    using (targets.Enter())
                    {
                        RecipientVerdict v = EvaluateRecipient(source.CardDef, (object)unit ?? card, card, unit,
                            memoised: true, futureAttachment: true, ignoreApForMeasurement: false,
                            generatedPreview: null, root, snap, inv, hand.Hand);
                        requiredAccepted |= !inAdvance && IsAccepted(v);
                    }
                }
            }
        }

        // Phase A re-enumerates a READY output's recipients on every pass (feasible set, top-K,
        // delivery check). Same verdict code, store and key as Enumerate with the same intents, so on
        // an unchanged world it reuses the verdicts Demand already priced; any change the key reads
        // (a played card, a refreshed snapshot) replaces the store and prices afresh. Without the
        // intents the key cannot match Enumerate's: verdicts are then memoised for this call only.
        internal static List<DevelopmentOpportunity> SettledEquipmentOpportunities(GenerationStep live,
            WorldSnapshot snap, CapabilityInventory inv, PlayerSetupData player, PlayerRoot root,
            AiHandData hand, IReadOnlyList<MissionIntent> activeIntents)
        {
            RecipientEvaluationMemo.VerdictStore store;
            if (activeIntents != null && snap?.Development?.AnyFacilityWithHero == true)
                using (new Game.Core.ProfileScope("AI/Dev.VerdictKey"))
                    store = RecipientEvaluationMemo.StoreWithDeltaScope(player,
                        DevelopmentAdmission.RecipientVerdictKey(snap, activeIntents, player, hand), snap, hand);
            else
                store = new RecipientEvaluationMemo.VerdictStore();
            using var recipientMemo = new RecipientEvaluationMemo(store);
            using var targetMemo = new EquipmentUpgradeValuation.EquipmentTargetMemo();
            return EquipmentOpportunities(live.Mode, live.FacilityHex, live.CardDef, live.SuccessChance,
                live, snap, inv, player, root, hand, out _, futureAttachment: true);
        }

        // Structural (resource/AP-free) reasons a base cannot be prepared for `mode`, or null. Also
        // yields the hand facility cards and, for a full Base, the capacity tier the step would buy.
        // The one owner of these clauses: AddPreparation and SelectedPreparationSite both read it.
        private static string StructuralPreparationBlock(ResearchProductionMode mode, HexCoord hex,
            bool facilityReady, bool facilityOfModeExists, IReadOnlyList<CardDefinition> deck,
            PlayerSetupData player, AiHandData hand,
            AiTurnContext ctx, out List<CardData> facilityCards, out BaseUpgradeTier capacityTier,
            bool ignoreSiteContest = false, IEnumerable<ArmyData> projectedArmies = null)
        {
            facilityCards = new List<CardData>();
            capacityTier = null;
            if (!ignoreSiteContest && BattleInitiator.FindEnemyAt(hex, player) != null)
                return "reason=enemy_on_site";
            if (!IsPreparationSite(player, hex)) return "reason=no_own_base";
            List<CardDefinition> offered = ResearchProductionSystem.OfferedCards(ctx.ResearchProductionCatalog, mode, player);
            if (offered.Count == 0)
                return "reason=no_mode_catalog";
            // Structural applicability, not selection/EV of a particular future product. Resolve
            // blueprint results exactly like GenerationSource and include the WHOLE own deck.
            // Current recipients must have a free slot; future deck cards have no occupied slot.
            List<CardDefinition> outputs = offered.Select(ctx.ResearchProductionCatalog.ResolveResult)
                .Where(d => d != null && !string.IsNullOrWhiteSpace(d.authoredKey)).Distinct().ToList();
            List<UnitData> units = (projectedArmies ?? OwnWorld.Of(player).Armies).Where(a => a != null && !a.IsPrison)
                .SelectMany(a => a.Members).Where(u => u != null && !u.IsPrisoner && !u.IsSummoned).ToList();
            if (!outputs.Any(output => output.cardType == CardType.Unit || output.cardType == CardType.Hero
                || output.cardType == CardType.Equipment
                    && (units.Any(u => EquipmentSystem.CanAttachPreview(output, u, out _))
                        || ((IReadOnlyList<CardData>)hand?.Hand ?? System.Array.Empty<CardData>())
                            .Any(c => c?.Definition != null && EquipmentSystem.CanAttachPreview(output, c, out _))
                        || (deck ?? System.Array.Empty<CardDefinition>())
                            .Any(d => EquipmentSystem.FitsHost(output, d, out _)))))
                return "reason=no_applicable_mode_output";
            // A built facility of this mode elsewhere is reused, never duplicated.
            if (!facilityReady && facilityOfModeExists)
                return "reason=mode_facility_exists_elsewhere";
            if (!facilityReady)
                facilityCards = HandFacilityCards(mode, hand);
            bool futureFacility = facilityReady || facilityCards.Count > 0 || deck?.Any(d =>
                d?.cardType == CardType.Facility && d.grantedAbilities?.Contains(
                    ResearchProductionSystem.FacilityAbility(mode)) == true) == true;
            if (!futureFacility)
                return "reason=no_facility_path";
            // Every unlocked slot of this Base is taken: the next Base tier is a stand-alone step of its
            // own (CapacityUnlock), priced and paid for itself; the Facility placement it makes possible is a
            // later action evaluated on the refreshed world. StrategicMaintenancePolicy owns which tier
            // opens a slot. No unlockable tier left -> the site cannot host it.
            if (!facilityReady && OwnWorld.Of(player).BuildingAt(hex)?.FindFirstAvailableFacilitySlot() < 0)
            {
                capacityTier = StrategicMaintenancePolicy.CapacityUnlockTierAt(
                    OwnWorld.Of(player).BuildingAt(hex), ctx);
                if (capacityTier == null)
                    return "reason=no_facility_slot";
            }
            return null;
        }

        // The hand Facility cards that found a site of `mode` - the one reading of "the Facility stage
        // is playable now" (StructuralPreparationBlock and the operator duty both read it).
        private static List<CardData> HandFacilityCards(ResearchProductionMode mode, AiHandData hand) =>
            (hand?.Hand ?? (IReadOnlyList<CardData>)System.Array.Empty<CardData>())
                .Where(c => c?.Definition?.cardType == CardType.Facility
                    && c.Definition.grantedAbilities?.Contains(ResearchProductionSystem.FacilityAbility(mode)) == true)
                .ToList();

        // THE operator DUTY of `mode`: the selected preparation site, but only while its Facility stage
        // is playable now (a Facility card of the mode in hand). Selection stays Development's own
        // staging fact (an operator may still come first while the Facility is in the deck -
        // FreeOperatorCanComeFirst...); the duty is a hard veto on the operator leaving for Economy,
        // Raid, Attack, Housekeeping and Materialization, and a hard veto needs a live plan.
        // 2026-11-18 (match Draven vs Halden): Halden's Assembler Rusty Miller sat in hand T1-T11
        // while every Human/Materials extraction was rejected operator_leaves_served_facility - his
        // own projected placement elected the Citadel as the Production site on a Factory that was
        // only in the deck (Development: current_stage_not_worth_playing); later he stood pinned in a
        // garrison for the rest of the match. Income stayed 5/turn (Human 1) and the Citadel fell.
        // The duty returns the same pass a Facility card of the mode reaches the hand.
        internal static HexCoord? PreparationDutySite(ResearchProductionMode mode, WorldSnapshot snap,
            PlayerSetupData player, AiHandData hand, AiTurnContext ctx,
            IReadOnlyList<MissionIntent> activeIntents, ArmyData projectedArmy = null,
            ArmyData replacedArmy = null) =>
            HandFacilityCards(mode, hand).Count == 0 ? null
                : SelectedPreparationSite(mode, snap, player, hand, ctx, activeIntents, projectedArmy, replacedArmy);

        // THE preparation site of `mode` while no facility of the mode exists, derived from the live
        // world (no stored assignment): 1) a delivery already walking a qualified hero to a viable
        // base; 2) the first viable own base, in (Q,R) order, that already holds a qualified operator.
        // Null: nothing is prepared yet, every viable base stays an alternative. A base that loses its
        // structural path (enemy, no card/slot/catalog) or its hero stops being selected in the same
        // pass, so the choice never outlives its reason; AP/resource shortage never enters.
        internal static HexCoord? SelectedPreparationSite(ResearchProductionMode mode, WorldSnapshot snap,
            PlayerSetupData player, AiHandData hand, AiTurnContext ctx,
            IReadOnlyList<MissionIntent> activeIntents, ArmyData projectedArmy = null,
            ArmyData replacedArmy = null) =>
            SelectedPreparationSite(mode, player, hand, ctx, activeIntents, snap?.Self?.Deck,
                snap?.Self?.BaseHexes, projectedArmy, replacedArmy);

        // The same rule read from the LIVE world (hand, deck, registries, standing intents): the one
        // answer for Provisioning and Execution re-checks, never a stale snapshot.
        // `intents` - the player's durable intents, supplied by the live caller.
        internal static HexCoord? SelectedPreparationSite(ResearchProductionMode mode,
            PlayerSetupData player, AiHandData hand, AiTurnContext ctx, IMissionIntentView intents,
            ArmyData projectedArmy = null, ArmyData replacedArmy = null)
        {
            if (player == null) return null;
            return SelectedPreparationSite(mode, player, hand, ctx,
                intents?.All.Where(i => i != null && i.Status == IntentStatus.Active).ToList(),
                hand?.RemainingDeck,
                OwnWorld.Of(player).Buildings.Where(b => b.IsBase)
                    .Select(b => b.Hex).ToList(), projectedArmy, replacedArmy);
        }

        // Live duty test shared by every layer that moves an operator-bearing field army: the army
        // takes the last qualified operator of a served facility / the selected preparation site away
        // and the operator cannot legally stay home (LocalOperatorRelease.CanKeepOperatorsHome).
        internal static bool OperatorDutyBlocksDeparture(PlayerSetupData player, ArmyData army,
            AiHandData hand, AiTurnContext ctx, ActorCommitments commitments, IMissionIntentView intents) =>
            OperatorDutyBlocksDeparture(player, army, commitments, LivePreparationSite(player, hand, ctx, intents));

        internal static bool OperatorDutyBlocksDeparture(PlayerSetupData player, ArmyData army,
            ActorCommitments commitments, System.Func<ResearchProductionMode, HexCoord?> site) =>
            AiArmyRoles.DepartureStripsOperator(player, army, site)
            && !LocalOperatorRelease.CanKeepOperatorsHome(player, army, commitments, site, out _);

        // The live DUTY site (PreparationDutySite's rule on the live world); every reader is a duty test.
        internal static System.Func<ResearchProductionMode, HexCoord?> LivePreparationSite(
            PlayerSetupData player, AiHandData hand, AiTurnContext ctx, IMissionIntentView intents) =>
            mode => HandFacilityCards(mode, hand).Count == 0 ? null
                : SelectedPreparationSite(mode, player, hand, ctx, intents);

        // The operators the departing `army` leaves in the local garrison (empty when none is needed).
        internal static IReadOnlyList<UnitData> OperatorsStayingHome(PlayerSetupData player,
            ArmyData army, AiHandData hand, AiTurnContext ctx, IMissionIntentView intents) =>
            player == null || army == null || army.IsGarrison ? System.Array.Empty<UnitData>()
                : LocalOperatorRelease.OperatorsNeededHome(player, army, LivePreparationSite(player, hand, ctx, intents));

        private static HexCoord? SelectedPreparationSite(ResearchProductionMode mode,
            PlayerSetupData player, AiHandData hand, AiTurnContext ctx,
            IReadOnlyList<MissionIntent> activeIntents, IReadOnlyList<CardDefinition> deck,
            IEnumerable<HexCoord> baseHexes, ArmyData projectedArmy = null, ArmyData replacedArmy = null)
        {
            if (baseHexes == null || player == null
                || hand?.Hand == null || ctx?.ResearchProductionCatalog == null)
                return null;
            // Read the same roster universe before and after materialization. Replacing the
            // recipient prevents a removed/moved operator from surviving in the live registry
            // projection; operators in every other own container still staff their sites.
            var armies = OwnWorld.Of(player).Armies
                .Where(a => a != null && a != replacedArmy && a != projectedArmy).ToList();
            if (projectedArmy != null) armies.Add(projectedArmy);
            bool HasActor(HexCoord hex) => armies.Any(a => a.Owner == player && !a.IsPrison
                && a.Hex.Equals(hex) && a.Members.Any(u => u != null && u.IsHero
                    && !u.IsPrisoner && u.HasAbility(ResearchProductionSystem.RoleAbility(mode))));
            bool facilityOfModeExists = OwnWorld.Of(player).Buildings.Any(b => b.HasFacilityWithAbility(ResearchProductionSystem.FacilityAbility(mode)));
            // `needsUnlock` — every slot is taken: the site first needs the paid CapacityUnlock step.
            bool Viable(HexCoord hex, out bool needsUnlock)
            {
                needsUnlock = false;
                BuildingData b = OwnWorld.Of(player).BuildingAt(hex);
                if (b == null || b.Owner != player
                    || b.HasFacilityWithAbility(ResearchProductionSystem.FacilityAbility(mode))
                    || StructuralPreparationBlock(mode, hex, false, facilityOfModeExists, deck, player,
                        hand, ctx, out _, out BaseUpgradeTier tier, projectedArmies: armies) != null)
                    return false;
                needsUnlock = tier != null;
                return true;
            }
            string role = ResearchProductionSystem.RoleAbility(mode);
            if (activeIntents != null)
                foreach (MissionIntent i in activeIntents
                    .Where(x => x?.Status == IntentStatus.Active && x.Development != null
                        && x.Development.Mode == mode)
                    .OrderBy(x => x.Development.FacilityHex.Q).ThenBy(x => x.Development.FacilityHex.R))
                {
                    UnitData hero = i.Development.Hero;
                    if (hero != null && hero.Owner == player && hero.IsHero && !hero.IsPrisoner
                        && hero.HasAbility(role)
                        && armies.Any(a => a.Owner == player && !a.IsPrison
                            && a.Members.Contains(hero))
                        && Viable(i.Development.FacilityHex, out _))
                        return i.Development.FacilityHex;
                }
            // 2026-10-17 — a staffed base whose slots are all taken does not lock the mode while
            // another viable base still has a free slot: its path carries one more paid step
            // (CapacityUnlock), so every viable base stays an alternative and the priced steps
            // compete (AddPreparation adds that step's price to a walk toward a full base).
            // Playtest: Cassia's Research operator stood in the full Citadel (-5,1), the free Bases
            // (-6,5)/(-3,4) were never offered and the Laboratory sat in hand T16-T22.
            HexCoord? staffed = null;
            bool staffedNeedsUnlock = false, freeSlotElsewhere = false;
            foreach (HexCoord hex in baseHexes.Distinct().OrderBy(h => h.Q).ThenBy(h => h.R))
            {
                if (!Viable(hex, out bool needsUnlock))
                    continue;
                if (!needsUnlock)
                    freeSlotElsewhere = true;
                if (!HasActor(hex))
                    continue;
                if (!staffed.HasValue || (staffedNeedsUnlock && !needsUnlock))
                {
                    staffed = hex;
                    staffedNeedsUnlock = needsUnlock;
                }
            }
            return staffed.HasValue && staffedNeedsUnlock && freeSlotElsewhere ? null : staffed;
        }

        // READY — one opportunity per affordable Equipment offering at this staffed facility.
        private static string AddReady(List<DevelopmentOpportunity> result,
            List<DevelopmentOpportunity> forecasts, IReadOnlyList<GenerationStep> sources,
            ResearchProductionMode mode, HexCoord hex, WorldSnapshot snap, CapabilityInventory inv,
            ActorCommitments occupied, PlayerSetupData player, PlayerRoot root, AiHandData hand,
            AiTurnContext ctx)
        {
            using var __scope = new Game.Core.ProfileScope("AI/Dev.AddReady");
            int admitted = 0, offered = 0;
            string last = "no_affordable_offering";
            foreach (GenerationStep source in sources)
            {
                if (source.Mode != mode || !source.FacilityHex.Equals(hex) || source.CardDef == null)
                    continue;
                offered++;
                CardDefinition card = source.CardDef;
                if (!source.ProducesEquipment)
                {
                    // The same canonical investment scorer proves force/placement need. Only
                    // Materialization may actually choose and execute a deployable output.
                    DevelopmentOpportunity future = PrepareDeployable(card, mode, hex, source.Hero,
                        1f, snap, inv, occupied, player, root, hand, ctx, source);
                    if (future != null)
                    {
                        future.WorldTaskScore = BuildDevelopmentScore(future.SuccessChance
                            * ForceNeedModel.JustifiedForceNeed(snap).Total * ForceBodies(card));
                        if (future.Ev > AiConfigV2.devEvMargin
                            && future.BaseValue > AiConfigV2.allocatorSliceEpsilon) forecasts.Add(future);
                    }
                    last = $"'{card.displayName}':output_is_materialization_chain";
                    continue;
                }
                DevelopmentOpportunity best = BestEquipmentOpportunity(mode, hex, card,
                    source.SuccessChance, source, snap, inv, player, root, hand, out string recipient);
                if (best == null)
                {
                    last = $"'{card.displayName}':no_recipient({recipient})";
                    continue;
                }
                // Repeat damping is already inside the gain (EquipmentOpportunities, source set); there is no supply term.
                best.WorldTaskScore = BuildDevelopmentScore(
                    best.SuccessChance * EquipmentUpgradeValuation.EquipmentUpgradeValue(best));
                MaterializationPlan plan = MaterializationPlanFactory.MakeDevelopmentUpgradePlan(
                    best, source, DesireAxis.Development);
                TradeFunding.TryPlan(player, root, ctx, plan.ResCost, out plan.TradeFunding);
                float ev = StrategicCardEvaluator.ScoreGeneratedEquipmentUpgrade(best, plan,
                    snap, player, root, ctx);
                if (ev > AiConfigV2.devEvMargin
                    && best.BaseValue > AiConfigV2.allocatorSliceEpsilon) forecasts.Add(best);

                List<ResourceType> closed = DevelopmentInvestmentGate.ClosedResources(
                    player, snap.TurnNumber, card.resourceCost);
                if (closed.Count > 0)
                {
                    last = $"'{card.displayName}':window_closed({ResourceList(closed)})";
                    continue;
                }
                if (!GenerationSource.FitsReservedAffordability(root, player, ctx, card))
                {
                    last = $"'{card.displayName}':resources_unavailable";
                    continue;
                }
                int creationAp = ResearchProductionSystem.AttemptApCost(card);
                if (!root.CanSpendActionPoints(creationAp))
                {
                    last = $"'{card.displayName}':needs_{creationAp}_creation_ap";
                    continue;
                }
                // Sunk facility: no investment EV here, but the card score itself
                // (ScoreGeneratedEquipmentUpgrade, the one Phase A plays CardUpgrade by; the chain's
                // price does not depend on the recipient, so the most valuable one is its maximum)
                // must clear the margin. 2026-11-01 (owner decision) — an offering that loses to
                // holding was admitted every pass and refused every time (Draven T16-T19: ~20 per
                // pass, ~130 DEV demands per turn, play -0.66 against hold 0).
                if (ev <= AiConfigV2.devEvMargin)
                {
                    last = $"'{card.displayName}':card_ev_{ev:0.00}_not_above_{AiConfigV2.devEvMargin:0.00}";
                    continue;
                }
                best.Explain = $"{best.Mode} '{card.displayName}' -> {best.RecipientLabel} "
                    + $"p={best.SuccessChance:0.00} G={best.ExpectedGain:0.0} tactical={best.TacticalGain:0.0} "
                    + best.Explain;
                result.Add(best);
                admitted++;
            }
            return $"offerings={offered} admitted={admitted}"
                + (admitted == 0 ? $" reason={last}" : "");
        }

        // PREPARE — the facility card and/or the operator are still missing. Every catalog output
        // is projected through its canonical scorer; the investment EV admits it.
        private static string AddPreparation(List<DevelopmentOpportunity> result,
            List<DevelopmentOpportunity> forecasts,
            ResearchProductionMode mode, HexCoord hex, bool facilityReady, UnitData actor,
            WorldSnapshot snap, CapabilityInventory inv, ActorCommitments occupied,
            PlayerSetupData player, PlayerRoot root, AiHandData hand, AiTurnContext ctx,
            IReadOnlyList<MissionIntent> activeIntents, ref List<GenerationStep> generatedOperatorSources,
            bool describeOnly = false)
        {
            using var __scope = new Game.Core.ProfileScope("AI/Dev.AddPreparation");
            string blocked = StructuralPreparationBlock(mode, hex, facilityReady,
                snap.Development.Facilities.Any(f => f.Mode == mode), snap.Self.Deck, player, hand, ctx,
                out List<CardData> facilityCards, out BaseUpgradeTier capacityTier);
            if (blocked != null)
                return blocked;
            facilityCards = facilityCards
                .OrderBy(c => ActionPrice.ToCardScore(c.EffectivePlayApCost)
                    + StrategicCardEvaluator.StrategicResourceCostValue(c.EffectivePlayResourceCost, snap))
                .ToList();
            // ONE preparation site per mode: a base that already holds a qualified operator (or has
            // one on the way) keeps being prepared; every other base yields to it, so a completed
            // delivery is never sold again as a fresh capability opening on a second base.
            if (!facilityReady)
            {
                HexCoord? chosen = SelectedPreparationSite(mode, snap, player, hand, ctx, activeIntents);
                if (chosen.HasValue && !chosen.Value.Equals(hex))
                    return $"reason=preparation_site_selected=({chosen.Value.Q},{chosen.Value.R})";
            }
            ResourceBundle available = describeOnly ? default : TurnResourceBook.FreeResources(player, root, ctx);
            System.Func<ResourceType, float> spendable = available.Get;
            // Peer hand facilities are ranked by the one card score of today's step (placement),
            // not by the cheapest bill: a weak cheap card must not hide a better one from the arbiter.
            // Desire facts keep the structural order. On a full Base the card is only the capacity
            // step's witness (the cheapest structural card; the step's score does not depend on it).
            CardData facility = facilityCards.FirstOrDefault();
            float facilityScore = 0f;
            if (capacityTier != null)
            {
                if (!describeOnly)
                    facilityScore = DevelopmentPreparationScorer.CapacityUnlock(capacityTier, snap, spendable, player);
            }
            else if (!describeOnly && facilityCards.Count > 1)
            {
                facility = null;
                facilityScore = float.NegativeInfinity;
                foreach (CardData candidate in facilityCards)
                {
                    float s = DevelopmentPreparationScorer.Facility(candidate,
                        candidate.EffectivePlayApCost,
                        candidate.EffectivePlayResourceCost,
                        snap, inv, hand, spendable, player);
                    if (s > facilityScore) { facility = candidate; facilityScore = s; }
                }
            }
            else if (!describeOnly && facility != null)
                facilityScore = DevelopmentPreparationScorer.Facility(facility,
                    facility.EffectivePlayApCost,
                    facility.EffectivePlayResourceCost,
                    snap, inv, hand, spendable, player);
            bool operatorInTransit = activeIntents?.Any(i => i?.Status == IntentStatus.Active
                && i.Development != null && i.Development.Mode == mode
                && i.Development.FacilityHex.Equals(hex) && i.Development.Hero?.Owner == player
                && !i.Development.Hero.IsPrisoner
                && i.Development.Hero.HasAbility(ResearchProductionSystem.RoleAbility(mode))
                && OwnWorld.Of(player).Armies.Any(a => a != null && !a.IsPrison
                    && a.Members.Contains(i.Development.Hero))) == true;
            IDevelopmentLifecycleView lifecycle = snap.Intents?.Development;
            CardData pendingOperator = lifecycle?.GeneratedOperatorFor(hex, mode, snap.TurnNumber);
            CardData operatorCard = null;
            float operatorScore = 0f;
            // The chosen card's facility-hex placement: its full AP (a bench as a new army adds
            // CreateArmy) is the step's AP, as InfrastructureFulfillment executes it.
            PlacementOption? operatorPlacement = null;
            if (actor == null && !operatorInTransit)
            {
                // Peer hand operators compete as the hero cards they are: the one card score of
                // deploying each onto this facility hex, then the cheaper bill. A pending generated
                // card keeps its claim first.
                // 2026-11-20 (owner) — the garrison, or a hero-only bench on the hex when the
                // garrison is full (PlacementSelector.FacilityOperatorPlacements, the one list).
                var eligible = hand.Hand
                    .Select((c, ordinal) => (card: c, ordinal))
                    .Where(x => x.card?.Definition?.cardType == CardType.Hero
                        && MaterializationChainMatching.EffectiveAbilities(x.card.Definition, x.card.Equipment, x.card.Mutator)
                            .Contains(ResearchProductionSystem.RoleAbility(mode))
                        && (lifecycle?.CanUseGeneratedOperatorAt(x.card, hex, mode, snap.TurnNumber) ?? true))
                    .Select(x => (x.card, x.ordinal, placement: FirstOperatorPlacement(player, root, hand, ctx,
                        hex, x.card, occupied)))
                    .Where(x => x.placement.HasValue)
                    .Select(x => (x.card, x.placement, score: describeOnly ? 0f
                        : DevelopmentPreparationScorer.HandOperator(x.card, x.ordinal, mode, x.placement.Value,
                            snap, inv, spendable, player)))
                    .ToList();
                var best = eligible
                    .OrderBy(x => ReferenceEquals(x.card, pendingOperator) ? 0 : 1)
                    .ThenByDescending(x => x.score)
                    .ThenBy(x => ActionPrice.ToCardScore(x.placement.Value.Bind(x.card).TotalApCost)
                        + StrategicCardEvaluator.StrategicResourceCostValue(x.card.EffectivePlayResourceCost, snap))
                    .Select(x => ((CardData card, PlacementOption? placement, float score)?)x)
                    .FirstOrDefault();
                if (best.HasValue)
                {
                    operatorCard = best.Value.card;
                    operatorPlacement = best.Value.placement;
                    operatorScore = best.Value.score;
                }
            }
            UnitData remote = null;
            ArmyData remoteArmy = null;
            int remoteTravel = int.MaxValue;
            float remoteCost = float.PositiveInfinity;
            if (actor == null && !operatorInTransit && ctx.Map != null)
            {
                foreach (ArmyData army in OwnWorld.Of(player).Armies)
                {
                    // An army Phase A materialized this turn for another axis is not taken apart.
                    if (army == null || army.IsPrison || army.Hex.Equals(hex)
                        || occupied.IsArmyClaimed(army.Id)
                        || StrategicCapabilityLeaseRegistry.LeasedAxis(player, ctx.TurnNumber, army.Id)
                            is DesireAxis leased && leased != DesireAxis.Development)
                        continue;
                    UnitData candidate = army.IsGarrison
                        ? AiArmyRoles.BestSparableDevelopmentHero(player, army,
                            ResearchProductionSystem.RoleAbility(mode))
                        : AiArmyRoles.IsHeroLed(army) ? army.Members.FirstOrDefault(u =>
                            u != null && u.IsHero && !u.IsPrisoner
                            && u.HasAbility(ResearchProductionSystem.RoleAbility(mode)))
                        // A second hero of a led army: detached alone, the army is not turned around.
                        : army.Members.FirstOrDefault(u => u != null && u.IsHero && !u.IsPrisoner
                            && u.HasAbility(ResearchProductionSystem.RoleAbility(mode))
                            && AiArmyRoles.IsDetachedFieldDelivery(army, u));
                    if (candidate == null || candidate.Owner != player)
                        continue;
                    // Never strip a different active facility of its exact operator.
                    if (AiArmyRoles.OperatesWorkingFacility(player, candidate, army.Hex))
                        continue;
                    // Nor the sole operator of a preparation site selected for another mode.
                    if (AiArmyRoles.FacilityNeedsHero(player, army, candidate,
                            otherMode => PreparationDutySite(otherMode, snap, player, hand, ctx, activeIntents)))
                        continue;
                    int route = army.IsGarrison || AiArmyRoles.IsDetachedFieldDelivery(army, candidate)
                        ? SafeStepPathing.FindSafePathCost(ctx.Map, player,
                            army.Hex, hex, candidate.MoveMax)
                        : SafeStepPathing.FindSafePathCost(ctx.Map, army, hex);
                    if (route == int.MaxValue)
                        continue;
                    // The walk's real AP (container, activation now, re-activation on every
                    // further turn of the march) at the one price; the live AP envelope is
                    // recalculated in Provisioning, not here.
                    var delivery = OperatorDeliveryFacts(army, candidate, route);
                    float cost = ActionPrice.ToCardScore(delivery.ActionAp + delivery.ActivationNow
                        + ActionPrice.RecurringAp(delivery.RecurringActivationAp, delivery.EtaTurns));
                    if (cost >= remoteCost)
                        continue;
                    remote = candidate;
                    remoteArmy = army;
                    remoteTravel = route;
                    remoteCost = cost;
                }
                if (operatorCard != null && remote != null)
                {
                    float handCost = ActionPrice.ToCardScore(operatorPlacement?.Bind(operatorCard).TotalApCost
                            ?? operatorCard.EffectivePlayApCost)
                        + StrategicCardEvaluator.StrategicResourceCostValue(
                            operatorCard.EffectivePlayResourceCost, snap);
                    if (handCost <= remoteCost)
                    {
                        remote = null;
                        remoteArmy = null;
                        remoteTravel = 0;
                    }
                    else
                        operatorCard = null;
                }
            }
            GenerationStep generatedOperator = null;
            float generatedScore = 0f;
            // Do not start a factory on the fantasy of a future Hero. A real, staffed,
            // currently eligible OTHER facility must already offer the exact qualified
            // Hero card. Source eligibility, authored identity and resources belong to
            // GenerationSource; this evaluator only picks the cheapest legal witness.
            if (actor == null && !operatorInTransit && operatorCard == null && remote == null)
            {
                if (generatedOperatorSources == null)
                    generatedOperatorSources = GenerationSource.Enumerate(player, root, ctx, hand,
                        claimedUseKeys: null, triedCardKeys: null, resourceForecast: true);
                // Peer Challenges rank by the card score of the operator each would mint (benefit
                // x success chance - the Challenge paid in full), then the cheaper bill.
                var witnesses = generatedOperatorSources
                    .Where(g => IsGeneratedOperatorCandidate(g, mode)
                        && OwnWorld.Of(player).ArmiesAt(g.FacilityHex).Any(source => !source.IsPrison
                            && source.Members.Contains(g.Hero)
                            && !occupied.IsArmyClaimed(source.Id)))
                    .Select(g => (g, placements: PlacementSelector.FacilityOperatorPlacements(
                        player, hex, g.CardDef, occupied)))
                    .Where(x => x.placements.Count > 0)
                    .Select(x => (step: x.g, score: describeOnly ? 0f
                        : DevelopmentPreparationScorer.GeneratedOperator(x.g, mode, x.placements[0], snap, inv,
                            spendable, player)))
                    .OrderByDescending(x => x.score)
                    .ThenBy(x => ActionPrice.ToCardScore(ResearchProductionSystem.AttemptApCost(x.step.ChallengeCard))
                        + StrategicCardEvaluator.StrategicResourceCostValue(
                            x.step.GenerationResourceCost, snap))
                    .ThenBy(x => x.step.CardKey, System.StringComparer.Ordinal)
                    .ToList();
                if (witnesses.Count > 0)
                {
                    generatedOperator = witnesses[0].step;
                    generatedScore = witnesses[0].score;
                }
            }
            // Facility stage only: the qualified Hero may still be in the remaining deck. Building
            // the facility now and drawing its operator on a later turn is a normal staged plan;
            // the operator stage itself still needs a real operator (hand, map or Challenge).
            // One deck promise at a time: while any facility already waits for its operator, a
            // second facility must not be built on the same future draw.
            CardDefinition deckOperator = null;
            if (actor == null && !operatorInTransit && operatorCard == null && remote == null
                && generatedOperator == null && !snap.Development.AnyOperatorlessFacility)
                deckOperator = snap.Self.Deck?
                    .Where(d => d != null && d.cardType == CardType.Hero
                        && MaterializationChainMatching.EffectiveAbilities(d, null)
                            .Contains(ResearchProductionSystem.RoleAbility(mode)))
                    .OrderBy(d => StrategicCardEvaluator.StrategicResourceCostValue(d.resourceCost, snap))
                    .ThenBy(d => d.authoredKey, System.StringComparer.Ordinal)
                    .FirstOrDefault();
            if (actor == null && !operatorInTransit && operatorCard == null && remote == null && generatedOperator == null
                && deckOperator == null)
                return "reason=no_operator";

            // Preparation opens a capability; it does not commit to a future catalog output.
            // Both components are alternatives at the first step. Only the selected action's bill
            // and actor opportunity cost are evaluated; completed components are sunk facts.
            int candidates = 0, admitted = 0;
            string rejection = "no_current_component";
            // cardScore - the intrinsic card score of this exact step (null: a walk of an existing
            // hero, a world task priced in TaskScore).
            // 2026-10-17 — an operator brought to a full Base only pays off after that Base's
            // CapacityUnlock: the step carries that price, so a walk to a free-slot Base is not
            // outranked merely by a shorter route (Cassia T13: Citadel route 1 net 7.33 vs free
            // Base (-6,5) route 3 net 5.33, then the Citadel needed an unlock it never won).
            float sitePrerequisite = !describeOnly && !facilityReady && capacityTier != null
                ? StrategicMaintenancePolicy.CapacityTierPrice(capacityTier, snap) : 0f;
            void Add(DevelopmentPreparationKind kind, ResourceCost cost, CardData card,
                GenerationStep generated, UnitData hero, ArmyData sourceArmy, int travel,
                float? cardScore = null)
            {
                float prerequisite = kind == DevelopmentPreparationKind.Operator ? sitePrerequisite : 0f;
                if (cardScore.HasValue)
                    cardScore -= prerequisite;
                candidates++;
                var delivery = hero != null ? OperatorDeliveryFacts(sourceArmy, hero, travel) : default;
                float displaced = hero != null && sourceArmy != null
                    ? MissionIntent.DisplacementValueOf(activeIntents, sourceArmy.Id) : 0f;
                // A card step is valued ONLY by the shared card scorer (cardScore). The TaskScore
                // below is the world task of walking an existing hero: its compatibility baseline
                // is the infrastructure value, plus (built facility only, 2026-11-20) the first
                // output the staffed facility yields, valued exactly as its READY stage would.
                // nonCombatFacilityValue is a CARD-scale anchor; this slot is TaskScore, so it is
                // read through the one currency conversion (the prices below are already TaskScore).
                // 2026-11-19 (owner, audit K1) — the slot keeps its shared ceiling
                // (taskScoreStrategicRelevanceMax): the converted anchor (7.3) used to exceed it.
                // 2026-11-20 (owner, match Halden vs Orlan R2b: "production must not idle") — a
                // hero walking to an ALREADY BUILT facility completes it: the walk also carries
                // what the staffed facility then produces first (StaffedFacilityOutput — the READY
                // stage's own valuation of its best offering with THIS hero as operator), in the
                // READY task's own slot (ForceAmplification). The capped infrastructure anchor
                // alone (6) lost to any multi-turn walk: Halden's Citadel Factory idled T19-T35.
                // A facility still to be built keeps the anchor only (its output is not yet real).
                float staffedOutput = !describeOnly && hero != null && facilityReady
                    && kind == DevelopmentPreparationKind.Operator
                    ? StaffedFacilityOutput(mode, hex, hero, snap, inv, occupied, player, root, hand, ctx) : 0f;
                var score = new TaskScore(strategicRelevance: TaskScoreEvaluator.StrategicRelevance(
                        ActionPrice.CardScoreToTaskScore(AiConfigV2.nonCombatFacilityValue)
                        * (generated != null ? Mathf.Clamp01(generated.SuccessChance) : 1f)
                        / AiConfigV2.taskScoreStrategicRelevanceMax),
                    forceAmplification: TaskScoreEvaluator.ForceAmplification(staffedOutput),
                    cardPrice: TaskScoreEvaluator.Price(delivery.ActionAp + delivery.ActivationNow),
                    delivery: TaskScoreEvaluator.Price(ActionPrice.RecurringAp(
                        delivery.RecurringActivationAp, delivery.EtaTurns)),
                    moverOpportunityCost: TaskScoreEvaluator.MoverOpportunityCost(displaced));
                if (cardScore.HasValue)
                    score = default;
                var op = new DevelopmentOpportunity
                {
                    Mode = mode, FacilityHex = hex, PreparationKind = kind,
                    StageResourceCost = cost, WorldTaskScore = score,
                    PreparationCapacityTier = kind == DevelopmentPreparationKind.CapacityUnlock ? capacityTier : null,
                    PreparationExpectedLevel = kind == DevelopmentPreparationKind.CapacityUnlock
                        ? OwnWorld.Of(player).BuildingAt(hex)?.Level ?? 0 : 0,
                    PreparationFacilityCard = kind == DevelopmentPreparationKind.Operator ? null : card,
                    PreparationOperatorCard = kind == DevelopmentPreparationKind.Operator ? card : null,
                    PreparationOperatorGeneration = generated, PreparationExistingHero = hero,
                    PreparationSourceArmyId = sourceArmy?.Id, PreparationTravelCost = travel,
                    PreparationCardScore = cardScore,
                    Explain = $"{mode} @({hex.Q},{hex.R}) prepare {kind} "
                        + $"facility={(facilityReady ? 1 : 0)} operator={(actor != null ? 1 : 0)} "
                        + $"stageCost={cost} "
                        + (cardScore.HasValue ? $"card={cardScore.Value:0.##}" : $"task={score.Value:0.##}"),
                };
                // CapacityUnlock pays only the tier; its witness card is not played by this step.
                int stageAp = kind == DevelopmentPreparationKind.CapacityUnlock ? capacityTier?.apCost ?? 0
                    : kind == DevelopmentPreparationKind.Operator && card != null && operatorPlacement.HasValue
                        ? operatorPlacement.Value.Bind(card).TotalApCost
                    : card?.EffectivePlayApCost ?? (generated == null ? 0
                        : ResearchProductionSystem.AttemptApCost(generated.ChallengeCard));
                if (cardScore.HasValue)
                {
                    // Already net of the one canonical price: the number the Phase A arbiter ranks.
                    op.PreparationRank = cardScore.Value;
                    if (!describeOnly && cardScore.Value <= AiConfigV2.allocatorSliceEpsilon)
                    { rejection = "current_stage_not_worth_playing"; return; }
                }
                else
                {
                    // Only the walk of an existing hero lands here: it plays no card and pays no
                    // resources, so its whole price is already in `score` (activation, recurring AP,
                    // displaced task). The site's CapacityUnlock is a separate step with its own
                    // price, so it is charged to the rank and the admission net only — never to the
                    // proposal's TaskScore, or the allocator would pay it twice. The net is read in
                    // card units (ActionPrice's own conversion) only so peer steps can be ordered.
                    float taskNet = score.Value - ActionPrice.CardScoreToTaskScore(prerequisite);
                    op.PreparationRank = ActionPrice.ToCardScore(ActionPrice.FromTaskScore(taskNet));
                    string walkFacts = hero == null ? string.Empty
                        : $"hero={GenerationSource.StableHeroKey(hero)} from=#{sourceArmy?.Id} route={travel} "
                          + $"benefit={score.StrategicRelevance:0.##} output={score.ForceAmplification:0.##} "
                          + $"apNow={delivery.ActionAp + delivery.ActivationNow:0.##} "
                          + $"recurring={delivery.RecurringActivationAp:0.##}x{delivery.EtaTurns} "
                          + $"displaced={displaced:0.##} unlock={ActionPrice.CardScoreToTaskScore(prerequisite):0.##} "
                          + $"net={taskNet:0.##}";
                    if (!describeOnly && taskNet <= AiConfigV2.allocatorSliceEpsilon)
                    { rejection = "current_stage_opportunity_cost(" + walkFacts + ")"; return; }
                    if (!describeOnly && hero != null)
                        AiDebugLog.WriteDeduped($"dev-delivery:{mode}:{hex.Q},{hex.R}",
                            $"[AI][V2][Dev] delivery {mode} @({hex.Q},{hex.R}) {walkFacts}");
                }
                forecasts.Add(op);
                if (!describeOnly)
                {
                    List<ResourceType> closed = DevelopmentInvestmentGate.ClosedResources(
                        player, snap.TurnNumber, cost);
                    if (closed.Count > 0)
                    { rejection = $"window_closed({ResourceList(closed)})"; return; }
                    if (!TradeFunding.CanFund(player, root, ctx, cost))
                    { rejection = "current_stage_resources_unavailable"; return; }
                    if (hero == null && StrategicSpendability.SpendableAp(player, root, ctx)
                            + AiConfigV2.allocatorSliceEpsilon < stageAp)
                    { rejection = "current_stage_ap_unavailable"; return; }
                }
                result.Add(op);
                admitted++;
            }
            if (!facilityReady && facility != null)
            {
                if (capacityTier != null)
                    Add(DevelopmentPreparationKind.CapacityUnlock, capacityTier.cost,
                        facility, null, null, null, 0, facilityScore);
                else
                    Add(DevelopmentPreparationKind.Facility, facility.EffectivePlayResourceCost,
                        facility, null, null, null, 0, facilityScore);
            }
            if (actor == null && !operatorInTransit)
            {
                if (operatorCard != null)
                    Add(DevelopmentPreparationKind.Operator, operatorCard.EffectivePlayResourceCost,
                        operatorCard, null, null, null, 0, operatorScore);
                else if (remote != null)
                    Add(DevelopmentPreparationKind.Operator, null, null, null, remote, remoteArmy, remoteTravel);
                else if (generatedOperator != null)
                    Add(DevelopmentPreparationKind.Operator, generatedOperator.GenerationResourceCost,
                        null, generatedOperator, null, null, 0, generatedScore);
            }
            return $"components={candidates} admitted={admitted}"
                + (admitted == 0 ? $" reason={rejection}" : "");
        }

        // THE live confirmation of an admitted CapacityUnlock plan, shared by Phase A and Phase B: everything
        // the admission assumed is re-derived from the live world immediately before payment. A mismatch is
        // a stale plan (nothing is re-targeted at another base, tier or card). The structural witnesses
        // (operator path, catalog, no facility of the mode elsewhere) are re-read from PreparationFacts,
        // the one owner of that rule.
        internal static bool ConfirmCapacityUnlock(DevelopmentOpportunity plan, WorldSnapshot snap,
            PlayerSetupData player, PlayerRoot root, AiHandData hand, AiTurnContext ctx,
            IReadOnlyList<MissionIntent> activeIntents, out BuildingData building, out BaseUpgradeTier tier)
        {
            building = null;
            tier = null;
            if (plan?.PreparationKind != DevelopmentPreparationKind.CapacityUnlock
                || plan.PreparationCapacityTier == null || plan.PreparationFacilityCard == null
                || hand?.Hand == null || !hand.Hand.Contains(plan.PreparationFacilityCard))
                return false;
            HexCoord hex = plan.FacilityHex;
            ResearchProductionMode mode = plan.Mode;
            BuildingData b = OwnWorld.Of(player).BuildingAt(hex);
            if (b == null || b.Owner != player || !b.IsBase || !b.HasTieredUnlock
                || Game.Combat.BattleInitiator.FindEnemyAt(hex, player) != null
                || b.FindFirstAvailableFacilitySlot() >= 0          // a slot is already open: nothing to buy
                || b.Level != plan.PreparationExpectedLevel)
                return false;
            BaseUpgradeTier next = StrategicMaintenancePolicy.CapacityUnlockTierAt(b, ctx);
            if (!ReferenceEquals(next, plan.PreparationCapacityTier))
                return false;
            CardDefinition witness = plan.PreparationFacilityCard.Definition;
            if (witness?.cardType != CardType.Facility
                || witness.grantedAbilities?.Contains(ResearchProductionSystem.FacilityAbility(mode)) != true)
                return false;
            if (!DevelopmentInvestmentGate.IsOpenFor(player, ctx.TurnNumber, next.cost))
                return false;
            bool stillStructural = PreparationFacts(snap, player, root, hand, ctx, activeIntents)
                .Any(f => f.PreparationKind == DevelopmentPreparationKind.CapacityUnlock
                    && f.Mode == mode && f.FacilityHex.Equals(hex)
                    && ReferenceEquals(f.PreparationFacilityCard, plan.PreparationFacilityCard)
                    && ReferenceEquals(f.PreparationCapacityTier, next));
            if (!stillStructural)
                return false;
            building = b;
            tier = next;
            return true;
        }

        // Structural facts for desire, using the SAME prerequisite enumeration as execution.
        // No resource-window or today's affordability veto; no output/recipient pricing.
        internal static List<DevelopmentOpportunity> PreparationFacts(WorldSnapshot snap,
            PlayerSetupData player, PlayerRoot root, AiHandData hand, AiTurnContext ctx,
            IReadOnlyList<MissionIntent> activeIntents)
        {
            var result = new List<DevelopmentOpportunity>();
            if (snap?.Self?.BaseHexes == null || snap.Development == null || hand?.Hand == null
                || player == null || root == null || ctx?.ResearchProductionCatalog == null)
                return result;
            var forecasts = new List<DevelopmentOpportunity>();
            ActorCommitments occupied = ActorCommitments.FromIntents(activeIntents, snap, null);
            List<GenerationStep> sources = null;
            foreach (ResearchProductionMode mode in AiArmyRoles.DevelopmentModes)
            foreach (HexCoord hex in snap.Self.BaseHexes.OrderBy(h => h.Q).ThenBy(h => h.R))
            {
                BuildingData b = OwnWorld.Of(player).BuildingAt(hex);
                if (b == null || b.Owner != player) continue;
                bool ready = b.HasFacilityWithAbility(ResearchProductionSystem.FacilityAbility(mode));
                UnitData actor = ResearchProductionSystem.FindActor(player, hex, mode);
                if (ready && actor != null) continue;
                AddPreparation(result, forecasts, mode, hex, ready, actor, snap, null, occupied,
                    player, root, hand, ctx, activeIntents, ref sources, describeOnly: true);
            }
            return result;
        }

        internal static float StepResourceHeadroom(ResourceBundle surplus, ResourceCost cost)
        {
            float headroom = 1f;
            foreach (ResourceType t in ResourceBundle.All)
                if ((cost?.Get(t) ?? 0) > 0) headroom = Mathf.Min(headroom, surplus.Get(t));
            return Mathf.Clamp01(headroom);
        }

        // A prepared operator can stand on its own base before a facility exists. This is NOT
        // permission to generate: ResearchProductionSystem keeps the staffed-source contract.
        internal static bool IsPreparationSite(Game.Players.PlayerSetupData player, HexCoord hex,
            ResearchProductionMode? mode = null, AiHandData hand = null, AiTurnContext ctx = null)
        {
            BuildingData b = OwnWorld.Of(player).BuildingAt(hex);
            if (b == null || b.Owner != player || !b.IsBase)
                return false;
            if (!mode.HasValue || ctx == null)
                return true;
            hand ??= AiHandRegistry.Peek(player);
            if (hand?.Hand == null)
                return false;
            bool ready = b.HasFacilityWithAbility(ResearchProductionSystem.FacilityAbility(mode.Value));
            bool exists = OwnWorld.Of(player).Buildings.Any(site => site.HasFacilityWithAbility(
                ResearchProductionSystem.FacilityAbility(mode.Value)));
            // Durable delivery reuses the same structural verdict as fresh PREPARE. Contest is
            // a transient wait, not loss of purpose; live execution keeps its separate enemy gate.
            return StructuralPreparationBlock(mode.Value, hex, ready, exists, hand.RemainingDeck,
                player, hand, ctx, out _, out _, ignoreSiteContest: true) == null;
        }

        internal static bool OperatorPreparedAt(PlayerSetupData player, UnitData hero, HexCoord hex,
            ResearchProductionMode mode) => IsPreparationSite(player, hex)
                && hero != null && hero.Owner == player && hero.IsHero && !hero.IsPrisoner
                && hero.HasAbility(ResearchProductionSystem.RoleAbility(mode))
                && OwnWorld.Of(player).ArmiesAt(hex).Any(a => !a.IsPrison
                    && a.Members.Contains(hero));

        // Development's ONE world-task score assembly point. Every argument is a raw fact;
        // conversion to score units happens here through TaskScoreEvaluator. Execution slots
        // describe only the world task's own actor — the existing operator hero's walk
        // (CreateArmy AP when it leaves a garrison, activation now, recurring AP) and the task it
        // abandons. Card plays are priced by the chains that play them.
        private static TaskScore BuildDevelopmentScore(float needWeightedBodies,
            float operatorActionAp = 0f, float activationApNow = 0f,
            float recurringActivationAp = 0f, int etaTurns = 0, float displacedTaskValue = 0f) =>
            new TaskScore(
                forceAmplification: TaskScoreEvaluator.ForceAmplification(needWeightedBodies),
                cardPrice: TaskScoreEvaluator.Price(operatorActionAp + activationApNow),
                delivery: TaskScoreEvaluator.Price(
                    ActionPrice.RecurringAp(recurringActivationAp, etaTurns)),
                moverOpportunityCost: TaskScoreEvaluator.MoverOpportunityCost(displacedTaskValue));

        // A minted Unit/Hero/Aviation's force in combat-body units (its printed line).
        private static float ForceBodies(CardDefinition card) =>
            card == null ? 0f
                : Mathf.Max(0f, AiPower.EffectiveLine(card).BasePower)
                    / Mathf.Max(1f, AiConfigV2.combatPowerPerBodyEstimate);

        // 2026-11-20 — the first facility-hex placement (PlacementSelector.FacilityOperatorPlacements:
        // garrison, else a hero-only bench) the authoritative preflight accepts for `card`; null
        // when the card can stand nowhere on the hex now. Shared by the preparation facts and the
        // operator fulfillment (InfrastructureFulfillment.BuildDevelopmentOperatorCandidate).
        internal static PlacementOption? FirstOperatorPlacement(PlayerSetupData player, PlayerRoot root,
            AiHandData hand, AiTurnContext ctx, HexCoord hex, CardData card, ActorCommitments commitments)
        {
            foreach (PlacementOption option in PlacementSelector.FacilityOperatorPlacements(
                         player, hex, card?.Definition, commitments))
                if (CardPlayExecutor.Preflight(player, root, hand, ctx, option.Bind(card), out _,
                        resourceForecast: true))
                    return option;
            return null;
        }

        // A field operator moves with its whole army; a garrison hero (or a second hero of a led
        // field army) is extracted alone.
        // Null is the selected hand/local/generated operator, with no delivery investment.
        internal static (float ActionAp, float ActivationNow, float RecurringActivationAp, int EtaTurns)
            OperatorDeliveryFacts(ArmyData army, UnitData hero, int route)
        {
            if (army == null || hero == null) return default;
            bool alone = army.IsGarrison || AiArmyRoles.IsDetachedFieldDelivery(army, hero);
            int activation = alone ? hero.ActivationApCost : army.ActivationApCost;
            int movement = alone ? hero.MoveMax : army.MaxMovement;
            return (alone ? ArmyActions.CreateArmyApCost : 0f,
                army.HasActivatedThisTurn ? 0f : activation, activation,
                Mathf.Max(1, Mathf.CeilToInt(route / (float)Mathf.Max(1, movement))));
        }

        private static string ResourceList(IEnumerable<ResourceType> types) =>
            string.Concat(ResourceBundle.All.Where(types.Contains)
                .Select(DevelopmentInvestmentGate.Abbrev));

        // 2026-11-20 (owner, R2b) — what staffing a BUILT facility with `hero` yields first: the
        // best offering of the mode's catalog with this hero as the operator, valued exactly as
        // AddReady values a staffed facility's offering (the argument it passes to
        // BuildDevelopmentScore): a deployable by its success x justified force need x bodies when
        // its investment EV clears the margin, an equipment by success x its best recipient's
        // upgrade value. Preview steps only (never executable, no retry key); 0 when nothing
        // would be produced. One cycle, not a horizon: later cycles are the READY stage's own.
        private static float StaffedFacilityOutput(ResearchProductionMode mode, HexCoord hex, UnitData hero,
            WorldSnapshot snap, CapabilityInventory inv, ActorCommitments occupied, PlayerSetupData player,
            PlayerRoot root, AiHandData hand, AiTurnContext ctx)
        {
            if (hero == null || ctx?.ResearchProductionCatalog == null || snap == null)
                return 0f;
            using var __scope = new Game.Core.ProfileScope("AI/Dev.StaffedFacilityOutput");
            float best = 0f;
            foreach (CardDefinition blueprint in ResearchProductionSystem
                         .OfferedCards(ctx.ResearchProductionCatalog, mode, player)
                         .Where(c => c != null && !string.IsNullOrWhiteSpace(c.authoredKey)))
            {
                CardDefinition output = ctx.ResearchProductionCatalog.ResolveResult(blueprint);
                if (output == null || string.IsNullOrWhiteSpace(output.authoredKey))
                    continue;
                float chance = ResearchProductionSystem.EstimateSuccessChance(hero, blueprint);
                var preview = new GenerationStep
                {
                    Mode = mode, FacilityHex = hex, Hero = hero, CardDef = output, BlueprintDef = blueprint,
                    SuccessChance = chance, ProducesEquipment = output.cardType == CardType.Equipment,
                    UseKey = "staffing-preview", CardKey = "staffing-preview:" + blueprint.authoredKey,
                };
                float value;
                if (!preview.ProducesEquipment)
                {
                    DevelopmentOpportunity future = PrepareDeployable(output, mode, hex, hero, 1f,
                        snap, inv, occupied, player, root, hand, ctx, preview);
                    if (future == null || future.Ev <= AiConfigV2.devEvMargin)
                        continue;
                    value = future.SuccessChance * ForceNeedModel.JustifiedForceNeed(snap).Total
                        * ForceBodies(output);
                }
                else
                {
                    DevelopmentOpportunity equipment = BestEquipmentOpportunity(mode, hex, output, chance,
                        preview, snap, inv, player, root, hand, out _);
                    if (equipment == null)
                        continue;
                    value = equipment.SuccessChance * EquipmentUpgradeValuation.EquipmentUpgradeValue(equipment);
                }
                best = Mathf.Max(best, value);
            }
            return best;
        }

        // Non-equipment outputs already have ONE canonical materialization/scoring path. Use a
        // projected plan to value the future investment; never an executable source.
        private static DevelopmentOpportunity PrepareDeployable(CardDefinition card,
            ResearchProductionMode mode, HexCoord hex, UnitData projectedActor, float operatorChance,
            WorldSnapshot snap, CapabilityInventory inv,
            ActorCommitments occupied, PlayerSetupData player, PlayerRoot root, AiHandData hand,
            AiTurnContext ctx, GenerationStep source = null)
        {
            // GenerationSource will not mint cards lacking an authored retry key.
            if (string.IsNullOrWhiteSpace(card.authoredKey))
                return null;
            // Aviation is owned by the generated non-combat lane and needs real airfield
            // capacity; never pretend it is a ground GenerateDeploy.
            using var __scope = new Game.Core.ProfileScope("AI/Dev.PrepareDeployable");
            float futureValue = card.isAviation
                ? NonCombatCardPlayer.ProjectedAviationInvestmentValue(card, mode, hex,
                    projectedActor, snap, player, root, hand, ctx, source)
                : ProjectedDeployableInvestmentValue(card, mode, hex,
                    projectedActor, snap, player, root, hand, ctx, inv, occupied);
            if (futureValue <= 0f)
                return null;
            return new DevelopmentOpportunity
            {
                Mode = mode, FacilityHex = hex, Card = card, ProducesEquipment = false,
                SuccessChance = source?.SuccessChance ?? ResearchProductionSystem.EstimateSuccessChance(projectedActor, card),
                ExpectedGain = futureValue * operatorChance,
                Ev = futureValue * operatorChance,
                RecipientLabel = (card.isAviation ? "aviation:" : "deployable:") + card.displayName,
            };
        }

        // The operator-generation witness is a *real* existing source; its exact identity
        // must remain stable through the stage transition. No hypothetical source or retry key.
        internal static bool IsGeneratedOperatorCandidate(GenerationStep g,
            ResearchProductionMode targetMode) => g?.CardDef?.cardType == CardType.Hero
            && !g.CardDef.isAviation && g.SuccessChance > 0f
            && !string.IsNullOrWhiteSpace(g.CardDef.authoredKey)
            && MaterializationChainMatching.EffectiveAbilities(g.CardDef, null)
                .Contains(ResearchProductionSystem.RoleAbility(targetMode));

        // Objectives only projects a prospective deployment. The future source becomes real
        // exclusively after Building/Actor delivery; GenerationSource and MaterializationFeasibility
        // retain all actual Challenge, placement and reservation gates. One canonical card scorer,
        // one cost model, and no synthetic Production-only Unit/Hero strength formula.
        internal static float ProjectedDeployableInvestmentValue(CardDefinition card,
            ResearchProductionMode mode, HexCoord facilityHex, UnitData operatorHero,
            WorldSnapshot snap, PlayerSetupData player, PlayerRoot root, AiHandData hand,
            AiTurnContext ctx, CapabilityInventory inv, ActorCommitments commitments)
        {
            if (card == null || operatorHero == null || snap?.Self == null || player == null
                || root == null || hand == null || ctx == null || card.isAviation
                || string.IsNullOrWhiteSpace(card.authoredKey)
                || (card.cardType != CardType.Unit && card.cardType != CardType.Hero))
                return float.NegativeInfinity;
            IReadOnlyList<string> abilities = MaterializationChainMatching.EffectiveAbilities(card, null);
            // Exactly the same scout-portfolio rule as Phase B (MaterializationChainEnumerator).
            bool scoutsFull = AbilityParams.AbilitiesHaveAnyRecce(abilities)
                && ReconConcurrencyPolicy.SurplusScoutPortfolioFull(player, snap,
                    ReconObjectiveEvaluator.FrameOrEnumerate(snap));
            bool soloOnly = card.cardType == CardType.Unit
                && AbilityParams.AbilitiesHaveAnyRecce(abilities) && !scoutsFull;
            List<PlacementOption> options = PlacementSelector.BuildOptions(
                snap, player, card, commitments, soloOnly, phaseBSurplus: true);
            if (options.Count == 0)
                return float.NegativeInfinity;
            var projectedGeneration = new GenerationStep
            {
                Mode = mode, FacilityHex = facilityHex, Hero = operatorHero, CardDef = card,
                ProducesEquipment = false,
                SuccessChance = ResearchProductionSystem.EstimateSuccessChance(operatorHero, card),
                UseKey = "investment-preview", CardKey = "investment-preview:" + card.authoredKey,
            };
            float best = float.NegativeInfinity;
            ResourceBundle available = TurnResourceBook.FreeResources(player, root, ctx);
            System.Func<ResourceType, float> spendable = available.Get;
            foreach (PlacementOption option in options)
            {
                // Exactly the same solo-Recce vs Hero vs combat classification as Phase B.
                CapabilityKind capability = MaterializationChainEnumerator.SurplusCapability(
                    card, abilities, option, scoutsFull);
                bool recce = capability == CapabilityKind.ScoutCapability
                    && AbilityParams.AbilitiesHaveAnyRecce(abilities);
                MaterializationPlan plan = MaterializationPlanFactory.MakeGeneratedPlan(
                    MaterializationChainKind.GenerateDeploy, null, projectedGeneration,
                    baseInHand: null, baseIdx: -1, generatedIsEquipment: false,
                    opt: option, projected: abilities);
                plan.FinalCapability = capability;
                // This includes actual mint/deploy AP and H/E/M/T costs, Challenge chance,
                // card effects, alternative role and hold. Prerequisite actions are sunk here.
                StrategicCardUseCandidate score = StrategicCardEvaluator.ScoreSurplus(
                    plan, inv, recce, card.cardType == CardType.Hero, hand, abilities, snap,
                    spendableResource: spendable,
                    player: player);
                best = Mathf.Max(best, score.NetScore);
            }
            return best;
        }

        // The best legal recipient (hand card or deployed unit) for this Equipment output, by
        // EquipmentUpgradeValuation.EquipmentUpgradeValue. null when no recipient gains anything.
        private static DevelopmentOpportunity BestEquipmentOpportunity(ResearchProductionMode mode,
            HexCoord facilityHex, CardDefinition equipment, float successChance,
            GenerationStep generation, WorldSnapshot snap, CapabilityInventory inv,
            PlayerSetupData player, PlayerRoot root, AiHandData hand, out string diag)
        {
            List<DevelopmentOpportunity> recipients = EquipmentOpportunities(mode, facilityHex,
                equipment, successChance, generation, snap, inv, player, root, hand, out diag, futureAttachment: true);
            DevelopmentOpportunity best = recipients
                .OrderByDescending(o => EquipmentUpgradeValuation.EquipmentUpgradeValue(o))
                .ThenBy(o => RecipientKey(o), System.StringComparer.Ordinal).FirstOrDefault();
            // The repeated-cost witness counts distinct legal, useful recipient slots, rather
            // than the coarse radar target count or every card in the catalog.
            if (best != null) best.ForecastUses = recipients.Count;
            return best;
        }

        // One settled Enumerate evaluates the same (equipment, recipient) pair for every mode and
        // site, and the verdict depends on neither: legality, signed delta, purpose label and the
        // pending-hand check read only the snapshot, the inventory, the hand and the registries,
        // none of which Enumerate mutates. Memoised inside Enumerate, the warm-up and Phase A's
        // re-enumeration (SettledEquipmentOpportunities); hand attachment caches nothing.
        private readonly struct RecipientVerdict
        {
            public readonly bool Legal;
            public readonly string Why;
            public readonly EquipmentUpgradeValuation.EquipmentDelta Gain;
            public readonly string Purpose;
            public readonly bool NoNeed;
            public readonly bool PendingCovers;
            public RecipientVerdict(bool legal, string why, EquipmentUpgradeValuation.EquipmentDelta gain,
                string purpose, bool noNeed, bool pendingCovers)
            { Legal = legal; Why = why; Gain = gain; Purpose = purpose; NoNeed = noNeed; PendingCovers = pendingCovers; }
        }

        internal static void ClearRecipientEvaluationCache()
        {
            RecipientEvaluationMemo.Clear();
            EquipmentDeltaCache.Clear();
        }

        // The keyed verdict store's scope facts for EquipmentDeltaCache, or null.
        internal static EquipmentDeltaCache.ScopeKeys CurrentDeltaScope =>
            RecipientEvaluationMemo.CurrentStore?.DeltaScope;

        // Operator forecast reuse inside the current verdict store (see VerdictStore.OperatorForecasts).
        internal static bool TryGetOperatorForecast(WorldSnapshot snap, CapabilityInventory inv,
            UnitData hero, int fateBefore, int fateAfter, int? projectedFateMax,
            out IReadOnlyList<(float Utility, float CostIfSuccess, float PBefore, float PAfter)> outputs)
        {
            outputs = null;
            var store = RecipientEvaluationMemo.CurrentStore;
            return store != null && hero != null
                && store.OperatorForecasts.TryGetValue((snap, inv, hero, fateBefore, fateAfter, projectedFateMax),
                    out outputs);
        }

        internal static void StoreOperatorForecast(WorldSnapshot snap, CapabilityInventory inv,
            UnitData hero, int fateBefore, int fateAfter, int? projectedFateMax,
            IReadOnlyList<(float Utility, float CostIfSuccess, float PBefore, float PAfter)> outputs)
        {
            var store = RecipientEvaluationMemo.CurrentStore;
            if (store != null && hero != null)
                store.OperatorForecasts[(snap, inv, hero, fateBefore, fateAfter, projectedFateMax)] = outputs;
        }

        internal static bool TryGetAviationOutput(WorldSnapshot snap, GenerationStep source, out float value)
        {
            value = 0f;
            var store = RecipientEvaluationMemo.CurrentStore;
            return store != null && source != null && store.AviationOutputs.TryGetValue((snap, source), out value);
        }

        internal static void StoreAviationOutput(WorldSnapshot snap, GenerationStep source, float value)
        {
            var store = RecipientEvaluationMemo.CurrentStore;
            if (store != null && source != null) store.AviationOutputs[(snap, source)] = value;
        }

        private sealed class RecipientEvaluationMemo : System.IDisposable
        {
            [System.ThreadStatic] private static RecipientEvaluationMemo s_current;
            private readonly RecipientEvaluationMemo _outer;
            private readonly Dictionary<(CardDefinition, object, bool), RecipientVerdict> _verdicts;
            // Pending-hand coverage depends only on the recipient and the slot being produced
            // (snapshot, inventory and hand are fixed for one Enumerate); negatives are cached too.
            private readonly Dictionary<(object, object), bool> _pending;
            // Nested operator (Fate) look-ahead verdicts of a HERO unit: computed with recursive
            // genomes suppressed, so they never mix with the ordinary ones. Every other recipient
            // reads no forecast state (OperatorOutputForecast needs a hero unit, and the snapshot
            // hand is the same live AiHandData list), so its verdict is shared by both modes.
            // The store key carries every forecast input (OperatorForecastFacts).
            private readonly Dictionary<(CardDefinition, object, bool), RecipientVerdict> _forecastVerdicts;
            private readonly Dictionary<(object, object), bool> _forecastPending;
            private readonly VerdictStore _store;

            // The verdicts outlive one Enumerate: one store per player, kept while the key of
            // everything a verdict reads (DevelopmentAdmission.RecipientVerdictKey) is unchanged
            // and replaced as soon as it differs. Recipients are live object identities, which the
            // key pins (runtime ids, armies, hand), so a replaced store is never consulted again.
            internal sealed class VerdictStore
            {
                internal string Key;
                // Scope facts of a keyed store for EquipmentDeltaCache (null for a call-local store).
                internal EquipmentDeltaCache.ScopeKeys DeltaScope;
                internal readonly Dictionary<(CardDefinition, object, bool), RecipientVerdict> Verdicts = new();
                internal readonly Dictionary<(object, object), bool> Pending = new();
                internal readonly Dictionary<(CardDefinition, object, bool), RecipientVerdict> ForecastVerdicts = new();
                internal readonly Dictionary<(object, object), bool> ForecastPending = new();
                // A hero's operator output forecast (EquipmentUpgradeValuation.OperatorOutputForecast)
                // for one Fate change, and an aviation output's value per generation source: both
                // read only what the key pins (OperatorForecastFacts, recipients, live, Facts), and
                // many equipment verdicts of one store ask the same ones (2026-11-15 late game:
                // 704 forecasts of ~10 ms in one turn). The snapshot and inventory instances are
                // part of the forecast key, so a call made with other inputs inside this memo
                // scope never reads another call's result.
                internal readonly Dictionary<(WorldSnapshot, CapabilityInventory, UnitData, int, int, int?),
                    IReadOnlyList<(float Utility, float CostIfSuccess, float PBefore, float PAfter)>> OperatorForecasts = new();
                internal readonly Dictionary<(WorldSnapshot, GenerationStep), float> AviationOutputs = new();
            }

            private static readonly Dictionary<PlayerSetupData, VerdictStore> s_stores = new();

            internal static void Clear()
            {
                s_stores.Clear();
                s_current = null;
            }

            internal static VerdictStore StoreFor(PlayerSetupData player, string key)
            {
                if (player == null)
                    return new VerdictStore { Key = key };
                if (!s_stores.TryGetValue(player, out VerdictStore store) || !string.Equals(store.Key, key, System.StringComparison.Ordinal))
                    s_stores[player] = store = new VerdictStore { Key = key };
                return store;
            }

            // The keyed store of `key` with its EquipmentDeltaCache scope facts, priced against
            // `snap`. The core key reads a subset of what the verdict key reads (plus weather,
            // fixed within a turn), so it is computed once per store.
            internal static VerdictStore StoreWithDeltaScope(PlayerSetupData player, string key,
                WorldSnapshot snap, AiHandData hand)
            {
                VerdictStore store = StoreFor(player, key);
                if (player == null || snap == null)
                    return store;
                if (store.DeltaScope == null)
                    store.DeltaScope = new EquipmentDeltaCache.ScopeKeys
                    {
                        Player = player, FullKey = store.Key,
                        CoreKey = EquipmentDeltaCache.InternCore(player, snap.TurnNumber,
                            DevelopmentAdmission.RecipientDeltaCoreKey(snap, player, hand)),
                    };
                store.DeltaScope.Snap = snap;
                return store;
            }


            public RecipientEvaluationMemo(VerdictStore store)
            {
                _verdicts = store.Verdicts;
                _pending = store.Pending;
                _forecastVerdicts = store.ForecastVerdicts;
                _forecastPending = store.ForecastPending;
                _store = store;
                _outer = s_current;
                s_current = this;
            }
            public void Dispose() => s_current = _outer;

            private static bool ForecastScoped(object recipient) =>
                EquipmentUpgradeValuation.IsOperatorForecast && recipient is UnitData { IsHero: true };
            private Dictionary<(CardDefinition, object, bool), RecipientVerdict> Verdicts(object recipient) =>
                ForecastScoped(recipient) ? _forecastVerdicts : _verdicts;
            private Dictionary<(object, object), bool> Pending(object recipient) =>
                ForecastScoped(recipient) ? _forecastPending : _pending;

            public static bool TryGet(CardDefinition equipment, object recipient, bool future,
                out RecipientVerdict verdict)
            {
                verdict = default;
                return s_current != null
                    && s_current.Verdicts(recipient).TryGetValue((equipment, recipient, future), out verdict);
            }

            public static void Store(CardDefinition equipment, object recipient, bool future,
                RecipientVerdict verdict)
            {
                if (s_current != null) s_current.Verdicts(recipient)[(equipment, recipient, future)] = verdict;
            }

            public static bool TryGetPending(object recipient, object slot, out bool covers)
            {
                covers = false;
                return s_current != null && s_current.Pending(recipient).TryGetValue((recipient, slot), out covers);
            }

            public static void StorePending(object recipient, object slot, bool covers)
            {
                if (s_current != null) s_current.Pending(recipient)[(recipient, slot)] = covers;
            }

            // The current store, or null outside any memo scope (then nothing is reused).
            internal static VerdictStore CurrentStore => s_current?._store;
        }

        // Keep recipient alternatives until the shared portfolio has checked competing chains.
        // Re-enumeration also refreshes slot legality, signed deltas and matchup after each action.
        internal static List<DevelopmentOpportunity> EquipmentOpportunities(ResearchProductionMode mode,
            HexCoord facilityHex, CardDefinition equipment, float successChance,
            GenerationStep generation, WorldSnapshot snap, CapabilityInventory inv,
            PlayerSetupData player, PlayerRoot root, AiHandData hand, out string diag,
            CardData attachmentCard = null, bool futureAttachment = false,
            IReadOnlyList<CardData> forecastHand = null, bool ignoreApForMeasurement = false)
        {
            var result = new List<DevelopmentOpportunity>();
            IReadOnlyList<CardData> cardsInHand = hand?.Hand;
            cardsInHand = cardsInHand ?? forecastHand ?? System.Array.Empty<CardData>();
            diag = "no equipment grant on the card";
            if (equipment?.equipment == null)
                return result;
            // Standalone hand cards retain their actual paid/unpaid cost. Only a future
            // generated output uses the minted activation-cost preview.
            CardData generatedPreview = attachmentCard ?? ResearchProductionSystem.MintCard(equipment);

            int handChecked = 0, mapChecked = 0, noNeed = 0;
            var inAdvance = new HashSet<DevelopmentOpportunity>();
            string lastReject = null;
            RecipientVerdict? lastNoNeed = null;
            float powerUnit = AiConfigV2.combatPowerPerBodyEstimate;
            // Memoised only for the standard (no explicit attachment card) call.
            // Nested Fate look-ahead suppresses recursive genomes: its verdicts live in the
            // memo's separate forecast dictionaries, never in the ordinary recipient cache.
            bool memoised = attachmentCard == null && !ignoreApForMeasurement;

            // Production context of a real generation source (READY, and its materialization
            // re-enumeration), applied BEFORE the gain is priced so the task score, the card EV and
            // the plan Phase A rebuilds all see one value: a card made lately is damped (diversity).
            // The deck-size "supply" multiplier is gone: it never belonged to the item's own utility.
            // Previews (no source) and hand cards keep their own rules.
            float productionScale = 1f;
            string productionNote = string.Empty;
            if (generation != null)
                productionScale = DevelopmentDiversity.RepeatFactor(player, snap?.TurnNumber ?? 0,
                    equipment, out productionNote);

            RecipientVerdict Evaluate(object recipient, CardData card, UnitData unit) =>
                EvaluateRecipient(equipment, recipient, card, unit, memoised, futureAttachment,
                    ignoreApForMeasurement, generatedPreview, root, snap, inv, cardsInHand);

            void Consider(RecipientVerdict v, DevRecipientKind kind, CardData card, UnitData unit,
                int? armyId, string label)
            {
                // The explanation is formatted only for an accepted opportunity and for the
                // no-need reject kept in the empty-result diagnostic.
                if (v.NoNeed) { noNeed++; lastReject = null; lastNoNeed = v; return; }
                if (v.PendingCovers) { lastReject = "use_pending_equipment_first"; lastNoNeed = null; return; }
                string explain = "purpose=" + v.Purpose + " slot=" + equipment.attachmentSlot + " "
                    + v.Gain.Detail;
                var opportunity = new DevelopmentOpportunity
                {
                    Mode = mode, FacilityHex = facilityHex, Card = equipment, ProducesEquipment = true,
                    SuccessChance = successChance, Generation = generation,
                    RecipientKind = kind, RecipientCard = card, RecipientUnit = unit,
                    RecipientArmyId = armyId, RecipientLabel = label,
                    ExpectedGain = v.Gain.Total * powerUnit * productionScale,
                    TacticalGain = v.Gain.Tactical * powerUnit * productionScale,
                    Explain = productionNote + explain,
                };
                result.Add(opportunity);
                if (v.Purpose == EquipmentUpgradeValuation.InAdvancePurpose)
                    inAdvance.Add(opportunity);
            }

            // The P6a order below drops every in-advance recipient once a required one is accepted,
            // so the in-advance ones are priced only when no required one is (PricingOrder).
            bool? requiredAccepted = null;
#if UNITY_INCLUDE_TESTS
            // A READY output's own pricing only: no preview, no nested operator look-ahead.
            System.Action<RecipientTrace> trace = generation != null
                && !EquipmentUpgradeValuation.IsOperatorForecast ? RecipientTraceForTest : null;
            bool stopped = false;
#endif
            foreach (var (c, u, army, advance) in PricingOrder(snap, cardsInHand, player))
            {
#if UNITY_INCLUDE_TESTS
                if (stopped)
                {
                    trace?.Invoke(TraceOf(equipment, mode, c, u, advance, false, default, productionScale));
                    continue;
                }
#endif
                // Decided once, on reaching the in-advance group: what the required ones gave.
                if (advance && (requiredAccepted ??= result.Count > 0))
                {
#if UNITY_INCLUDE_TESTS
                    if (trace != null)
                    {
                        stopped = true;
                        trace(TraceOf(equipment, mode, c, u, advance, false, default, productionScale));
                        continue;
                    }
#endif
                    break;
                }
                if (c != null)
                {
                    handChecked++;
                    RecipientVerdict v = Evaluate(c, c, null);
#if UNITY_INCLUDE_TESTS
                    trace?.Invoke(TraceOf(equipment, mode, c, null, advance, true, v, productionScale));
#endif
                    if (!v.Legal)
                    { lastReject = v.Why; lastNoNeed = null; continue; }
                    Consider(v, DevRecipientKind.HandCard, c, null, null, $"hand:{c.Definition.displayName}");
                }
                else
                {
                    mapChecked++;
                    RecipientVerdict v = Evaluate(u, null, u);
#if UNITY_INCLUDE_TESTS
                    trace?.Invoke(TraceOf(equipment, mode, null, u, advance, true, v, productionScale));
#endif
                    if (!v.Legal)
                    { lastReject = v.Why; lastNoNeed = null; continue; }
                    Consider(v, army.IsGarrison ? DevRecipientKind.GarrisonUnit : DevRecipientKind.FieldUnit,
                        null, u, army.Id,
                        $"{(army.IsGarrison ? "garr" : "field")}:{u.Name ?? "unit"}@{army.Hex.Q},{army.Hex.R}");
                }
            }

            // 2026-11-09 (owner, match P6a) — strict recipient order: while an army of an active
            // task (or a threatened garrison, an operator) can use this item, a recipient nothing
            // requires is not offered it. The reserve competition (missile, strike support)
            // applies to what is left (EquipmentUpgradeValuation.PrioritizeRecipient).
            if (inAdvance.Count > 0 && inAdvance.Count < result.Count)
                result.RemoveAll(inAdvance.Contains);
            if (result.Count == 0 && lastNoNeed.HasValue)
                lastReject = "purpose=" + lastNoNeed.Value.Purpose + " slot=" + equipment.attachmentSlot + " "
                    + lastNoNeed.Value.Gain.Detail;
            if (result.Count == 0)
                diag = $"hand {handChecked}, map {mapChecked}, no-need {noNeed}"
                    + (lastReject != null ? $", last reject \"{lastReject}\"" : "");
            return result;
        }

        // The recipients in pricing order: the required ones (any purpose label but in-advance)
        // first, then the in-advance ones; each group in Recipients order. EquipmentOpportunities
        // and the warm-up price an in-advance recipient only while no required one is accepted.
        private static List<(CardData Card, UnitData Unit, ArmyData Army, bool InAdvance)> PricingOrder(
            WorldSnapshot snap, IReadOnlyList<CardData> cardsInHand, PlayerSetupData player)
        {
            var ordered = Recipients(cardsInHand, player).Select(r => (r.Card, r.Unit, r.Army,
                    InAdvance: EquipmentUpgradeValuation.EquipmentPurposeLabel(snap, r.Card, r.Unit)
                        == EquipmentUpgradeValuation.InAdvancePurpose)).ToList();
            return ordered.Where(r => !r.InAdvance).Concat(ordered.Where(r => r.InAdvance)).ToList();
        }

        // A verdict EquipmentOpportunities turns into an opportunity.
        private static bool IsAccepted(RecipientVerdict v) => v.Legal && !v.NoNeed && !v.PendingCovers;

#if UNITY_INCLUDE_TESTS
        // Every recipient verdict of a READY output's EquipmentOpportunities, in pricing order, and
        // the recipients it never priced (the in-advance ones after a required one was accepted).
        // The equipment stand's report; nothing in the game sets it.
        internal readonly struct RecipientTrace
        {
            internal readonly CardDefinition Equipment;
            internal readonly ResearchProductionMode Mode;
            internal readonly CardData Card;
            internal readonly UnitData Unit;
            internal readonly bool InAdvance, Priced, Legal, NoNeed, PendingCovers;
            internal readonly string Why, Purpose;
            internal readonly EquipmentUpgradeValuation.EquipmentDelta Gain;
            internal readonly float ProductionScale;

            internal RecipientTrace(CardDefinition equipment, ResearchProductionMode mode, CardData card,
                UnitData unit, bool inAdvance, bool priced, bool legal, string why,
                EquipmentUpgradeValuation.EquipmentDelta gain, string purpose, bool noNeed, bool pendingCovers,
                float productionScale)
            {
                Equipment = equipment; Mode = mode; Card = card; Unit = unit; InAdvance = inAdvance;
                Priced = priced; Legal = legal; NoNeed = noNeed; PendingCovers = pendingCovers;
                Why = why; Purpose = purpose; Gain = gain; ProductionScale = productionScale;
            }

            internal bool Accepted => Priced && Legal && !NoNeed && !PendingCovers;
        }

        internal static System.Action<RecipientTrace> RecipientTraceForTest;

        private static RecipientTrace TraceOf(CardDefinition equipment, ResearchProductionMode mode, CardData card,
            UnitData unit, bool inAdvance, bool priced, RecipientVerdict v, float productionScale) =>
            new RecipientTrace(equipment, mode, card, unit, inAdvance, priced, v.Legal, v.Why, v.Gain, v.Purpose,
                v.NoNeed, v.PendingCovers, productionScale);
#endif

        // Every recipient EquipmentOpportunities prices, in its order: unit/hero cards in hand
        // (card set), then the living members of own non-prison armies (unit and army set).
        private static IEnumerable<(CardData Card, UnitData Unit, ArmyData Army)> Recipients(
            IReadOnlyList<CardData> cardsInHand, PlayerSetupData player)
        {
            foreach (CardData c in cardsInHand)
            {
                if (c?.Definition == null) continue;
                if (c.Definition.cardType != CardType.Unit && c.Definition.cardType != CardType.Hero) continue;
                yield return (c, null, null);
            }
            foreach (ArmyData army in OwnWorld.Of(player).Armies)
            {
                if (army == null || army.IsPrison) continue;
                foreach (UnitData u in army.Members)
                    if (u != null && !u.IsPrisoner)
                        yield return (null, u, army);
            }
        }

        // One (equipment, recipient) verdict: legality, signed delta, purpose label, need and the
        // pending-hand check. Memoised in the current RecipientEvaluationMemo when `memoised`.
        private static RecipientVerdict EvaluateRecipient(CardDefinition equipment, object recipient,
            CardData card, UnitData unit, bool memoised, bool futureAttachment, bool ignoreApForMeasurement,
            CardData generatedPreview, PlayerRoot root, WorldSnapshot snap, CapabilityInventory inv,
            IReadOnlyList<CardData> cardsInHand)
        {
            if (memoised && RecipientEvaluationMemo.TryGet(equipment, recipient, futureAttachment,
                out RecipientVerdict cached))
                return cached;
            using var __miss = new Game.Core.ProfileScope("AI/Dev.RecipientVerdict");
            string why;
            bool legal = unit != null
                ? futureAttachment || ignoreApForMeasurement
                    ? EquipmentSystem.CanAttachPreview(equipment, unit, out why)
                    : EquipmentSystem.CanAttach(generatedPreview, unit, root, out why)
                : futureAttachment || ignoreApForMeasurement
                    ? EquipmentSystem.CanAttachPreview(equipment, card, out why)
                    : EquipmentSystem.CanAttach(generatedPreview, card, root, out why);
            RecipientVerdict verdict;
            if (!legal)
                verdict = new RecipientVerdict(false, why, default, null, false, false);
            else
            {
                EquipmentUpgradeValuation.EquipmentDelta gain = unit != null
                    ? EquipmentUpgradeValuation.EquipmentDeltaParts(equipment, unit, snap, inv)
                    : EquipmentUpgradeValuation.EquipmentDeltaParts(equipment, card, snap, inv);
                string purpose;
                using (new Game.Core.ProfileScope("AI/Dev.PurposeLabel"))
                    purpose = EquipmentUpgradeValuation.EquipmentPurposeLabel(snap, card, unit);
                DevelopmentOpportunity probe = MakeProbe(equipment, card, unit, gain,
                    AiConfigV2.combatPowerPerBodyEstimate);
                // Delta already includes mission-scoped penetration and effect usefulness.
                // Utility is required even for in-advance investment; surplus alone cannot admit it.
                bool noNeed = EquipmentUpgradeValuation.EquipmentUpgradeValue(probe) <= 0f;
                // A real card in hand is the pending stage. Reuse it before manufacturing more
                // for its useful recipient slot; ordinary hand attachment enumeration stays live.
                bool covers = false;
                if (!noNeed && futureAttachment)
                {
                    // Boxed slot is the memo key; recipient identity separates CardData from UnitData.
                    object slot = equipment.attachmentSlot;
                    if (!memoised || !RecipientEvaluationMemo.TryGetPending(recipient, slot, out covers))
                    {
                        using (new Game.Core.ProfileScope("AI/Dev.PendingCovers"))
                            covers = PendingEquipmentInHandCovers(probe, cardsInHand, snap, inv);
                        if (memoised) RecipientEvaluationMemo.StorePending(recipient, slot, covers);
                    }
                }
                verdict = new RecipientVerdict(true, null, gain, purpose, noNeed, covers);
            }
            if (memoised) RecipientEvaluationMemo.Store(equipment, recipient, futureAttachment, verdict);
            return verdict;
        }

        // The slice of a candidate that PendingEquipmentCovers and the need check read.
        private static DevelopmentOpportunity MakeProbe(CardDefinition equipment, CardData card,
            UnitData unit, EquipmentUpgradeValuation.EquipmentDelta gain, float powerUnit) =>
            new DevelopmentOpportunity
            {
                Card = equipment, RecipientCard = card, RecipientUnit = unit,
                ExpectedGain = gain.Total * powerUnit, TacticalGain = gain.Tactical * powerUnit,
            };

        internal static bool PendingEquipmentCovers(DevelopmentOpportunity op, AiHandData hand,
            WorldSnapshot snap, CapabilityInventory inv)
            => PendingEquipmentInHandCovers(op, hand?.Hand, snap, inv);

        private static bool PendingEquipmentInHandCovers(DevelopmentOpportunity op, IReadOnlyList<CardData> cards,
            WorldSnapshot snap, CapabilityInventory inv)
        {
            foreach (CardData pending in cards ?? System.Array.Empty<CardData>())
            {
                CardDefinition def = pending?.Definition;
                if (def?.cardType != CardType.Equipment || def.attachmentSlot != op.Card.attachmentSlot)
                    continue;
                bool legal = op.RecipientCard != null
                    ? EquipmentSystem.CanAttachPreview(def, op.RecipientCard, out _)
                    : EquipmentSystem.CanAttachPreview(def, op.RecipientUnit, out _);
                if (!legal) continue;
                var delta = op.RecipientCard != null
                    ? EquipmentUpgradeValuation.EquipmentDeltaParts(def, op.RecipientCard, snap, inv)
                    : EquipmentUpgradeValuation.EquipmentDeltaParts(def, op.RecipientUnit, snap, inv);
                var pendingUse = new DevelopmentOpportunity
                {
                    Card = def, RecipientCard = op.RecipientCard, RecipientUnit = op.RecipientUnit,
                    ExpectedGain = delta.Total * AiConfigV2.combatPowerPerBodyEstimate,
                    TacticalGain = delta.Tactical * AiConfigV2.combatPowerPerBodyEstimate,
                };
                if (EquipmentUpgradeValuation.EquipmentUpgradeValue(pendingUse) > 0f) return true;
            }
            return false;
        }

        internal static string RecipientKey(DevelopmentOpportunity op) => op?.RecipientUnit != null
            ? $"unit:{op.RecipientUnit.RuntimeId}"
            : $"hand:{GenerationSource.StableCardKey(op?.RecipientCard)}";
    }
}

