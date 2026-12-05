using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Game.Cameras;
using Game.Cards;
using Game.Combat;
using Game.Core;
using Game.HexGrid;
using Game.Map;
using Game.Players;
using Game.Styles;
using Game.Units;
using TMPro;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // The Tactical Battle Module screen — three blocks, per the user's own spec: the battlefield
    // (a BattleGrid, rendered as a 5x5 grid of BattleGridCellUI), the turn order (Round counter,
    // Pass button, a strip of BattleTurnOrderIconUI in initiative order — see BattleTurnOrder),
    // and the detail panel for whichever unit is currently up (or whichever was last clicked
    // directly in the grid — see ShowUnitDetail).
    //
    // Three phases per battle, per the user's own spec:
    //   Arrange  — the local human participant (if any) lays out their own side's units on the
    //              grid (drag-and-drop, see BattleGridCellUI); the opponent's cells are hidden
    //              and the initiative strip stays empty. Confirmed with Ready.
    //   RoundStart — a popup preview of both sides' rosters and effective initiative for the
    //              round about to happen, shown before EVERY round (title increments), not just
    //              the first. Retreat there gives the OTHER side one final "grace round" (see
    //              OnRetreatClicked/_retreatingArmy) before ResolveRetreat actually relocates or
    //              destroys the retreating army.
    //   Round    — full grid + initiative queue revealed. The current human unit can click any
    //              adjacent empty cell to move (the Attacker/Defender row split only matters for
    //              initial Arrangement placement, not round movement — see BattleScreenUI.Grid.cs's
    //              IsAdjacentMoveTarget), or an enemy in range to open the Ground Combat popup
    //              (see OnCellClicked/BattleAttackPopupUI) — either ends
    //              its turn, same as Pass. An AI-owned unit acts through BattleAiInputSource.
    //
    // The order of the battle (summons, deployment, round starts, actions, attacks, the end) is
    // BattleFlowDriver's; every change goes through BattleEngine.Execute. This screen is the
    // driver's presenter and the input source of the sides played here (BattleScreenUI.Flow.cs).
    //
    // No close/quit here — the user decided that belongs to a future main-menu feature, not this
    // screen (see Hide's own comment).
    //
    // Split across files by concern, purely for size — all share this same field block and the
    // methods below (Show/Hide, RefreshTurnOrder, ShowAiThought), which live here since every
    // part uses them:
    //   - BattleScreenUI.cs (this file): fields, lifecycle, turn-order presentation.
    //   - BattleScreenUI.Flow.cs: the sides' input sources and the presentation of each input.
    //   - BattleScreenUI.Combat.cs: attack resolution, battle-end/chain-battle handling.
    //   - BattleScreenUI.Retreat.cs: retreat-destination resolution.
    //   - BattleScreenUI.Grid.cs: grid rendering, cell click/drag handling.
    public partial class BattleScreenUI : MonoBehaviour, Game.Setup.IMatchSceneReset
    {
        [SerializeField] private GameObject panelRoot;
        [SerializeField] private GameConfig gameConfig;
        // Resolved per-owner via ResolveCatalog(owner) — same StartingDeckCatalog.GetCatalog
        // pattern ArmyViewerModalUI/BattleContactPopupUI already use, so a Neutral-owned unit's
        // turn-order icon (and the round-start/attack-popup logos below) shows CardCatalog_
        // Neutral's own logo instead of whichever single faction used to sit in this field
        // regardless of whose unit it actually was.
        [SerializeField] private StartingDeckCatalog startingDeckCatalog;
        // Cleared the instant a battle opens (see Show) — the hex/army info panels underneath
        // mean nothing once combat starts, and would otherwise linger stale behind this screen.
        [SerializeField] private HexSelectionController hexSelectionController;
        // Needed only for Retreat's own destination search (ResolveRetreat/TryFindRetreatDestination)
        // — validating a candidate hex is actually on the map.
        [SerializeField] private HexMap map;
        // Hidden for the duration of a battle (see Show/Hide) — playing a card onto the map
        // makes no sense behind the battle screen, and the hand would otherwise visually
        // crowd/overlap it.
        [SerializeField] private CardHandUI cardHand;
        // Panning switched off for the duration of a battle (see Show/Hide) — the strategic
        // map's view has no reason to move around underneath the battle grid.
        [SerializeField] private RtsCameraController rtsCamera;

        [Header("Arrangement / Round-start")]
        [SerializeField] private BattleArrangePopupUI arrangePopup;
        [SerializeField] private BattleRoundStartPopupUI roundStartPopup;
        [SerializeField] private Button readyButton;

        [Header("Move / Attack")]
        [SerializeField] private BattleAttackPopupUI attackPopup;
        [SerializeField] private BattleHandUI battleHand;
        [SerializeField] private BattleOutcomePopupUI outcomePopup;
        // Re-shown (Fight/Delay) for a second enemy army still sharing the hex once the current
        // fight resolves — see OnBattleOutcomeAcknowledged. Same instance HexSelectionController
        // shows for the very first contact on the strategic map; this class just re-uses it for a
        // chained continuation instead of instantiating its own.
        [SerializeField] private BattleContactPopupUI battleContactPopup;

        [Header("AI")]
        [SerializeField] private BattleAiThoughtsUI aiThoughts;
        // Reset on any player action during their own turn (Pass/move/attack) — past this many
        // idle seconds, the AI can offer a small "waiting" nudge (see Update).
        [SerializeField] private float aiIdleThreshold = 18f;

        [Header("Turn Order")]
        [SerializeField] private TMP_Text roundText;
        [SerializeField] private Button passButton;
        [SerializeField] private Transform turnQueueContainer;
        [SerializeField] private BattleTurnOrderIconUI turnQueueIconPrefab;

        [Header("Detail")]
        [SerializeField] private Image detailArt;
        [SerializeField] private TMP_Text detailText;

        [Header("Battlefield")]
        [SerializeField] private Transform gridContainer;
        [SerializeField] private BattleGridCellUI gridCellPrefab;

        // Beat before an AI-owned unit chooses Move, Attack, or Pass (see AutomatedInput) —
        // purely a pacing/readability delay, same idea as GameTurnController.PassAfterDelay for the
        // strategic-map turn loop.
        [SerializeField] private float aiActionDelay = 0.5f;
        // A battle with no human in it (fought during an AI turn) runs at most one action per this
        // interval for its whole length, so its per-action work does not pile into a few heavy
        // frames the waiting player sees as a hitch. A long fight simply takes longer (owner,
        // 2026-10-17). 0 restores the budget-packed pacing below.
        [SerializeField] private float unpacedActionInterval = 0.05f;
        // Fast but smooth, per the user's own spec — same order of magnitude as
        // ArmyUnitCardUI.slotAnimDuration's own "quick but eased" convention.
        [SerializeField] private float moveAnimDuration = 0.15f;

        private Action _onClosed;
        // Fast Resolve delegates human decisions to the existing AI battle loop. Ownership
        // stays intact so results, captures, rewards and strategic notifications keep their identity.
        private bool _fastResolve;
        // A fight with no human side, fought on an AI player's turn of a match a human plays, is
        // resolved off-screen: no battle panel, challenge or outcome popups. Same engine loop and
        // AI decisions; challenges resolve through BattleChallengeSession's headless path. An
        // AI-only match (no human at all) and the human's own Fast Resolve keep the quick view.
        private bool _presentationSuppressed;
        // This screen hid the card hand and/or locked camera panning and owes their restore in
        // Hide(). Survives a chained fight, which may differ in visibility from the first one.
        private bool _mapChromeTaken;
        private Game.Turns.GameTurnController _turnController;
        // This component lives on panelRoot (BattleScreen_Panel), which an off-screen fight never
        // activates, and an inactive object cannot run coroutines. Such a fight runs its routines
        // on the always-active map controller instead. Chosen per encounter, after the previous
        // encounter's routines were stopped on the host that started them.
        private MonoBehaviour _routineHost;
        private MonoBehaviour RoutineHost => _routineHost != null ? _routineHost : this;
        private Coroutine StartBattleRoutine(IEnumerator routine) => RoutineHost.StartCoroutine(routine);
        private void StopBattleRoutine(Coroutine routine)
        {
            if (routine != null) RoutineHost.StopCoroutine(routine);
        }
        private void SelectRoutineHost() =>
            _routineHost = _presentationSuppressed ? hexSelectionController : this;
        private bool _tacticsCritical;
        private bool HasInteractiveParticipant => _localArmy != null && !_fastResolve;
        // R7: a side a person controls in this battle (fast resolve automates every side).
        private bool IsInteractiveSide(ArmyData army) => PlayerControlRules.IsDecidedHere(army?.Owner) && !_fastResolve;
        // Human-vs-human (owner decision D3: open, one screen): the second human side, which
        // arranges and answers the round-start prompt right after the first one.
        private ArmyData _secondLocalArmy;
        private bool _secondSideArranged;
        private bool IsHumanVsHuman => _secondLocalArmy != null;
        private bool IsHumanAction(UnitData unit) => !_fastResolve && PlayerControlRules.IsDecidedHere(unit?.Owner);
        private bool IsAutomatedSide(ArmyData army) => army?.Owner != null && (_fastResolve || !PlayerControlRules.IsDecidedHere(army.Owner));
        // The hex this whole battle is happening on — captured once from Show's own `hex`
        // parameter (previously never stored at all, despite being passed in) rather than
        // re-derived from _attacker.Hex/_defender.Hex wherever it's needed later: a retreat
        // (see PerformRetreat) changes the RETREATING side's own ArmyData.Hex mid-battle, so
        // reading it back off _attacker/_defender afterward silently returns the wrong hex
        // whenever the ATTACKER is the one who retreated — see OnBattleOutcomeAcknowledged's own
        // former "HexCoord hex = _attacker != null ? _attacker.Hex : ..." line.
        // BattleState is the single mutable source of truth for one tactical encounter.
        // The aliases below exist only to keep the presentation code readable; none stores a
        // second copy of domain state.
        private BattleState _battleState;
        private BattleEngine _battleEngine;
        // Map-only presentation. Capture before Deselect/roster casualties can hide the
        // representative marker; real armies are still finalized immediately by the engine.
        private ArmyDestructionEffect.Appearance _attackerMarkerAtStart;
        private ArmyDestructionEffect.Appearance _defenderMarkerAtStart;
        private HexCoord _battleHex => _battleState?.BattleHex ?? default;
        private BattleGrid _grid => _battleState?.Grid;
        private ArmyData _attacker => _battleState?.Attacker;
        private ArmyData _defender => _battleState?.Defender;
        private int _battleSeed => _battleState?.BattleSeed ?? 0;
        // Whichever participant belongs to the local human player, if any (see Show) — the only
        // side that ever gets a visible Arrangement phase; the other side keeps whatever
        // BattleGrid.FromArmies placed it at (its own saved arrangement or the plain default).
        private ArmyData _localArmy;
        private int _localFrontRow;
        private int _localBackRow;
        // Set by a Retreat input, cleared once the retreat completes — while set, the retreating
        // side's units are excluded from the acting turn order (BattleEngine.StartRound) for one
        // final "grace round" that lets the OTHER side get a last hit in before the army actually
        // leaves, per the user's own spec.
        private ArmyData _retreatingArmy
        {
            get => _battleState?.RetreatingArmy;

        }

        // Enqueued by PerformRetreat whenever a retreating army lands on a hex held by an
        // engageable hostile army/garrison — consumed one at a time by
        // TryChainPendingRetreatContact once THIS encounter is actually closing (every Hide()
        // call site in Combat.cs routes through it first), not shown immediately: this battle's
        // own outcome popup and possible old-hex chain (see OnBattleOutcomeAcknowledged) get
        // first claim on the screen. A Queue, not a single slot, because a chained old-hex battle
        // (see OnBattleOutcomeAcknowledged's own nextEnemy branch) can itself produce a SECOND
        // retreat-into-contact before the first one has ever been shown — a single nullable field
        // used to let that second one silently overwrite and lose the first (see the user's own
        // report tracing exactly this: a 3-army battle hex, first army's retreat contact queued,
        // second chained battle's own retreat contact clobbering it). Survives ResetBattlePanel on
        // purpose — that only tears down the JUST-finished battle's own UI state, not a
        // still-pending consequence of it.
        // Deliberately does NOT carry a targetHeroOnly bool alongside the facts — that
        // classification depends on reveal having already run (see BattleInitiator.
        // IsCombatCapable's own note on hidden members), so it's computed fresh from the
        // BattleEncounterContext PrepareCommittedEncounter hands back at drain time (see
        // TryChainPendingRetreatContact), not stale-cached from whatever it looked like back
        // when this was enqueued.
        private readonly Queue<(HexCoord hex, List<ArmyData> participants)> _pendingRetreatContacts =
            new Queue<(HexCoord hex, List<ArmyData> participants)>();

        private bool _arranging;
        // True only once the "Arrange your units" intro popup has been dismissed — the grid
        // itself is already visible the instant Arrangement starts (see Show), but dragging
        // stays gated behind Ok so the player can't start rearranging while that popup is still
        // covering part of the screen.
        private bool _arrangeInteractive;
        private int _turnIndex
        {
            get => _battleState?.TurnIndex ?? 0;

        }
        private int _round
        {
            get => _battleState?.Round ?? 1;

        }
        // Whoever's currently up in the turn order (see RefreshTurnOrder) — null during
        // Arrangement/Round-start, before any round has actually begun.
        private UnitData _currentActingUnit;
        // A battle with no human participant resolves its actions back to back with no pacing beat,
        // and each action follows the previous one synchronously — without this the whole fight
        // (every action's grid/queue rebuild) landed in ONE frame (~230 ms profiled). Same
        // wall-clock budget idea as the AI turn loop: keep acting until the budget is spent, then
        // hand one frame back to the engine.
        private const float UnpacedBattleFrameBudgetSeconds = 0.008f;
        private float _unpacedBattleFrameStart = -1f;
        private bool _isAnimatingMove;
        private Canvas _canvas;
        // Seconds since the human's last action on their own turn — past aiIdleThreshold, the AI
        // offers a small idle nudge (see Update). Negative while it isn't the human's turn at all.
        private float _idleTimer = -1f;
        private bool _idleNudgeShown;
        private readonly List<BattleGridCellUI> _cells = new List<BattleGridCellUI>();
        // Start times follow their units across cells. Rendering never triggers gameplay.
        private readonly Dictionary<UnitData, float> _healEffectStarts = new Dictionary<UnitData, float>();
        private void OnUnitHealed(UnitData target) => _healEffectStarts[target] = Time.unscaledTime;
        private readonly Dictionary<UnitData, float> _drillEffectStarts = new Dictionary<UnitData, float>();
        private void OnUnitDrilled(UnitData target) => _drillEffectStarts[target] = Time.unscaledTime;
        private readonly List<BattleTurnOrderIconUI> _queueIcons = new List<BattleTurnOrderIconUI>();
        private static readonly ProfilerMarker QueueRefreshMarker = new ProfilerMarker("BattleUI.RefreshTurnOrder");
        private (int Round, bool Sandstorm)? _shownRound;

        // Also true while a standalone Capture Kill Challenge is up (see
        // BeginCaptureKillEncounter) — that one deliberately never activates panelRoot at all
        // (no grid/Arrangement chrome for a hero-only encounter, per the user's own spec), but
        // GameTurnController.InputBlocked still needs to know something modal is showing.
        public bool HasUnsettledEncounter => _battleState != null || _pendingRetreatContacts.Count > 0 || _screenHandoffPending;
        // Hotseat: an encounter waits for its human participant to take the screen, or the
        // screen is being given back after it. Counts as unsettled so the AI turn keeps waiting.
        private bool _screenHandoffPending;
        public bool IsShowing => (panelRoot != null && panelRoot.activeSelf)
            || (attackPopup != null && attackPopup.IsShowing)
            || (outcomePopup != null && outcomePopup.IsShowing);

        // Lets GameTurnController react to a battle opening/closing instead of polling
        // IsShowing every frame (see GameTurnController.InputBlocked/CardDraggingBlocked).
        public event Action VisibilityChanged;
        // The authoritative terminal outcome of ONE actual encounter. Consumers listen only
        // for the duration of their own movement operation; chained and hero-only fights
        // publish individually before their participant objects can be unregistered.
        public event Action<ArmyData, ArmyData> EncounterResolved;
        // Read by BattleGridCellUI so a cell's EquipmentArtToggle can abbreviate ability tags
        // the same way the rest of the UI does (see EquipmentCardText).
        public GameConfig GameConfig => gameConfig;

        // Owner is never null for a real army/unit (see PlayerSetupData/CitadelSetupController's
        // own _neutralPlayer — even a neutral side has a real owner profile, just Faction.Neutral)
        // — this only returns null when startingDeckCatalog has no catalog registered for that
        // faction, same fallback ArmyViewerModalUI.ResolveCatalog/BattleContactPopupUI.
        // ResolveCatalog use. Shared by this file (turn-order icons, round-start popup) and
        // BattleScreenUI.Combat.cs (attack/Capture-Kill popups) via `partial`.
        private FactionCardCatalog ResolveCatalog(PlayerSetupData owner) =>
            owner != null && startingDeckCatalog != null ? startingDeckCatalog.GetCatalog(owner.Faction) : null;

        private void Awake()
        {
            if (passButton != null)
                passButton.onClick.AddListener(OnPassClicked);
            if (readyButton != null)
                readyButton.onClick.AddListener(OnReadyClicked);
            _canvas = GetComponentInParent<Canvas>();
        }

        private void Update()
        {
            UpdateDamageFlashes();
            RetireFinishedAttackEffects();
            if (_idleTimer < 0f || _idleNudgeShown)
                return;
            if (_isPresentingAttack || !HasInteractiveParticipant || !IsHumanAction(_currentActingUnit)
                || (attackPopup != null && attackPopup.IsShowing)
                || (roundStartPopup != null && roundStartPopup.IsShowing)
                || (arrangePopup != null && arrangePopup.IsShowing)
                || (outcomePopup != null && outcomePopup.IsShowing))
            {
                _idleTimer = 0f;
                return;
            }
            _idleTimer += Time.unscaledDeltaTime;
            if (_idleTimer >= aiIdleThreshold)
            {
                _idleNudgeShown = true;
                aiThoughts?.ShowIdle(BattleAiPhraseBank.GetRandomPhrase(AiThoughtCategory.PlayerIdle));
            }
        }

        // Called from anywhere the human actually acts on their own turn (Pass/move/attack) —
        // resets the idle nudge so it can fire again on the NEXT stretch of inactivity.
        private void ResetIdleTimer()
        {
            _idleTimer = IsShowing && IsHumanAction(_currentActingUnit) ? 0f : -1f;
            _idleNudgeShown = false;
        }

        private bool ShouldSuppressPresentation(ArmyData first, ArmyData second)
        {
            if (PlayerControlRules.IsDecidedHere(first?.Owner) || PlayerControlRules.IsDecidedHere(second?.Owner)
                || !GameSession.HasHuman
                || hexSelectionController == null || !hexSelectionController.isActiveAndEnabled)
                return false;
            if (_turnController == null)
                _turnController = FindAnyObjectByType<Game.Turns.GameTurnController>(FindObjectsInactive.Include);
            // A chained AI-vs-AI fight that follows the human's own battle on the human's turn stays
            // visible: map input is blocked only while the battle presentation is showing.
            PlayerSetupData current = _turnController != null ? _turnController.CurrentPlayer : null;
            return !PlayerControlRules.IsDecidedHere(current);
        }

        private void TakeMapChrome(bool hideCardHand)
        {
            if (hideCardHand)
                cardHand?.Hide();
            rtsCamera?.SetPanningEnabled(false);
            _mapChromeTaken = true;
        }

        // One entry point for direct, delayed and chained contact; both fight buttons use it.
        public void ShowEncounter(BattleEncounterContext encounter, Action onClosed, bool fastResolve = false)
        {
            if (encounter == null || GameSession.FinalResult.HasValue)
            {
                onClosed?.Invoke();
                return;
            }
            // Hotseat: an interactive encounter of a human who is not at this screen (e.g. an AI
            // attack on another human) is handed to that human first and given back afterwards.
            // A human-vs-human fight that includes the seat stays open (owner decision D3).
            PlayerSetupData handTo = fastResolve ? null
                : PlayerDecisionRouter.EncounterHandoffTarget(encounter.Participants.Select(a => a?.Owner));
            if (handTo != null && PlayerDecisionRouter.Handoff != null
                && hexSelectionController != null && hexSelectionController.isActiveAndEnabled)
            {
                _screenHandoffPending = true;
                hexSelectionController.StartCoroutine(ShowEncounterAfterHandoff(encounter, onClosed, handTo));
                return;
            }
            StartEncounter(encounter, onClosed, fastResolve);
        }

        private void StartEncounter(BattleEncounterContext encounter, Action onClosed, bool fastResolve)
        {
            if (encounter.TargetHeroOnly)
                BeginCaptureKillEncounter(encounter.Initiator, encounter.Target, onClosed);
            else
                Show(encounter.Hex, encounter.Participants.ToList(), onClosed, fastResolve);
        }

        private IEnumerator ShowEncounterAfterHandoff(BattleEncounterContext encounter, Action onClosed, PlayerSetupData owner)
        {
            PlayerSetupData returnTo = null;
            long generation = GameSession.Generation;
            try
            {
                yield return PlayerDecisionRouter.TakeScreenFor(owner, $"Battle of {owner.Nickname}", p => returnTo = p);
            }
            finally { _screenHandoffPending = false; }
            if (!GameSession.IsCurrent(generation) || GameSession.FinalResult.HasValue) yield break;
            if (returnTo == null) { StartEncounter(encounter, onClosed, false); yield break; }
            StartEncounter(encounter, () =>
            {
                // Still unsettled until the screen is back: the AI must not act behind the curtain.
                _screenHandoffPending = true;
                hexSelectionController.StartCoroutine(GiveScreenBackThen(returnTo, onClosed, generation));
            }, false);
        }

        private IEnumerator GiveScreenBackThen(PlayerSetupData player, Action onClosed, long generation)
        {
            try { yield return PlayerDecisionRouter.GiveScreenBack(player); }
            finally { _screenHandoffPending = false; }
            if (GameSession.IsCurrent(generation)) onClosed?.Invoke();
        }

        public void Show(HexCoord hex, List<ArmyData> participants, Action onClosed, bool fastResolve = false)
        {
            CancelFlow();
            CancelMovePresentation();
            ArmyData attacker = participants != null && participants.Count > 0 ? participants[0] : null;
            ArmyData defender = participants != null && participants.Count > 1 ? participants[1] : null;
            _attackerMarkerAtStart = ArmyDestructionEffect.Capture(attacker?.Controller?.Visual);
            _defenderMarkerAtStart = ArmyDestructionEffect.Capture(defender?.Controller?.Visual);
            CancelAttackPresentation();
            _fastResolve = fastResolve;
            _presentationSuppressed = ShouldSuppressPresentation(attacker, defender);
            SelectRoutineHost();
            // General activity line for the human on an AI turn (no army, place or outcome).
            if (_presentationSuppressed)
                Game.Ai.AiActivityFeed.Report(Game.Ai.AiActivity.Fighting);
            _unpacedBattleFrameStart = -1f;
            _onClosed = onClosed;
            _shownRound = null;
            ShowUnitDetail(null);
            if (panelRoot != null && !_presentationSuppressed)
                panelRoot.SetActive(true);
            UIFocusUtility.SetModal(this, _presentationSuppressed ? null : panelRoot, ModalBlock.Decision);
            VisibilityChanged?.Invoke();

            // The map underneath is about to be covered by this whole screen — whatever hex/
            // army was selected there is stale the moment combat starts (see
            // HexSelectionController.Deselect's own comment).
            hexSelectionController?.Deselect();
            if (!_presentationSuppressed)
                TakeMapChrome(hideCardHand: true);

            _tacticsCritical = TacticBattleContext.IsCritical(hex, attacker, defender);
            var tacticHand = battleHand;
            // The acting human's hand; a human-vs-human fight rebinds it on every turn change.
            tacticHand?.Bind((PlayerControlRules.IsDecidedHere(attacker?.Owner) ? attacker.Owner
                : PlayerControlRules.IsDecidedHere(defender?.Owner) ? defender.Owner : null)?.Tactics);
            int battleSeed;
            unchecked
            {
                battleSeed = 17;
                battleSeed = battleSeed * 31 + hex.Q;
                battleSeed = battleSeed * 31 + hex.R;
                battleSeed = battleSeed * 31 + (attacker?.Id ?? 0);
                battleSeed = battleSeed * 31 + (defender?.Id ?? 0);
            }

            BattleGrid grid = BattleGrid.FromArmies(attacker, defender);
            _battleState = new BattleState(hex, attacker, defender, grid, battleSeed, _tacticsCritical);
            AbilityMagnitudes battleMagnitudes = attackPopup != null
                ? attackPopup.Magnitudes : AbilityMagnitudes.Default;
            if (_battleEngine != null)
            {
                _battleEngine.UnitHealed -= OnUnitHealed;
                _battleEngine.UnitDrilled -= OnUnitDrilled;
            }
            _healEffectStarts.Clear();
            _drillEffectStarts.Clear();
            _battleEngine = new BattleEngine(_battleState, battleMagnitudes,
                new System.Random(battleSeed), map) { Selection = hexSelectionController };
            if (!_presentationSuppressed)
            {
                _battleEngine.UnitHealed += OnUnitHealed;
                _battleEngine.UnitDrilled += OnUnitDrilled;
            }

            // STEALTH-COMBAT-01: reveal is no longer primarily done here — every real entry
            // point (HexSelectionController.Movement.cs's TryBeginBattleAt, BattleScreenUI.
            // Combat.cs's ResolveHexAfterVictory, TryChainPendingRetreatContact above,
            // GameTurnController.ResolveDelayedBattlesThen) already calls Game.Combat.
            // BattleEncounterCoordinator.PrepareCommittedEncounter — the one authoritative
            // reveal boundary — immediately before it ever shows a battle/pre-battle UI. What's
            // left here is only an idempotent safety net (a no-op for an already-revealed
            // participant) plus a DEV diagnostic for the case that safety net actually had to
            // do something, meaning some caller reached Show() without going through the
            // coordinator first.
            bool attackerHadHidden = _attacker != null && _attacker.Members.Exists(m => m.IsHidden);
            bool defenderHadHidden = _defender != null && _defender.Members.Exists(m => m.IsHidden);
            if (attackerHadHidden || defenderHadHidden)
                BattleDebugLog.Write("[STEALTH-COMBAT] BattleScreen.Show received hidden participant after committed encounter preparation");
            Game.Map.StealthSystem.RevealArmy(_attacker);
            Game.Map.StealthSystem.RevealArmy(_defender);


            // UnitAbilities.RaiseTheRots — each side's summoner-granted extra units are conjured by
            // the battle's first inputs (BattleFlowDriver), BEFORE either side's arrangement, so both
            // see the full board. A chained fight on the same hex re-conjures a fresh set; the engine
            // removes them as the battle ends (and before a retreat relocates the army).
            ConfigureRaiseTheRots();

            BattleDebugLog.BeginBattle(_attacker?.Name ?? "?", _defender?.Name ?? "?", hex.ToString());

            // Hero Luck is deliberately NOT touched here — it refills per-battle, but as soon as
            // the PREVIOUS battle actually ends (see OnBattleOutcomeAcknowledged), not here. A
            // chained second fight on the same hex shows its own BattleContactPopupUI before this
            // Show() ever runs again, reading Luck straight off ArmyData.Members — replenishing
            // this late used to leave that preview showing stale, pre-replenish Luck (see the
            // user's own report).
            // A hex with a SECOND still-standing enemy army chains straight into a fresh Show()
            // for that fight (see OnBattleOutcomeAcknowledged) without ever going through Hide()
            // in between — Hide() is the only other place this gets cleared, so without this a
            // retreat already resolved (or still pending) against the FIRST army leaked into the
            // second battle: it suppressed the AI's own fresh retreat decision every round
            // (its guard is just "_retreatingArmy != null") and, worse, made the turn advance fire
            // ResolveRetreat on that stale/already-gone army the moment the new battle's first
            // round ended — a bogus "the enemy retreats" for an army that wasn't even part of
            // this fight, while the actual current opponent's own retreat never got a chance to
            // engage the mechanic at all (see the user's own report: retreat announced again and
            // again, never actually taking effect). The AI's per-battle memory lives in this
            // battle's BattleAiInputSource (StartFlow).

            _localArmy = null;
            _secondLocalArmy = null;
            _secondSideArranged = false;
            _currentActingUnit = null;
            _arranging = false;
            _arrangeInteractive = false;
            if (PlayerControlRules.IsDecidedHere(_attacker?.Owner))
            {
                SetLocalSide(_attacker);
                // Both sides human and interactive: the defender arranges after the attacker.
                if (IsInteractiveSide(_attacker) && IsInteractiveSide(_defender) && _defender.Owner != _attacker.Owner)
                    _secondLocalArmy = _defender;
            }
            else if (PlayerControlRules.IsDecidedHere(_defender?.Owner))
            {
                SetLocalSide(_defender);
            }

            // The player can arrange while the AI plans from roster stats only. Ready and
            // automatic round start wait for the complete AI layout (BattleFlowDriver deployment).
            if (HasInteractiveParticipant && arrangePopup != null)
            {
                // The grid itself (the local player's own cards + the opponent's still-empty
                // cells) is visible right away, behind the intro popup — only actually
                // rearranging things waits for Ok (see BeginArrangement).
                _arranging = true;
                _arrangeInteractive = false;
                if (readyButton != null)
                {
                    readyButton.gameObject.SetActive(true);
                    readyButton.interactable = false;
                }
                if (passButton != null)
                    passButton.gameObject.SetActive(false);
                if (roundText != null)
                    roundText.text = string.Empty;
                UIUtility.DestroyAndClear(_queueIcons, deactivate: true);
                if (IsAutomatedSide(_attacker) || IsAutomatedSide(_defender))
                    aiThoughts?.Show(null, "Establishing link... stand by.", immediate: true);
                RefreshGrid();

                arrangePopup.Show(BeginArrangement);
            }
            else
            {
                // No visible Arrangement phase for this battle (neither side is the local human
                // participant) — make sure Ready/Pass are back in the round-loop's own default
                // state regardless of what a previous battle left them as.
                if (readyButton != null)
                    readyButton.gameObject.SetActive(false);
                if (passButton != null)
                    passButton.gameObject.SetActive(true);
            }
            StartFlow();
        }

        private void SetLocalSide(ArmyData army)
        {
            _localArmy = army;
            bool attacker = army == _attacker;
            _localFrontRow = attacker ? BattleGrid.AttackerFrontRow : BattleGrid.DefenderFrontRow;
            _localBackRow = attacker ? BattleGrid.AttackerBackRow : BattleGrid.DefenderBackRow;
        }

        // Only reached once the "Arrange your units" popup's Ok has been clicked — the grid
        // was already showing (see Show), this just unlocks actually dragging things on it.
        private void BeginArrangement()
        {
            _arrangeInteractive = true;
            if (readyButton != null)
                readyButton.interactable = !AiArrangementPending;
            RefreshGrid();
        }

        // Ready: the local side's layout is final (BattleEngine remembers it in ArmyData.
        // SavedArrangement for next time); a human-vs-human fight then arranges the second side.
        private void OnReadyClicked()
        {
            if (!_arranging || !_arrangeInteractive || _localArmy == null || AiArrangementPending
                || _confirmRequested != null || _battleEngine == null || _battleEngine.IsDeployed(_localArmy))
                return;
            _confirmRequested = _localArmy;
        }

        private void OnPassClicked()
        {
            if (_isPresentingAttack || _isAnimatingMove || _currentActingUnit == null) return;
            RequestLocalAction(new BattleInput(BattleInputKind.Pass) { ActorUnitId = _currentActingUnit.RuntimeId });
        }

        private void RefreshTurnOrder()
        {
            var turnOrder = _battleState?.TurnOrder;
            int turnIndex = _turnIndex;
            UnitData current = turnOrder != null && (uint)turnIndex < (uint)turnOrder.Count ? turnOrder[turnIndex] : null;
            if (!_presentationSuppressed)
            {
                using (QueueRefreshMarker.Auto())
                {
                    var round = (Round: _round, Sandstorm: _battleEngine != null && _battleEngine.Rules.Environment.InSandstorm);
                    if (roundText != null && _shownRound != round)
                    {
                        roundText.text = round.Sandstorm ? $"Round {round.Round} · Sandstorm" : $"Round {round.Round}";
                        _shownRound = round;
                    }
                    RevealCurrentTurnIcon(UpdateTurnOrderIcons(turnOrder, turnIndex));
                    ShowUnitDetail(current);
                }
            }
            _currentActingUnit = current;
            // Human-vs-human: the tactic hand and interactive rows follow the acting side.
            if (IsHumanVsHuman && PlayerControlRules.IsDecidedHere(current?.Owner))
            {
                ArmyData actingSide = current.Owner == _attacker?.Owner ? _attacker : _defender;
                if (actingSide != _localArmy) SetLocalSide(actingSide);
                battleHand?.Bind(current.Owner.Tactics);
            }
            RefreshGrid();

            // Pass only ever acts for the CURRENT unit — an AI-owned unit's turn isn't the
            // player's to skip by hand; the AI's own source acts for it (BattleFlowDriver).
            bool isHumanTurn = IsHumanAction(current);
            if (passButton != null)
                passButton.interactable = isHumanTurn;
            ResetIdleTimer();
        }

        private bool UpdateTurnOrderIcons(IReadOnlyList<UnitData> order, int turnIndex)
        {
            if (turnQueueContainer == null || turnQueueIconPrefab == null || order == null) return false;

            bool layoutChanged = false;
            for (int i = 0; i < order.Count; i++)
            {
                UnitData unit = order[i];
                int existing = i;
                while (existing < _queueIcons.Count && _queueIcons[existing].Unit != unit) existing++;

                BattleTurnOrderIconUI icon;
                if (existing < _queueIcons.Count)
                {
                    icon = _queueIcons[existing];
                    if (existing != i)
                    {
                        int sibling = _queueIcons[i].transform.GetSiblingIndex();
                        _queueIcons.RemoveAt(existing);
                        _queueIcons.Insert(i, icon);
                        icon.transform.SetSiblingIndex(sibling);
                        layoutChanged = true;
                    }
                }
                else
                {
                    icon = Instantiate(turnQueueIconPrefab, turnQueueContainer);
                    Game.Audio.SceneUIAudioBinder.BindCreatedRoot(icon);
                    _queueIcons.Insert(i, icon);
                    // Index against the next retained icon so even deferred Destroy leaves
                    // the active icons in model order when several hits resolve in one frame.
                    if (i + 1 < _queueIcons.Count)
                        icon.transform.SetSiblingIndex(_queueIcons[i + 1].transform.GetSiblingIndex());
                    layoutChanged = true;
                }
                Color color = unit.Owner != null ? PlayerColorPalette.Colors[unit.Owner.ColorIndex] : Color.white;
                icon.Setup(unit, ResolveCatalog(unit.Owner)?.logo, color, i == turnIndex);
            }

            for (int i = _queueIcons.Count - 1; i >= order.Count; i--)
            {
                var icon = _queueIcons[i];
                icon.gameObject.SetActive(false);
                Destroy(icon.gameObject);
                _queueIcons.RemoveAt(i);
                layoutChanged = true;
            }
            return layoutChanged;
        }

        // Looks up whichever side `actor` belongs to and fires that side's own hero as the
        // narrating voice (see BattleAiThoughtsUI.Show) — never the acting unit itself.
        // targetName (optional) drops a specific OTHER unit's name into the phrase, if the
        // category has a named variant and the caller has one to give (see
        // BattleAiPhraseBank.GetRandomPhrase) — never the acting unit's own name, that's already
        // implied by whose "voice" is speaking.
        private void ShowAiThought(UnitData actor, AiThoughtCategory category, string targetName = null)
        {
            // Owning army, not grid row — see OwningArmy's own comment. `actor` may have already
            // moved into the opposing side's rows (e.g. mid-melee), so its row is not a reliable
            // stand-in for which army's hero should be "speaking" here.
            ShowArmyThought(_battleState?.OwningArmy(actor), category, targetName);
        }

        // All battle narration uses the same side/voice rules, including fast resolve.
        // Automating the human's actions must not turn that army into the opponent's voice.
        private void ShowArmyThought(ArmyData army, AiThoughtCategory category, string targetName = null)
        {
            if (aiThoughts == null || !aiThoughts.isActiveAndEnabled
                || army?.Owner == null || army.Owner.IsHuman)
                return;
            UnitData sideHero = army.Commander;
            bool terminal = category == AiThoughtCategory.BattleWon || category == AiThoughtCategory.BattleLost;
            aiThoughts.Show(sideHero, BattleAiPhraseBank.GetRandomPhrase(category, targetName, sideHero != null),
                immediate: terminal);
        }

        // Called by OnBattleOutcomeAcknowledged once the outcome popup is dismissed — there's
        // still no separate Quit/Close (see the class comment), this is only ever reached via a
        // battle actually finishing.
        // Everything a battle screen needs torn down to be safe to either close outright (Hide)
        // or immediately reopen fresh (OnBattleOutcomeAcknowledged's own chained-fight case) —
        // factored out because that chained case used to skip all of this: it went straight from
        // the first fight's outcome into a second Show() without ever going through Hide(), so
        // the FIRST battle's grid cells/turn-queue icons/round-start & attack popups stayed
        // exactly as they were, still fully active underneath the second fight (see the user's
        // own report — the debug log confirmed a new battle DID initialize, but visually the old
        // panel's elements were all still on screen). Deliberately does NOT touch _onClosed,
        // cardHand, or rtsCamera — those are either invoked/restored by Hide() itself once, or
        // (for the chained path) must stay in their current "a battle is happening" state since
        // Show() is about to run again immediately after.
        private void ResetBattlePanel()
        {
            CancelFlow();
            CancelMovePresentation();
            CancelAttackPresentation();
            ShowUnitDetail(null);
            // RaiseTheRots-summoned units exist only for the battle that's now tearing down — the
            // engine pulls them out of both armies while the grid and turn order are still valid, so
            // nothing summoned ever survives back onto the strategic map (a finished battle and the
            // retreat path already removed them).
            _battleEngine?.Abandon();

            if (panelRoot != null)
                panelRoot.SetActive(false);
            UIFocusUtility.SetModal(this, null);
            arrangePopup?.Hide();
            roundStartPopup?.Hide();
            attackPopup?.Hide();
            outcomePopup?.Hide();
            UIUtility.DestroyAndClear(_cells, deactivate: true);
            UIUtility.DestroyAndClear(_queueIcons, deactivate: true);
            _shownRound = null;
            if (_battleEngine != null)
            {
                _battleEngine.UnitHealed -= OnUnitHealed;
                _battleEngine.UnitDrilled -= OnUnitDrilled;
            }
            _healEffectStarts.Clear();
            _drillEffectStarts.Clear();
            _battleEngine = null;
            _battleState = null;
            _attackerMarkerAtStart = null;
            _defenderMarkerAtStart = null;
            _currentActingUnit = null;
            _localArmy = null;
            _secondLocalArmy = null;
            _secondSideArranged = false;
            _fastResolve = false;
            _presentationSuppressed = false;
            _unpacedBattleFrameStart = -1f;
            _arranging = false;
            _arrangeInteractive = false;
            _idleTimer = -1f;
            _idleNudgeShown = false;
            aiThoughts?.Clear();
        }

        // Chains into the Fight/Delay popup for the next queued retreat-into-contact (see
        // PerformRetreat), if any — same participants/branch shape as HexSelectionController.
        // Movement.cs's own contact handling for an ordinary strategic move (a hero-only target
        // goes straight to BeginCaptureKillEncounter, anything else opens a fresh Show()). Called
        // from every place in Combat.cs that would otherwise call Hide() outright, so a queued
        // contact always eventually gets its turn no matter which path actually finishes the
        // current encounter — including a SECOND one enqueued while the first was still waiting
        // (see _pendingRetreatContacts' own comment): each Hide() site tries this again once
        // whatever it chained into finishes, so the queue drains one at a time rather than the
        // newest silently replacing the oldest. Returns true if it chained instead — the caller
        // must NOT also call Hide() in that case, a new encounter is opening on top of this one
        // actually closing.
        private bool TryChainPendingRetreatContact()
        {
            if (_pendingRetreatContacts.Count == 0 || battleContactPopup == null)
                return false;
            (HexCoord hex, List<ArmyData> participants) contact = _pendingRetreatContacts.Dequeue();
            // STEALTH-COMBAT-01: this contact was queued back when it was landed on (see
            // PerformRetreat) — possibly while its participants were still hidden — and reveal is
            // deliberately deferred until the queue actually reaches it and it's about to show,
            // not at enqueue time. Right here, immediately before battleContactPopup.Show/direct
            // resolution below. The presentation observer passed in can't just be
            // contact.participants[0].Owner (that's whichever side happened to be the "hunter" —
            // see PerformRetreat's own comment, could just as easily be an AI/Neutral army) —
            // ResolveHumanObserver finds the actual human this encounter should be PRESENTED to
            // (read-only side-list filtering), same reasoning as GameTurnController.
            // ResolveDelayedBattlesThen's own fix for this. Its returned context is also the
            // single source of truth for TargetHeroOnly below — it's computed AFTER reveal, so
            // this never re-derives it separately from stale, possibly-still-hidden data.
            Game.Combat.BattleEncounterContext encounter = Game.Combat.BattleEncounterCoordinator.PrepareCommittedEncounter(
                contact.hex, contact.participants, Game.Combat.BattleEncounterCoordinator.ResolveHumanObserver(contact.participants));
            Action onClosed = _onClosed;

            // Whether an interactive Fight/Delay popup shows at all is decided by who the
            // INITIATOR (the hunter, participants[0] — see PerformRetreat) is, never by whether a
            // human happens to be watching (PresentationObserver can be non-null even when the
            // hunter is AI, e.g. an AI hunter chasing onto a human target's hex — see
            // HexSelectionController.Movement.cs's TryBeginBattleAt for the exact same rule
            // applied to an ordinary strategic move). An AI/Neutral hunter always fights
            // immediately, same "nobody to click a popup" reasoning as everywhere else — this
            // also covers the AI-vs-AI case where PresentationObserver is null entirely.
            ArmyData hunter = contact.participants.Count > 0 ? contact.participants[0] : null;
            if (battleContactPopup != null && hunter?.Owner != null && hunter.Owner.IsHuman)
            {
                battleContactPopup.Show(contact.hex, contact.participants, encounter.PresentationObserver,
                    onFight: fastResolve => ShowEncounter(encounter, onClosed, fastResolve),
                    onDelay: () =>
                    {
                        DelayedBattleRegistry.Add(new PendingBattle { Hex = contact.hex, Participants = contact.participants });
                        // Delaying THIS queued contact doesn't mean the queue is empty — try the
                        // next one before actually closing (same reasoning as every other Hide()
                        // site).
                        if (!TryChainPendingRetreatContact())
                            Hide();
                    });
            }
            else
            {
                ShowEncounter(encounter, onClosed);
            }
            return true;
        }

        internal void CancelForExit()
        {
            _onClosed=null;_screenHandoffPending=false;_pendingRetreatContacts.Clear();ResetBattlePanel();StopAllCoroutines();
        }
        // Online in-place apply (S12; never during a battle — MatchSnapshotApplier.CanApplyInPlace).
        public void ResetForSnapshot() => CancelForExit();
        internal void CloseForMatchEnd()
        {
            _onClosed = null;
            _screenHandoffPending = false;
            _pendingRetreatContacts.Clear();
            Hide();
        }

        public void Hide()
        {
            ResetBattlePanel();
            VisibilityChanged?.Invoke();
            if (_mapChromeTaken)
            {
                _mapChromeTaken = false;
                cardHand?.Show();
                rtsCamera?.SetPanningEnabled(true);
            }

            Action callback = _onClosed;
            _onClosed = null;
            callback?.Invoke();
        }
    }
}


