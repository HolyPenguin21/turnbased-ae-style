using System;
using System.Collections.Generic;
using System.Linq;
using Game.Ai;
using Game.Ai.V2;
using Game.Aviation;
using Game.Combat;
using Game.Map;
using Game.Turns;

namespace Game.Setup
{
    // What a save/load must do with one holder of static state.
    public enum MatchStateKind
    {
        World,            // authoritative match state: written by a save, restored by a load
        AiMemory,         // AI knowledge and commitments carried between turns: written by a save
        IdentitySequence, // runtime id counter: restored above the highest loaded id
        TurnScoped,       // lives inside one turn; empty at a between-turn save point
        Scoped,           // bound to an explicit scope object (snapshot, proposal, using-block)
        Cache,            // derived and self-invalidating: never saved
        Wiring,           // providers, catalogs and toggles set up by their owners
        Diagnostics,      // logs and telemetry with their own lifecycle
        Presentation,     // UI and visual singletons
        Profile,          // outside the match (collection, campaign), persisted by their own stores
        Constant,         // a lookup table built once; holds no state
    }

    public sealed class MatchStateEntry
    {
        public string TypeName { get; }
        public MatchStateKind Kind { get; }
        // Clears the holder for a new match. Null when another entry's Reset clears it
        // (ResetBy, a type name in this table) or an owner outside the table does (ResetNote).
        public Action Reset { get; }
        public string ResetBy { get; }
        public string ResetNote { get; }

        internal MatchStateEntry(string typeName, MatchStateKind kind, Action reset = null,
            string resetBy = null, string resetNote = null)
        {
            TypeName = typeName;
            Kind = kind;
            Reset = reset;
            ResetBy = resetBy;
            ResetNote = resetNote;
        }

        // A new match must start from an empty holder of these kinds.
        public bool RequiresMatchReset =>
            Kind == MatchStateKind.World || Kind == MatchStateKind.AiMemory || Kind == MatchStateKind.TurnScoped;
    }

    // ===========================================================================================
    //  MATCH STATE INVENTORY - every type with static state, classified once.
    // ===========================================================================================
    //  The checklist a save/load feature works from (World + AiMemory + IdentitySequence are what a
    //  save writes) and the one place a new match is reset. MatchStateInventoryTests fails when a
    //  type gains static state without an entry here, or an entry outlives its state.
    //  Entries with a Reset run in table order; no Clear raises an event, and wiring that needs
    //  the live map or config (VisionSystem.Configure, StealthSystem providers,
    //  AiMapMemory.EnsureSubscribed) is done by CitadelSetupController right after.
    //
    //  Only STATIC state is listed. A save also needs the instance state the World registries do
    //  not reach: HexMap terrain (HexMap._hexData), the turn position in GameTurnController
    //  (TurnNumber, current player index, game over), each PlayerRoot (AP, stock, initiative
    //  tokens) and PlayerSetupData (elimination, citadel hex). Objects the registries hold
    //  (ArmyData, UnitData, BuildingData, AiHandData) are written with them.
    // ===========================================================================================
    public static class MatchStateInventory
    {
        private const string ByVision = "Game.Map.VisionSystem";
        private const string ByRecon = "Game.Ai.V2.AiReconMemory";
        private const string ByIntents = "Game.Ai.V2.MissionIntentRegistry";

        public static readonly IReadOnlyList<MatchStateEntry> All = new[]
        {
            // Capture final metrics before world/player-root registries are emptied.
            new MatchStateEntry("Game.Ai.AiMatchStats", MatchStateKind.Diagnostics, AiMatchStats.EndMatch),
            // Close abandoned coroutine scopes while their world, roots and reservation
            // inputs still exist. A stopped Unity coroutine need not dispose every iterator.
            Memory("Game.Ai.V2.MissionIntentRegistry", MissionIntentRegistry.Clear),
            new MatchStateEntry("Game.Combat.WorthIt", MatchStateKind.Cache,
                WorthIt.ReleaseMatchCache),
            // --- world ---------------------------------------------------------------------------
            World("Game.Map.BuildingRegistry", BuildingRegistry.Clear),
            World("Game.Map.HexResourceBonusRegistry", HexResourceBonusRegistry.Clear),
            World("Game.Map.HexEventRegistry", HexEventRegistry.Clear),
            World("Game.Map.ArmyRegistry", ArmyRegistry.Clear),
            World("Game.Map.PlayerRootRegistry", PlayerRootRegistry.Clear),
            // Spent until the AA unit's OWNER starts a turn, so it survives other players' turns.
            World("Game.Aviation.AntiAirState", AntiAirState.Clear),
            // Resolved before the next ROUND, so pending between the players' turns of a round.
            // Coordinate-keyed: a leftover entry would report a pending battle at that hex in a
            // brand new game and be drained against the previous session's armies.
            World("Game.Combat.DelayedBattleRegistry", DelayedBattleRegistry.Clear),
            World("Game.Ai.AiHandRegistry", AiHandRegistry.Clear),
            World("Game.Map.VisionSystem", VisionSystem.Clear),
            new MatchStateEntry("Game.Map.HumanVisualMemory", MatchStateKind.World, resetBy: ByVision),
            new MatchStateEntry("Game.Map.MapObservationSystem", MatchStateKind.Wiring, resetBy: ByVision),
            World("Game.Map.StealthSystem", StealthSystem.ResetForMatch),
            // Profile/seed + 0/1/2 storm slots; advanced once per full round, restored exactly.
            World("Game.Map.SandstormState", SandstormState.ResetForMatch),
            World("Game.Turns.InitiativePublicHistory", InitiativePublicHistory.Clear),
            new MatchStateEntry("Game.Core.GameSession", MatchStateKind.World,
                resetNote: "EndMatch clears session inputs on exit. ResetForNewMatch preserves prepared players, map choices and campaign context until generation."),

            // --- AI memory carried between turns ------------------------------------------------
            Memory("Game.Ai.AiMapMemory", AiMapMemory.Clear),
            Memory("Game.Ai.V2.AirSortieRegistry", AirSortieRegistry.Clear),
            Memory("Game.Ai.V2.AiRadarStateRegistry", AiRadarStateRegistry.Clear),
            Memory("Game.Ai.V2.ForceBaselineRegistry", ForceBaselineRegistry.Clear),
            Memory("Game.Ai.V2.PreparationDeliveryMemory", PreparationDeliveryMemory.Clear),
            Memory("Game.Ai.V2.AiReconMemory", AiReconMemory.Clear),
            new MatchStateEntry("Game.Ai.V2.AiReconIntelMemory", MatchStateKind.AiMemory, resetBy: ByRecon),
            new MatchStateEntry("Game.Ai.V2.ReconIntelSnapshotRegistry", MatchStateKind.TurnScoped, resetBy: ByRecon),
            new MatchStateEntry("Game.Ai.V2.ReconPatrolStateRegistry", MatchStateKind.AiMemory, resetBy: ByRecon),
            new MatchStateEntry("Game.Ai.V2.ReconAirSortieRegistry", MatchStateKind.AiMemory, resetBy: ByRecon),
            new MatchStateEntry("Game.Ai.V2.AirReconCoverageRegistry", MatchStateKind.AiMemory, resetBy: ByRecon),
            new MatchStateEntry("Game.Ai.V2.ReconCapacityDeficitRegistry", MatchStateKind.AiMemory, resetBy: ByRecon),
            new MatchStateEntry("Game.Ai.V2.ScoutTrailRegistry", MatchStateKind.AiMemory, resetBy: ByRecon),
            Memory("Game.Ai.V2.ResourceStarvationRegistry", ResourceStarvationRegistry.Clear),
            Memory("Game.Ai.V2.DevelopmentInvestmentGate", DevelopmentInvestmentGate.Clear),
            Memory("Game.Ai.V2.AiAllocatorStateRegistry", AiAllocatorStateRegistry.Clear),
            Memory("Game.Ai.V2.Initiative.InitiativeAnalyticsHistory", Game.Ai.V2.Initiative.InitiativeAnalyticsHistory.Clear),
            // Mobilization hold spans turns; the settled/open stamps are turn-local.
            Memory("Game.Ai.V2.OperationContinuationWindow", OperationContinuationWindow.ClearAll),
            Memory("Game.Ai.V2.DevelopmentDiversity", DevelopmentDiversity.ClearAll),
            Memory("Game.Ai.V2.ApTurnPressure", ApTurnPressure.ClearAll),
            Memory("Game.Ai.V2.LifecycleReturnPolicy", LifecycleReturnPolicy.ClearAll),
            // The night fold record spans the other players' turns (restored at the owner's next turn).
            Memory("Game.Ai.V2.HousekeepingNightFold", HousekeepingNightFold.ClearAll),

            // --- inside one turn -----------------------------------------------------------------
            Turn("Game.Ai.V2.StrategicCapabilityLeaseRegistry", StrategicCapabilityLeaseRegistry.ClearAll),
            Turn("Game.Ai.V2.AviationObligationStallRegistry", AviationObligationStallRegistry.Clear),
            Turn("Game.Ai.V2.CapabilityPoolExhaustionRegistry", CapabilityPoolExhaustionRegistry.Clear),
            Turn("Game.Ai.V2.StrategicInterruptRegistry", StrategicInterruptRegistry.ClearAll),
            Turn("Game.Ai.V2.StrategicResourceReservationLedger", StrategicResourceReservationLedger.ClearAll),
            // The deferred Economy income cover fixed for the rest of one turn.
            Turn("Game.Ai.V2.EconomyReservationLifecycle", EconomyReservationLifecycle.ClearAll),
            Turn("Game.Ai.V2.ReservationInvariants", ReservationInvariants.ClearAll),
            Turn("Game.Ai.V2.StrategicTempoBudget", StrategicTempoBudget.ClearAll),
            new MatchStateEntry("Game.Ai.V2.AiTurnSession", MatchStateKind.TurnScoped, resetBy: ByIntents),
            new MatchStateEntry("Game.Ai.V2.ReconTurnStateStore", MatchStateKind.TurnScoped, resetBy: ByIntents),
            new MatchStateEntry("Game.Ai.V2.WorldDeltaLifecycle", MatchStateKind.TurnScoped,
                resetNote: "monotonic revision counters; the mutation transaction closes with its step"),
            new MatchStateEntry("Game.Ai.V2.GroundCombatAdmissionRegistry", MatchStateKind.Scoped),
            new MatchStateEntry("Game.Ai.V2.EquipmentUpgradeValuation.EquipmentTargetMemo", MatchStateKind.Scoped),
            // the active scope plus the per-player verdict store, replaced whenever its input key differs
            new MatchStateEntry("Game.Ai.V2.DevelopmentOpportunityEvaluator.RecipientEvaluationMemo", MatchStateKind.Cache,
                DevelopmentOpportunityEvaluator.ClearRecipientEvaluationCache),
            // per-player, per-turn equipment deltas reused across verdict stores (+ thread-static
            // read frames); cleared with the verdict stores
            new MatchStateEntry("Game.Ai.V2.EquipmentDeltaCache", MatchStateKind.Cache,
                resetBy: "Game.Ai.V2.DevelopmentOpportunityEvaluator.RecipientEvaluationMemo"),
            // the frame's Recon list weakly keyed by its snapshot + the facts of one running Enumerate
            new MatchStateEntry("Game.Ai.V2.ReconObjectiveEvaluator", MatchStateKind.Scoped),

            new MatchStateEntry("Game.Setup.MatchRestoreScope", MatchStateKind.Scoped),

            // --- identities ------------------------------------------------------------------------
            new MatchStateEntry("Game.Map.ArmyData", MatchStateKind.IdentitySequence, resetBy: "Game.Map.ArmyRegistry"),
            new MatchStateEntry("Game.Units.UnitData", MatchStateKind.IdentitySequence),
            new MatchStateEntry("Game.Cards.CardData", MatchStateKind.IdentitySequence),

            // --- diagnostics -----------------------------------------------------------------------
            new MatchStateEntry("Game.Ai.V2.V2TurnActivityTelemetry", MatchStateKind.Diagnostics, V2TurnActivityTelemetry.Clear),
            new MatchStateEntry("Game.Ai.V2.AiV2Trace", MatchStateKind.Diagnostics, AiV2Trace.Clear),
            new MatchStateEntry("Game.Ai.V2.ApBudgetTelemetry", MatchStateKind.Diagnostics, ApBudgetTelemetry.ClearAll),
            new MatchStateEntry("Game.Ai.V2.DevelopmentOutcomeTelemetry", MatchStateKind.Diagnostics, DevelopmentOutcomeTelemetry.ClearAll),
            new MatchStateEntry("Game.Ai.V2.ReconAcceptanceAudit", MatchStateKind.Diagnostics, resetBy: ByRecon),
            new MatchStateEntry("Game.Ai.AiDebugLog", MatchStateKind.Diagnostics),
            new MatchStateEntry("Game.Combat.BattleDebugLog", MatchStateKind.Diagnostics),
            // Per-turn ProfileScope totals: collected and emptied by one AI turn runner.
            // An exit during a spectated AI turn abandons the runner before it can call Take.
            new MatchStateEntry("Game.Core.ScopeTiming", MatchStateKind.Diagnostics, () => Game.Core.ScopeTiming.Take(0)),

            // --- caches ----------------------------------------------------------------------------
            new MatchStateEntry("Game.Ai.SafeStepPathing", MatchStateKind.Cache, SafeStepPathing.ClearMatchCache),
            // flat grid keyed by (map, PathingVersion) + reusable search buffers
            new MatchStateEntry("Game.HexGrid.HexPathfinder", MatchStateKind.Cache, Game.HexGrid.HexPathfinder.ClearMatchCache),
            new MatchStateEntry("Game.Ai.V2.WorldAnalysis", MatchStateKind.Cache),
            // scarcity profile memo, weakly keyed by the WorldSnapshot it was computed for
            new MatchStateEntry("Game.Ai.V2.ActionPrice", MatchStateKind.Cache),
            new MatchStateEntry("Game.Ai.V2.CombatOpportunityAnalyzer", MatchStateKind.Cache),
            new MatchStateEntry("Game.Ai.V2.ForceNeedModel", MatchStateKind.Cache),
            // muster steps, weakly keyed by the WorldSnapshot they were computed for
            new MatchStateEntry("Game.Ai.V2.FistMusterObjectiveEvaluator", MatchStateKind.Cache),
            // stronghold-pin / march-block / defeat reads, weakly keyed by the WorldSnapshot
            new MatchStateEntry("Game.Ai.V2.ActiveDefenceObjectiveEvaluator", MatchStateKind.Cache),
            new MatchStateEntry("Game.Ai.V2.AttackMarchPolicy", MatchStateKind.Cache),
            new MatchStateEntry("Game.Ai.V2.AttackObjectiveEvaluator", MatchStateKind.Cache),
            new MatchStateEntry("Game.Ai.V2.EconomyBuilderSelection", MatchStateKind.Cache),
            new MatchStateEntry("Game.Ai.V2.EquipmentEfficiency", MatchStateKind.Cache),
            new MatchStateEntry("Game.Ai.V2.Initiative.InitiativeOutcomeEvaluator", MatchStateKind.Cache),
            // the analytic exchange memo, keyed by its full numeric input (constant magnitudes)
            new MatchStateEntry("Game.Combat.BattleSimulationKernel", MatchStateKind.Cache),
            new MatchStateEntry("Game.Combat.BattleEncounterCoordinator", MatchStateKind.Cache, BattleEncounterCoordinator.ResetForMatch),
            new MatchStateEntry("Game.Map.ArmyDestructionEffect", MatchStateKind.Cache,
                resetNote: "Content-only frames; no match entities or subscriptions."),
            new MatchStateEntry("Game.Combat.AviationCombatEstimator", MatchStateKind.Cache, resetBy: "Game.Combat.WorthIt"),
            // verdict-key text rows in weak tables keyed by the profile/roster/deck objects themselves
            new MatchStateEntry("Game.Ai.V2.DevelopmentAdmission", MatchStateKind.Cache),
            new MatchStateEntry("Game.Ai.V2.ProfileRowCache", MatchStateKind.Cache),
            // a thread-static re-entrancy flag set and cleared inside one forecast call
            new MatchStateEntry("Game.Ai.V2.EquipmentUpgradeValuation", MatchStateKind.Scoped),
            // thread-static scratch borrowed only during one synchronous availability read
            new MatchStateEntry("Game.Ai.V2.TurnResourceBook", MatchStateKind.Scoped),

            // --- wiring, presentation, profile, constants -------------------------------------------
            new MatchStateEntry("Game.Ai.V2.AiConfigV2", MatchStateKind.Wiring),
            new MatchStateEntry("Game.Aviation.AviationRules", MatchStateKind.Wiring),
            new MatchStateEntry("Game.Cards.UnitAbilityCatalog", MatchStateKind.Wiring),
            new MatchStateEntry("Game.Core.GameAssetCatalog", MatchStateKind.Wiring),
            // The running match's hotseat curtain, set/cleared by GameTurnController OnEnable/OnDisable;
            // the network decision channel, set by the bridge (S13b).
            new MatchStateEntry("Game.Core.PlayerDecisionRouter", MatchStateKind.Wiring),
            new MatchStateEntry("Game.Map.HexShaderHighlight", MatchStateKind.Wiring),
            // Network platform factories by name, registered by the platforms (S04, S05); outlives every match.
            new MatchStateEntry("Game.Net.NetPlatformRegistry", MatchStateKind.Wiring),
            // The network platform, codec and current session (S05); set up by the lobby, closed by Shutdown.
            new MatchStateEntry("Game.Multiplayer.MultiplayerServices", MatchStateKind.Wiring),
            // Chat of the network session (S06); closed by MultiplayerServices.Shutdown. The mute list is a PlayerPrefs cache.
            new MatchStateEntry("Game.Multiplayer.ChatBridge", MatchStateKind.Wiring),
            // This machine's role in an online match (S05). No Reset: ResetForNewMatch runs on every scene load and
            // the online match must survive a reload for a canon (S10b).
            new MatchStateEntry("Game.Multiplayer.NetMatchContext", MatchStateKind.Wiring,
                resetNote: "Online session: cleared by NetMatchContext.End from GameSession.ClearMatch when EndsWithSession."),
            // Online snapshots (S10a, S10b): canon numbers, the last published and applied canon and the apply in progress
            // live with the network session and must survive a reload for a canon, so no Reset here.
            new MatchStateEntry("Game.Multiplayer.MatchSnapshotService", MatchStateKind.Wiring,
                resetNote: "Online session state: cleared by NetMatchContext.End (GameSession.ClearMatch when EndsWithSession); survives canon reloads."),
            // The online match's turn authority (S10b), bound to each new GameTurnController: no Reset for the same reason.
            new MatchStateEntry("Game.Turns.TurnAuthoritySlot", MatchStateKind.Wiring,
                resetNote: "Online session state: cleared by NetMatchContext.End (GameSession.ClearMatch when EndsWithSession); survives canon reloads."),
            // The map generation stream (S09): an online launch seeds it before the Game scene, so no Reset here
            // (ResetForNewMatch runs in that scene's Awake, before the map is generated).
            new MatchStateEntry("Game.Terrain.MapGenerationRandomSource", MatchStateKind.Wiring,
                resetNote: "Unity's stream by default; OnlineMatchLauncher seeds it, GameSession.ClearMatch restores Unity's."),
            // The online placement authority for the next new match (S09): set by OnlineMatchLauncher before the Game
            // scene, read by the setup controller's Awake (after ResetForNewMatch), so no Reset here.
            new MatchStateEntry("Game.Setup.CitadelSetupController", MatchStateKind.Wiring,
                resetNote: "AuthorityOverride: OnlineMatchLauncher sets it, GameSession.ClearMatch clears it."),
            new MatchStateEntry("Game.Audio.GameAudioManager", MatchStateKind.Presentation),
            // Whose private UI this screen shows. Never saved: a load seats the saved current human.
            new MatchStateEntry("Game.Players.LocalSeat", MatchStateKind.Presentation,
                resetNote: "GameSession clears it with the session's players (ClearMatch, new launch, prepared restore)."),
            new MatchStateEntry("Game.Aviation.AviationCombatPresenter", MatchStateKind.Presentation),
            new MatchStateEntry("Game.Campaign.CampaignRegionGraphic", MatchStateKind.Presentation),
            new MatchStateEntry("Game.Combat.BattleAiPhraseBank", MatchStateKind.Presentation),
            new MatchStateEntry("Game.Map.MapFlagAnimator", MatchStateKind.Presentation),
            new MatchStateEntry("Game.UI.TokenSlotUI", MatchStateKind.Presentation),
            new MatchStateEntry("Game.Map.HexMapGenerator", MatchStateKind.Presentation),
            new MatchStateEntry("Game.Map.ResourceIconVisual", MatchStateKind.Presentation),
            new MatchStateEntry("Game.UI.BattleSkillEffect", MatchStateKind.Presentation),
            new MatchStateEntry("Game.UI.TutorialHintController", MatchStateKind.Presentation),
            new MatchStateEntry("Game.UI.CollectionScreensUI", MatchStateKind.Presentation),
            new MatchStateEntry("Game.UI.SceneLoadCurtain", MatchStateKind.Presentation),
            new MatchStateEntry("Game.UI.ScreenWearOverlay", MatchStateKind.Presentation),
            new MatchStateEntry("Game.UI.GameMenuPanelUI", MatchStateKind.Presentation),
            new MatchStateEntry("Game.UI.UIFocusUtility", MatchStateKind.Presentation),
            new MatchStateEntry("Game.Progression.ProgressionContext", MatchStateKind.Profile),
            new MatchStateEntry("Game.Campaign.CampaignMatchBridge", MatchStateKind.Profile),
            // The profile root: Unity's data folder, or a Dev instance's own folder chosen once at startup (S05).
            new MatchStateEntry("Game.Core.ProfileStorage", MatchStateKind.Profile),
            new MatchStateEntry("Game.Ai.V2.StrategicEffectRegistry", MatchStateKind.Constant),
            // the immutable empty-weather snapshot; live weather belongs to SandstormState
            new MatchStateEntry("Game.Map.SandstormSnapshot", MatchStateKind.Constant),
            new MatchStateEntry("Game.Saves.MatchSaveSchema", MatchStateKind.Constant),
        };

        public static readonly IReadOnlyDictionary<string, MatchStateEntry> ByType =
            All.ToDictionary(e => e.TypeName, StringComparer.Ordinal);

        // Clears every per-match holder in table order. Wiring is the caller's next step.
        public static void ResetForNewMatch()
        {
            CancelWorldOperations();
            foreach (MatchStateEntry entry in All)
                entry.Reset?.Invoke();
        }

        // Call after saving/dismissing any reward and choosing the return scene, while the
        // outgoing world is still alive. Campaign/profile state is outside this inventory.
        public static void EndMatch(GameTurnController outgoingMatch = null)
        {
            Game.Core.GameSession.BeginExit();
            try { if(outgoingMatch!=null)outgoingMatch.PrepareForExit(); }
            finally { try {ResetForNewMatch();} finally {Game.Core.GameSession.ClearMatch();} }
        }

        internal static void CancelWorldOperations()
        {
            foreach(var army in ArmyRegistry.AllArmies().ToArray())
            { army.Controller?.CancelMovement(); army.Movement?.Cancel(); }
        }

        private static MatchStateEntry World(string type, Action reset) =>
            new MatchStateEntry(type, MatchStateKind.World, reset);
        private static MatchStateEntry Memory(string type, Action reset) =>
            new MatchStateEntry(type, MatchStateKind.AiMemory, reset);
        private static MatchStateEntry Turn(string type, Action reset) =>
            new MatchStateEntry(type, MatchStateKind.TurnScoped, reset);
    }
}
