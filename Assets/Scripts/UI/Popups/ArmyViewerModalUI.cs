using Game.Combat;
using System;
using System.Collections.Generic;
using System.Linq;
using Game.Ai;
using Game.Aviation;
using Game.Cards;
using Game.Core;
using Game.Map;
using Game.Terrain;
using Game.Turns;
using Game.Units;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Game.UI
{
    // The Army Viewer: shows one ArmyData at a time — its unit grid, and either that army's
    // summary stats or (once a card is clicked) one unit's full detail. Every army on the same
    // hex is listed as buttons (armyButtonRow, reusing the same ArmyButtonUI/ArmyButtonRowUI as
    // the hex-side row) so the player can switch which army is shown without closing this, and
    // drag a unit card onto one of those buttons to move it there. Garrison and any player-
    // created army share this exact same modal — only the top-bar context button differs
    // (Create Army for the garrison, Rename otherwise), see OnContextButtonClicked.
    public class ArmyViewerModalUI : MonoBehaviour
    {
        [SerializeField] private GameObject panelRoot;
        [SerializeField] private Vector2 referenceWindowSize = new Vector2(828.32f, 478.32f);
        [SerializeField] private Image factionLogo;
        [SerializeField] private TMP_Text titleText;
        [SerializeField] private Button contextButton;
        [SerializeField] private TMP_Text contextButtonLabel;
        [SerializeField] private Button closeButton;
        [SerializeField] private ArmyButtonRowUI armyButtonRow;
        [SerializeField] private Transform gridContainer;
        // Same GameObject as gridContainer — a separately typed reference purely so
        // TryDropUnit/ResolveGridSlotIndex can read the grid's own cell size/spacing/column
        // count directly instead of duplicating those numbers as separate tunables that could
        // drift out of sync with the actual layout.
        [SerializeField] private GridLayoutGroup grid;
        [SerializeField] private Image detailArt;
        [SerializeField] private TMP_Text detailText;
        // DetailArt > Image_TitleBackground > Text_Title — the shown unit's name (hides with DetailArt).
        [SerializeField] private TMP_Text detailTitleText;
        [SerializeField] private RenameArmyPopupUI renamePopup;
        [SerializeField] private GameConfig gameConfig;
        // Resolved per-owner via ResolveCatalog (GetCatalog(owner.Faction)) rather than a fixed
        // reference — this modal is shared across every player's armies, human or AI, whichever
        // faction each one picked in setup (see CardHandUI's identical per-player resolution).
        [SerializeField] private StartingDeckCatalog startingDeckCatalog;
        [SerializeField] private GameTurnController turnController;
        // Only needed for CreateArmyMarker (a freshly created army needs its own map marker —
        // see Game.Map.ArmyController) and RestackArmiesOn (moving a unit between armies here
        // can flip one empty<->non-empty, changing which marker is visible on the shared hex).
        [SerializeField] private HexSelectionController hexSelectionController;
        // Terrain lookup for ShowArmySummary's own Terrain Def line — same reference
        // HexSelectionController/BattleContactPopupUI already hold, wired separately here since
        // neither exposes it publicly.
        [SerializeField] private HexMap map;

        // Read by ArmyUnitCardUI (via the modal reference it already keeps) for
        // GameConfig.FormatAbilities — see ShowUnitDetail for this modal's own use of it.
        public GameConfig GameConfig => gameConfig;

        // Terrain + Base-building defense bonus this army's own hex grants right now — same
        // lookup as ShowArmySummary's own Terrain Def/Construction Def lines, just as one number
        // for per-unit card display (see ArmyUnitCardUI.RefreshStatsRow). Every member of
        // _currentArmy shares this same hex, so it's one value for the whole grid, not per-unit.
        // Weather applied: a sandstorm on the army's hex zeroes this bonus (BattleEnvironment.HexDefense),
        // exactly as a battle on this hex would. A last-seen snapshot keeps its recorded clear-weather
        // bonus; the storm is the current one on that hex (storms are shown on the map to everyone).
        public int CurrentArmyDefenseBonus =>
            _currentArmy == null || AviationRules.IsAirArmy(_currentArmy)
                ? 0
                : _currentArmy.VisualSnapshotDefenseBonus is int recorded
                    ? CurrentArmyEnvironment.HexDefense(recorded, 0)
                    : Mathf.RoundToInt(WorthIt.HexDefenseBonus(_currentArmy.Hex, map, _currentArmy.Owner));

        // The weather a battle on this army's hex would be fought in (sandstorm: hex defence 0,
        // every unit's attack Range -1, never below 1).
        public BattleEnvironment CurrentArmyEnvironment =>
            _currentArmy == null ? BattleEnvironment.Clear : BattleEnvironment.At(_currentArmy.Hex, map);

        public int CurrentArmyAttackRange(UnitData unit) =>
            unit == null ? 0 : CurrentArmyEnvironment.AttackRange(unit.Range);

        private readonly List<ArmyUnitCardUI> _cards = new List<ArmyUnitCardUI>();
        private ArmyData _currentArmy;
        // Set by ShowReadOnly (an enemy army, clicked for inspection only) vs. Show (the
        // player's own) — read by ArmyUnitCardUI to refuse starting a drag at all (no reorder,
        // no moving a unit into another army), and by RefreshTitle to hide the context button
        // (no Create Army / Rename on someone else's army). Detail-click (ShowUnitDetail) stays
        // available either way — inspecting stats is never blocked, only mutating actions are.
        private bool _readOnly;
        // Set by ShowLocked (a battle popup's own "browse this army" click — see
        // BattleContactPopupUI/BattleSideArmyListUI) — hides the button row entirely (including
        // its own scroll arrows), on top of everything _readOnly already blocks. Neither side of
        // a battle should be able to jump to a DIFFERENT one of that owner's armies from inside
        // this view — the battle popup's own side columns are the only way to pick which army to
        // inspect there.
        private bool _hideArmySwitcher;
        // Set by the ShowLocked(army, observer) overload — the encounter's own PresentationObserver
        // (see BattleEncounterContext), NOT necessarily VisionSystem.CurrentViewer. In a hot-seat
        // delayed battle the global viewer can already belong to a different human than whoever
        // this modal is actually being shown to (see BattleContactPopupUI's own side-list filter,
        // which has the same problem and the same fix). Null whenever this modal was opened via
        // any other Show* path — VisibleMembers falls back to VisionSystem.CurrentViewer then,
        // same as before this field existed.
        private Game.Players.PlayerSetupData _readOnlyObserver;
        // Display-only siblings captured in the same last-seen hex. Unlike a live read-only
        // view these must never query ArmyRegistry, which may already contain newer hidden data.
        private IReadOnlyList<ArmyData> _snapshotSiblings;
        private Canvas _canvas;
        private ScrollRect tutorialScroll;
        private ScrollRect detailScroll;
        private Vector3 lastWindowWorldScale;
        // Live drag-reorder state (see BeginReorderPreview/PreviewReorder/TryDropUnit) — a
        // scratch copy of _currentArmy.Members that's live-reordered as the card moves, so the
        // rest of the grid visibly makes room for it before the drop, the same way CardHandUI's
        // hand does. _currentArmy.Members itself is never touched until the drop actually
        // commits, so an aborted/invalid drag has nothing to undo.
        private ArmyUnitCardUI _draggingCard;
        private UnitData _selectedUnit;
        private List<UnitData> _dragPreviewOrder;

        public bool IsShowing => panelRoot != null && panelRoot.activeSelf;

        // Raised whenever this modal actually closes (ESC, the close button, or code calling
        // Hide() directly) — HexSelectionController uses this to refresh the hex-side button
        // row/info panel for whichever hex is still selected, since an army created or renamed
        // from inside this modal wouldn't otherwise show up there until the player re-clicked
        // the hex (map input, and so the button row's own hex, is locked out the whole time this
        // is open — see HexSelectionController.IsInputAllowed).
        public event Action Closed;
        // Captured before Hide clears _currentArmy, so HexSelectionController can restore the
        // exact named army the player last viewed. Garrisons and read-only armies deliberately
        // leave this null: neither is a move-order selection.
        public ArmyData LastClosedSelectableArmy { get; private set; }

        // Lets GameTurnController react to this modal (or its nested rename popup) opening/
        // closing instead of polling IsShowing/IsRenamePopupShowing every frame (see
        // GameTurnController.InputBlocked/CardDraggingBlocked). Fired from ActivatePanel/Hide
        // for this modal's own visibility, and relayed from renamePopup.VisibilityChanged (see
        // Awake) since CardDraggingBlocked cares about that too.
        public event Action VisibilityChanged;

        // Read by GameTurnController.CardDraggingBlocked — renaming needs card dragging (and,
        // via RtsCameraController/UIFocusUtility, WASD camera panning) switched off for its
        // duration, unlike the rest of this modal which deliberately leaves card dragging on
        // (see CardHandUI.TryDeployIntoArmyModal).
        public bool HasPendingCardOperation => _draggingCard != null;
        public bool HasPendingRename => renamePopup != null && renamePopup.HasPendingDecision;
        public bool IsRenamePopupShowing => renamePopup != null && renamePopup.IsShowing;

        // Whichever army this is currently displaying — CardHandUI reads this to know which
        // army a dropped Unit/Hero card should join (see TryDeployIntoArmyModal).
        public ArmyData CurrentArmy => _currentArmy;

        internal Button TutorialCreateArmyButton => contextButton;
        internal bool CanOfferCreateArmyTutorial => IsShowing && !IsReadOnly && !_hideArmySwitcher
            && _currentArmy?.Owner != null && _currentArmy.Owner.IsHuman && !_currentArmy.IsCarrierContainer
            && (_currentArmy.IsGarrison || _currentArmy.IsAirfield)
            && ResolveCatalog(_currentArmy.Owner) != null
            && turnController != null && turnController.CurrentPlayer == _currentArmy.Owner
            && turnController.TurnConfirmed && !IsRenamePopupShowing
            && _draggingCard == null
            && PlayerRootRegistry.FindFor(_currentArmy.Owner)?.CanSpendActionPoints(ArmyActions.CreateArmyApCost) == true;

        // True while showing someone else's army (see ShowReadOnly) — read by ArmyUnitCardUI to
        // block dragging entirely. Also true, regardless of how this modal was opened, whenever
        // the army currently on screen is a Prison (see ArmyData.IsPrison) — its captured heroes
        // "just lie there" per the user's own spec, not draggable/interactable even from the
        // owner's own otherwise-editable modal session.
        public bool IsReadOnly => _readOnly || (_currentArmy != null && _currentArmy.IsPrison);

        private bool TutorialArmyReady => IsShowing && !IsReadOnly && !_hideArmySwitcher
            && !IsRenamePopupShowing && _draggingCard == null
            && Game.Players.LocalSeat.Is(_currentArmy?.Owner)
            && TutorialHintController.HandInteractionReady;

        internal void RefreshContextTutorials()
        {
            TutorialHintController.Withdraw(TutorialHintId.TransferUnit);
            TutorialHintController.Withdraw(TutorialHintId.Repair);
            if (!TutorialArmyReady || _currentArmy == null) return;
            var source = _currentArmy;
            if (!TutorialHintProgress.HasSeen(TutorialHintId.TransferUnit) && armyButtonRow != null)
            {
                foreach (var button in armyButtonRow.Buttons)
                {
                    var target = button != null ? button.Army : null;
                    if (target == null || target == source || target.Owner != source.Owner
                        || !target.Hex.Equals(source.Hex)) continue;
                    var unit = source.Members.FirstOrDefault(u => ArmyActions.CanTransferMember(u, source, target, out _));
                    if (unit == null) continue;
                    TutorialHintController.Offer(TutorialHintId.TransferUnit, button.RectTransform,
                        () => this != null && TutorialArmyReady && _currentArmy == source
                            && button != null && button.Army == target
                            && ArmyRegistry.IsRegistered(source) && ArmyRegistry.IsRegistered(target)
                            && ArmyActions.CanTransferMember(unit, source, target, out _));
                    break;
                }
            }
            if (TutorialHintProgress.HasSeen(TutorialHintId.Repair)) return;
            foreach (var card in _cards)
            {
                var unit = card != null ? card.Unit : null;
                if (!CanOfferRepairTutorial(unit)
                    || !TutorialHintController.TargetIsVisible(card.transform as RectTransform)) continue;
                TutorialHintController.Offer(TutorialHintId.Repair, card.transform as RectTransform,
                    () => this != null && TutorialArmyReady && _currentArmy == source
                        && card != null && card.Unit == unit && CanOfferRepairTutorial(unit));
                break;
            }
        }

        private bool CanOfferRepairTutorial(UnitData unit)
        {
            var root = PlayerRootRegistry.FindFor(_currentArmy?.Owner);
            // Never initialize/randomize repair costs while querying tutorial availability.
            return unit != null && CanRepairUnit(unit) && unit.RepairResourceCost != null
                && root != null && root.CanSpendActionPoints(UnitRepair.ApCost(unit))
                && unit.RepairResourceCost.CanAfford(root);
        }

        // Hit-test used by CardHandUI while a card is being dragged, to tell "dropped on the
        // modal" apart from "dropped on the map behind it" — screenPosition is raw mouse/pointer
        // screen coordinates, same convention as HexSelectionController.RaycastHex.
        public bool ContainsScreenPoint(Vector2 screenPosition)
        {
            if (!IsShowing || panelRoot == null)
                return false;
            return RectTransformUtility.RectangleContainsScreenPoint((RectTransform)panelRoot.transform, screenPosition, ResolveEventCamera());
        }

        // null for a Screen Space - Overlay canvas (the norm here), the canvas's own camera
        // otherwise — same resolution rule RectTransformUtility's screen-point checks need,
        // shared by both call sites below instead of repeating the ternary in each.
        private Camera ResolveEventCamera()
        {
            return _canvas != null && _canvas.renderMode != RenderMode.ScreenSpaceOverlay ? _canvas.worldCamera : null;
        }

        // Called by CardHandUI after successfully deploying a card straight into _currentArmy
        // from outside (see TryDeployIntoArmyModal) — the grid/summary need to reflect the new
        // member without disturbing anything else about the currently open view.
        public void RefreshAfterExternalDeploy()
        {
            RefreshGrid();
            ShowUnitDetail(_selectedUnit);
        }

        // Set once by CardHandUI.Awake — lets a unit card's own click route into an in-progress
        // equipment attach (see CardHandUI's attach mode) without every ArmyUnitCardUI prefab
        // carrying its own hand reference.
        private CardHandUI _cardHand;
        public void SetCardHand(CardHandUI hand) => _cardHand = hand;

        // Called by ArmyUnitCardUI on a left click. True = the click was consumed by an
        // equipment attach in progress (so the card should NOT also open its detail view).
        public bool TryConsumeAttachClick(UnitData unit)
        {
            if (_cardHand == null || !_cardHand.IsAttachMode)
                return false;
            bool handled = _cardHand.TryAttachToUnit(unit);
            // The unit's ability list / stats may have changed — refresh both the grid card and
            // the detail panel for it.
            RefreshGrid();
            ShowUnitDetail(unit);
            return handled;
        }

        // Called by ArmyUnitCardUI on a right click (and from Update's Esc handling). True = an
        // attach was pending and has been cancelled (so the right click did something).
        public bool TryCancelAttach()
        {
            if (_cardHand == null || !_cardHand.IsAttachMode)
                return false;
            _cardHand.CancelAttachMode();
            return true;
        }

        private void Awake()
        {
            armyButtonRow?.SetMaxVisible(8);
            _canvas = GetComponentInParent<Canvas>();
            EnsureDetailScroll();
            tutorialScroll = gridContainer != null ? gridContainer.GetComponentInParent<ScrollRect>() : null;
            if (tutorialScroll != null) tutorialScroll.onValueChanged.AddListener(OnTutorialScroll);
            if (closeButton != null)
                closeButton.onClick.AddListener(Hide);
            if (contextButton != null)
                contextButton.onClick.AddListener(OnContextButtonClicked);
            if (renamePopup != null)
                renamePopup.VisibilityChanged += () => VisibilityChanged?.Invoke();
        }

        private void EnsureDetailScroll() =>
            detailScroll = UIUtility.EnsureDetailScroll(detailText, "ArmyDetailViewport");

        private void ResetDetailScroll() => UIUtility.ResetDetailScroll(detailScroll);

        private void OnTutorialScroll(Vector2 position) => TutorialHintController.Invalidate();

        private void OnEnable() => UIFocusUtility.BlockingChanged += CancelCoveredDrag;

        private void OnDisable()
        {
            UIFocusUtility.BlockingChanged -= CancelCoveredDrag;
            UIFocusUtility.SetModal(this, null);
            CancelCoveredDrag();
        }

        private void CancelCoveredDrag()
        {
            if (_dragPreviewOrder == null) return;
            CancelReorderPreview();
            foreach (var card in _cards) card.CancelDrag();
        }

        private void OnDestroy()
        {
            if (tutorialScroll != null) tutorialScroll.onValueChanged.RemoveListener(OnTutorialScroll);
        }

        public void Show(ArmyData army)
        {
            LastClosedSelectableArmy = null;
            _readOnly = false;
            _hideArmySwitcher = false;
            _snapshotSiblings = null;
            _readOnlyObserver = null;
            ActivatePanel();
            SwitchTo(army);
        }

        // A precise click on another player's army marker (see
        // HexSelectionController.TryHandleArmyMarkerClick) opens the exact same modal, but
        // inspection-only — no reorder/move-between-armies drag, no Create Army/Rename. Switching
        // between that SAME owner's other armies sharing the hex (see RefreshButtonRow) still
        // works, since that's just picking which of their armies to look at, not an action.
        public void ShowReadOnly(ArmyData army)
        {
            LastClosedSelectableArmy = null;
            _readOnly = true;
            _hideArmySwitcher = false;
            _snapshotSiblings = null;
            _readOnlyObserver = null;
            ActivatePanel();
            SwitchTo(army);
        }

        public void ShowLastSeen(ArmyData army, IReadOnlyList<ArmyData> siblings)
        {
            LastClosedSelectableArmy = null;
            _readOnly = true;
            _hideArmySwitcher = false;
            _snapshotSiblings = siblings;
            _readOnlyObserver = null;
            ActivatePanel();
            SwitchTo(army);
        }

        // Opened from a battle popup's own side columns (see BattleContactPopupUI) — for either
        // side's army, own or enemy alike. Same restrictions as ShowReadOnly (no drag, no
        // Create Army/Rename), PLUS the button row itself is hidden — nothing here should let
        // the player wander off to inspect a DIFFERENT one of that owner's armies; that's the
        // battle popup's own side list's job, not this modal's.
        // `observer` is an explicit read-only observer — see _readOnlyObserver's own comment for
        // why the caller can't just rely on VisionSystem.CurrentViewer here: in a hot-seat delayed
        // battle the global viewer and this encounter's PresentationObserver can be two different
        // humans. Passing null falls back to VisionSystem.CurrentViewer in VisibleMembers.
        public void ShowLocked(ArmyData army, Game.Players.PlayerSetupData observer)
        {
            LastClosedSelectableArmy = null;
            _readOnly = true;
            _hideArmySwitcher = true;
            _snapshotSiblings = null;
            _readOnlyObserver = observer;
            ActivatePanel();
            SwitchTo(army);
        }

        // Shared by every Show* variant — SetAsLastSibling matters when this is opened from
        // ON TOP of another already-open panel (e.g. BattleContactPopupUI's own side lists via
        // ShowLocked): sibling order is draw order on this project's single shared Canvas, and
        // this panel was added to the scene before those newer ones, so without forcing it back
        // to the end of the list it would render BEHIND whatever's already showing instead of
        // over it.
        private void ActivatePanel()
        {
            if (panelRoot == null)
                return;
            panelRoot.SetActive(true);
            UIUtility.FitPanelToAnchors(panelRoot.transform as RectTransform, referenceWindowSize);
            panelRoot.transform.SetAsLastSibling();
            UIFocusUtility.SetModal(this, panelRoot, ModalBlock.Viewer);
            VisibilityChanged?.Invoke();
        }

        public void Hide()
        {
            bool wasShowing = IsShowing;
            ArmyData closingArmy = _currentArmy;
            LastClosedSelectableArmy = !_readOnly && closingArmy != null && !closingArmy.IsGarrison
                && !closingArmy.IsAirfield && !closingArmy.IsPrison
                && closingArmy.Members.Count > 0 ? closingArmy : null;
            if (panelRoot != null)
                panelRoot.SetActive(false);
                UIFocusUtility.SetModal(this, null);
            if (renamePopup != null)
                renamePopup.Hide();
            if (armyButtonRow != null)
                armyButtonRow.Hide();
            ClearGrid();

            _currentArmy = null;
            _selectedUnit = null;
            _readOnly = false;
            _hideArmySwitcher = false;
            _snapshotSiblings = null;
            _readOnlyObserver = null;
            if (wasShowing)
            {
                Closed?.Invoke();
                VisibilityChanged?.Invoke();
            }
        }

        private void LateUpdate()
        {
            if (!IsShowing) return;
            bool changed = UIUtility.FitPanelToAnchors(panelRoot.transform as RectTransform, referenceWindowSize);
            Vector3 worldScale = panelRoot.transform.lossyScale;
            if (!changed && worldScale == lastWindowWorldScale) return;
            lastWindowWorldScale = worldScale;
            // A changed window scale invalidates a carried card's screen-space gesture.
            // Keep the roster untouched and return every visual to its real slot.
            ClearReorderPreview();
            for (int i = 0; i < _cards.Count; i++)
            {
                _cards[i].CancelDrag();
                _cards[i].SetSlot(SlotPosition(i), animated: false);
            }
            FitGridContent(_cards.Count);
        }

        // ESC closes the rename popup first if it's open (matching a Cancel button, which it
        // doesn't otherwise have), and the whole modal on a second press — never both actions
        // on the same keypress.
        private void Update()
        {
            if (!IsShowing || !UIFocusUtility.WasEscapePressed(this))
                return;

            // Esc cancels an in-progress equipment attach before it does anything to this modal.
            if (TryCancelAttach())
                return;

            Hide();
        }

        // Called both by the in-modal army-button row (switching view without closing) and by
        // CreateArmy (jump straight to the freshly created army).
        public void SwitchTo(ArmyData army)
        {
            TutorialHintController.Invalidate();
            _currentArmy = army;
            _selectedUnit = null;
            if (tutorialScroll != null) { tutorialScroll.StopMovement(); tutorialScroll.verticalNormalizedPosition = 1f; }
            RefreshTitle();
            RefreshButtonRow();
            RefreshGrid();
            ShowArmySummary();
        }

        public void ShowUnitDetail(UnitData unit)
        {
            if (unit == null)
            {
                ShowArmySummary();
                return;
            }

            SetSelectedUnit(unit);
            ResetDetailScroll();
            if (detailArt != null)
            {
                detailArt.sprite = unit.DetailArt;
                detailArt.gameObject.SetActive(true);
            }
            if (detailTitleText != null)
                detailTitleText.text = unit.Name;
            if (detailText != null)
            {
                // Every stat the unit actually has, in one place — Activation cost is
                // deliberately left out (it's an army-level cost paid once per turn, not really
                // "this unit's own stat"); Command Rating only means anything for a hero (see
                // ArmyData.Capacity), so it's skipped entirely for a plain unit rather than
                // showing a meaningless number.
                // Defense includes this army's own terrain/Base-building bonus — same figure it
                // would actually defend with if attacked on this hex right now (see
                // CurrentArmyDefenseBonus's own comment).
                // Range is the one this unit would attack with on this hex (sandstorm -1) — the
                // battle's final values, same as the battle screen's detail.
                detailText.text = UnitDetailFormatter.Format(unit, gameConfig, CurrentArmyDefenseBonus,
                    CurrentArmyAttackRange(unit), includeName: detailTitleText == null);
            }
        }

        // Read by ArmyUnitCardUI.OnPointerEnter to decide whether to reveal its own Repair
        // button — read-only view (someone else's army) never offers it, same as dragging.
        public bool CanRepairUnit(UnitData unit) =>
            !IsReadOnly && UnitRepair.CanRepair(unit, _currentArmy);

        // Called by ArmyUnitCardUI's Repair button — same "afford-check, hint-on-fail, spend,
        // refresh" shape as BaseViewerModalUI.UpgradeBase/RepairBase, except the actual spend+heal
        // transaction lives in UnitRepair.TryRepair, shared with Phase-B AI maintenance.
        public void RepairUnit(UnitData unit)
        {
            if (!CanRepairUnit(unit))
                return;
            PlayerRoot root = PlayerRootRegistry.FindFor(_currentArmy.Owner);
            if (!UnitRepair.TryRepair(unit, _currentArmy.Hex, root, out string failReason))
            {
                turnController?.ShowSpawnHint(failReason);
                return;
            }
            TutorialHintController.Learned(TutorialHintId.Repair);
            RefreshGrid();
            ShowUnitDetail(unit);
        }

        // Individual stealth actions (see Game.Map.StealthSystem) — same "query gates a
        // hover button, action spends + refreshes" shape as CanRepairUnit/RepairUnit above.
        // Entering costs 1 AP per unit; a voluntary exit by the owner is free. Only ever the
        // owner's own army (never IsReadOnly), and only a unit carrying a StealthN ability.

        public bool CanEnterStealthUnit(UnitData unit)
        {
            if (IsReadOnly || _currentArmy == null)
                return false;
            PlayerRoot root = PlayerRootRegistry.FindFor(_currentArmy.Owner);
            return Game.Map.StealthSystem.CanPayToEnterStealth(unit, root);
        }

        public bool CanExitStealthUnit(UnitData unit)
            => !IsReadOnly && _currentArmy != null && unit != null && unit.IsHidden;

        public void EnterStealthUnit(UnitData unit)
        {
            if (IsReadOnly || _currentArmy == null)
                return;
            PlayerRoot root = PlayerRootRegistry.FindFor(_currentArmy.Owner);
            if (!Game.Map.StealthSystem.TryEnterStealth(unit, root))
                return;
            // Trigger C — a hidden unit's state changed via the shared hex action menu; the
            // action here is not a move, so re-check detection now (design §3.C).
            Game.Map.StealthSystem.RunChecksAfterHiddenUnitAction(unit, _currentArmy.Hex, _currentArmy.Owner);
            RefreshGrid();
            ShowUnitDetail(unit);
        }

        public void ExitStealthUnit(UnitData unit)
        {
            if (!CanExitStealthUnit(unit))
                return;
            Game.Map.StealthSystem.ExitStealth(unit);
            RefreshGrid();
            ShowUnitDetail(unit);
        }

        // Called by ArmyUnitCardUI.OnBeginDrag, before the card starts following the pointer —
        // snapshots the current roster order as the scratch list PreviewReorder live-edits, so
        // dragging can show the eventual result without touching _currentArmy.Members until the
        // drop actually commits (see TryDropUnit).
        public void BeginReorderPreview(ArmyUnitCardUI card)
        {
            if (_currentArmy == null || card == null || card.Unit == null)
                return;
            _draggingCard = card;
            _dragPreviewOrder = new List<UnitData>(_currentArmy.Members);
        }

        // Called by ArmyUnitCardUI.OnDrag every time the card moves — re-sorts the scratch
        // order to match wherever it's currently hovering (same live-reorder idea as
        // CardHandUI.PreviewDrag for the hand) and slides every OTHER card to its new slot to
        // match (see RepositionNonDraggedCards). The dragged card's own position is left alone
        // — it's following the pointer directly (see OnDrag).
        public void PreviewReorder(ArmyUnitCardUI card, Vector2 screenPosition)
        {
            if (_dragPreviewOrder == null || card != _draggingCard || card.Unit == null)
                return;

            int? slotIndex = ResolveGridSlotIndex(screenPosition);
            if (!slotIndex.HasValue)
                return;

            int currentIndex = _dragPreviewOrder.IndexOf(card.Unit);
            if (currentIndex < 0)
                return;

            int targetIndex = ClampForHeroOrder(_dragPreviewOrder, card.Unit, slotIndex.Value);
            if (targetIndex == currentIndex)
                return;

            var candidate = new List<UnitData>(_dragPreviewOrder);
            candidate.RemoveAt(currentIndex);
            candidate.Insert(targetIndex, card.Unit);

            if (!ArmyActions.CanReorderMembers(_currentArmy, candidate, out _)) return;
            _dragPreviewOrder = candidate;
            RepositionNonDraggedCards();
        }

        // Slides every OTHER card to the slot position matching _dragPreviewOrder — each card
        // keeps showing its own original content the whole time (never relabelled), it just
        // animates to a new position, exactly like CardHandUI's own hand reorder. A card whose
        // slot hasn't changed gets a no-op call (SetSlot's own "did this actually move" guard
        // skips restarting its animation).
        //
        // A member's slot is simply its own index within _dragPreviewOrder — NOT its index
        // among "everyone but the dragged unit" (that was the earlier, broken version: it
        // always renumbered every other card into one contiguous block starting at 0,
        // regardless of where the dragged unit's target slot actually was, so cards past that
        // point never moved back when the drag returned toward its start — the dragged unit's
        // own slot just needs to stay empty while it's not there, not have everyone else
        // collapse around it). RemoveAt+Insert in PreviewReorder already leaves every other
        // member sitting at exactly the index it should visually occupy; this only needs to
        // read that back. An empty capacity placeholder (Unit == null) never appears in
        // _dragPreviewOrder at all and never moves — it stays at its own fixed doc-order index,
        // which for a placeholder is already its permanent slot beyond the last member.
        private void RepositionNonDraggedCards()
        {
            for (int i = 0; i < _cards.Count; i++)
            {
                ArmyUnitCardUI c = _cards[i];
                if (c == _draggingCard)
                    continue;
                int slot = c.Unit != null ? _dragPreviewOrder.IndexOf(c.Unit) : i;
                c.SetSlot(SlotPosition(slot), animated: true);
            }
        }

        // A rejected drop snaps the dragged card back in ArmyUnitCardUI.OnEndDrag, but every
        // OTHER card has already had its home slot changed by RepositionNonDraggedCards. Put
        // those cards back against the real roster before discarding the scratch order, or the
        // preview layout survives visually even though no reorder was committed.
        private void CancelReorderPreview()
        {
            if (_currentArmy != null)
            {
                for (int i = 0; i < _cards.Count; i++)
                {
                    ArmyUnitCardUI c = _cards[i];
                    if (c == _draggingCard)
                        continue;
                    int slot = c.Unit != null ? _currentArmy.Members.IndexOf(c.Unit) : i;
                    if (slot >= 0)
                        c.SetSlot(SlotPosition(slot), animated: true);
                }
            }

            ClearReorderPreview();
        }

        private void ClearReorderPreview()
        {
            TutorialHintController.Invalidate();
            _draggingCard = null;
            _dragPreviewOrder = null;
        }

        // Inverse of ResolveGridSlotIndex, using the same row-major top-left convention (see
        // the GridLayoutGroup this reads its metrics from: StartCorner UpperLeft, StartAxis
        // Horizontal) — the actual position driver now that every card's LayoutElement is
        // permanently ignoreLayout (see ArmyUnitCardUI). Matches what GridLayoutGroup itself
        // would have produced for a top-left-anchored/pivoted child, so switching between "no
        // drag happening" (this) and "mid-drag" (RepositionNonDraggedCards, same formula) never
        // visibly jumps.
        private Vector2 SlotPosition(int index)
        {
            int columns = grid != null ? Mathf.Max(1, grid.constraintCount) : 1;
            int col = index % columns;
            int row = index / columns;
            Vector2 cellSize = grid != null ? grid.cellSize : Vector2.zero;
            Vector2 spacing = grid != null ? grid.spacing : Vector2.zero;
            RectOffset padding = grid != null ? grid.padding : null;
            float left = padding != null ? padding.left : 0f;
            float top = padding != null ? padding.top : 0f;
            float x = left + col * (cellSize.x + spacing.x);
            float y = -(top + row * (cellSize.y + spacing.y));
            return new Vector2(x, y);
        }

        // Heroes are always a contiguous prefix of the roster (see ArmyData.AddMemberSorted) —
        // dragging must never break that: a hero can only land among the OTHER heroes, and a
        // regular unit can only land after all of them. `order` still contains `dragged` at its
        // current position; the clamp is computed against everyone else's counts.
        private static int ClampForHeroOrder(List<UnitData> order, UnitData dragged, int rawTarget)
        {
            int maxIndex = order.Count - 1; // after the eventual RemoveAt, Count-1 slots remain
            int heroCountExcludingDragged = order.Count(u => u != dragged && u.IsHero);
            int clamped = Mathf.Clamp(rawTarget, 0, maxIndex);
            return dragged.IsHero ? Mathf.Min(clamped, heroCountExcludingDragged) : Mathf.Max(clamped, heroCountExcludingDragged);
        }

        // Called by ArmyUnitCardUI.OnEndDrag. Two things a drop can mean: dropped on another
        // army's button (moves the unit there — checks capacity), or dropped back within the
        // grid itself (commits whatever order PreviewReorder last showed — see
        // BeginReorderPreview). Returns false for every rejected drop (same army, failed
        // transfer, or outside the grid): CancelReorderPreview restores the other cards, while
        // ArmyUnitCardUI.OnEndDrag snaps the dragged one back to where it was picked up.
        public bool TryDropUnit(ArmyUnitCardUI card, Vector2 screenPosition)
        {
            // A pointer captured before opening the game menu still receives EndDrag.
            if (UIFocusUtility.IsGameplayInputBlocked)
            {
                CancelReorderPreview();
                return false;
            }
            if (_currentArmy == null || card == null || card.Unit == null)
            {
                CancelReorderPreview();
                return false;
            }

            ArmyButtonUI targetButton = FindButtonAt(screenPosition);
            if (targetButton != null)
            {
                ArmyData target = targetButton.Army;
                if (target == null || target == _currentArmy)
                {
                    CancelReorderPreview();
                    return false;
                }

                // Same rule Game.Ai.AiManagementPlanner-driven moves use (garrison overflow
                // splits, lone-army consolidation) — pulled into ArmyActions so both this drag-
                // drop and the AI go through one shared implementation of the capacity/orphan/AP
                // rules instead of two.
                if (!ArmyActions.TransferMember(card.Unit, _currentArmy, target, hexSelectionController, out string failReason))
                {
                    turnController?.ShowSpawnHint(failReason);
                    CancelReorderPreview();
                    return false;
                }

                TutorialHintController.Learned(TutorialHintId.TransferUnit);
                ClearReorderPreview();

                // _currentArmy may have just lost its last member. It stays an empty army the
                // player can refill this turn; HexSelectionController.DisbandEmptyArmiesOf removes
                // it at the end of the turn if it is still empty.
                RefreshGrid();
                ShowUnitDetail(_selectedUnit);
                return true;
            }

            // A live preview may have been produced earlier in the drag, but it only becomes a
            // real reorder when the pointer is released inside the grid. Releasing elsewhere
            // cancels that preview instead of silently committing its last hovered slot.
            List<UnitData> previewOrder = card == _draggingCard ? _dragPreviewOrder : null;
            if (previewOrder == null || !ResolveGridSlotIndex(screenPosition).HasValue)
            {
                CancelReorderPreview();
                return false;
            }

            ClearReorderPreview();
            bool reordered = ArmyActions.ReorderMembers(_currentArmy, previewOrder, out string reason);
            if (!reordered && !string.IsNullOrEmpty(reason)) turnController?.ShowSpawnHint(reason);
            RefreshGrid(); return reordered;
        }

        private ArmyButtonUI FindButtonAt(Vector2 screenPosition)
        {
            if (armyButtonRow == null)
                return null;

            Camera cam = ResolveEventCamera();
            foreach (ArmyButtonUI button in armyButtonRow.Buttons)
                if (button != null && RectTransformUtility.RectangleContainsScreenPoint(button.RectTransform, screenPosition, cam))
                    return button;
            return null;
        }

        // Converts a drop's screen position into a flat slot index (row-major, matching
        // GridLayoutGroup's own default StartCorner/StartAxis) within the grid — null if the
        // drop landed outside the grid's rect entirely, so callers can tell "not a reorder"
        // apart from "reorder to slot 0".
        private int? ResolveGridSlotIndex(Vector2 screenPosition)
        {
            if (grid == null)
                return null;

            var gridRect = (RectTransform)grid.transform;
            ScrollRect scroll = gridRect.GetComponentInParent<ScrollRect>();
            if (scroll != null && scroll.content == gridRect && scroll.viewport != null &&
                !RectTransformUtility.RectangleContainsScreenPoint(scroll.viewport, screenPosition, ResolveEventCamera()))
                return null;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(gridRect, screenPosition, ResolveEventCamera(), out Vector2 local))
                return null;

            Rect rect = gridRect.rect;
            float x = local.x - rect.xMin;
            float y = rect.yMax - local.y;
            if (x < 0f || y < 0f || x >= rect.width || y >= rect.height)
                return null;

            int columns = Mathf.Max(1, grid.constraintCount);
            int col = Mathf.Clamp(Mathf.FloorToInt(x / (grid.cellSize.x + grid.spacing.x)), 0, columns - 1);
            int row = Mathf.Max(0, Mathf.FloorToInt(y / (grid.cellSize.y + grid.spacing.y)));
            return row * columns + col;
        }

        // Owner is null for Neutral (see GameTurnController.ReplenishMoveForOwner's own
        // comment) and for a read-only view of an army whose owner hasn't loaded a deck —
        // callers fall back to null/empty in either case rather than guessing a faction.
        private FactionCardCatalog ResolveCatalog(Game.Players.PlayerSetupData owner) =>
            owner != null && startingDeckCatalog != null ? startingDeckCatalog.GetCatalog(owner.Faction) : null;

        private void RefreshTitle()
        {
            FactionCardCatalog catalog = _currentArmy != null ? ResolveCatalog(_currentArmy.Owner) : null;
            if (factionLogo != null)
            {
                factionLogo.sprite = catalog != null ? catalog.logo : null;
                factionLogo.gameObject.SetActive(factionLogo.sprite != null);
            }
            if (titleText != null)
            {
                string armyName = _currentArmy != null ? _currentArmy.Name : string.Empty;
                // Neutral has no faction catalog to speak of — say "Neutral" instead of reading
                // one, same as before.
                string prefix;
                if (_currentArmy != null && _currentArmy.Owner == null)
                {
                    prefix = "Neutral";
                }
                else
                {
                    string factionName = catalog != null ? catalog.displayName : string.Empty;
                    string playerName = _currentArmy?.Owner != null ? _currentArmy.Owner.Nickname : string.Empty;
                    prefix = string.Join(" - ", new[] { factionName, playerName }.Where(s => !string.IsNullOrEmpty(s)));
                }
                titleText.text = string.IsNullOrEmpty(armyName) ? prefix : $"{prefix} - <b>{armyName}</b>";
            }
            if (contextButtonLabel != null)
                contextButtonLabel.text = _currentArmy?.IsCarrierContainer == true
                    ? (_currentArmy.IsAirfield ? "Air Wing" : "Airfield")
                    : _currentArmy != null && (_currentArmy.IsGarrison || _currentArmy.IsAirfield)
                    ? $"Create Army ({ArmyActions.CreateArmyApCost} AP)" : "Rename";
            // No administrative actions on someone else's army — Create Army/Rename both
            // mutate it (see OnContextButtonClicked) — nor on a Prison, even the owner's own.
            if (contextButton != null)
                contextButton.gameObject.SetActive(!IsReadOnly);
        }

        // Only the CURRENT army's own owner's other armies on the same hex — not everyone else
        // sharing it too (an enemy locked in combat there, say). Switching is "look at a
        // different one of THIS army's siblings", not a way to wander into someone else's roster
        // through the back door.
        private void RefreshButtonRow()
        {
            TutorialHintController.Invalidate();
            if (armyButtonRow == null || _currentArmy == null)
                return;
            if (_hideArmySwitcher)
            {
                armyButtonRow.Hide();
                return;
            }
            if (_snapshotSiblings != null)
            {
                armyButtonRow.Show(_snapshotSiblings, SwitchTo, _currentArmy);
                return;
            }
            // Prison then Airfield then Garrison, per the user's own spec.  The airfield appears
            // when its container exists; Garrison follows. Everyone else keeps ArmyRegistry's
            // own natural (registration) order, same as before this existed, rather than a full
            // sort that could otherwise reshuffle them unpredictably (List.Sort isn't stable).
            List<ArmyData> atHex = ArmyRegistry.AllAt(_currentArmy.Hex).FindAll(a => a.Owner == _currentArmy.Owner);
            var siblings = new List<ArmyData>();
            ArmyData prison = atHex.Find(a => a.IsPrison && a.Members.Count > 0);
            if (prison != null)
                siblings.Add(prison);
            siblings.AddRange(atHex.Where(a => a.IsAirfield));
            ArmyData garrison = atHex.Find(a => a.IsGarrison);
            if (garrison != null)
                siblings.Add(garrison);
            foreach (ArmyData army in atHex)
                if (!army.IsPrison && !army.IsAirfield && !army.IsGarrison)
                    siblings.Add(army);
            armyButtonRow.Show(siblings, SwitchTo, _currentArmy);
        }

        // Individual stealth (see Game.Map.StealthSystem): when inspecting SOMEONE ELSE's army
        // (read-only mode), only the members this viewer can actually see are visible AT ALL —
        // a still-hidden member simply isn't in the roster. The owner always sees their own
        // full roster (hidden members included, flagged by ArmyUnitCardUI). This is the ONE
        // projection both RefreshGrid and ShowArmySummary must read from — previously only the
        // grid filtered by this, while the summary panel (hero lookup, unit count, capacity,
        // Fate, Move) kept reading _currentArmy.Members directly, so a fully-hidden hero/unit
        // still shaped those numbers even though its card never showed (see the user's own
        // report: a mixed-visibility army's header still counted/leaked hidden members).
        private IReadOnlyList<UnitData> VisibleMembers()
        {
            if (_currentArmy == null)
                return new List<UnitData>();
            if (!_readOnly || (_snapshotSiblings == null && Game.Map.VisionSystem.ShowFinishedMatch))
                return _currentArmy.Roster;
            Game.Players.PlayerSetupData viewer = _readOnlyObserver ?? Game.Map.VisionSystem.CurrentViewer;
            return _currentArmy.Members.Where(m => !Game.Map.StealthSystem.IsHiddenFrom(m, viewer)).ToList();
        }

        // ArmyData.EffectiveCapacity itself always reads the army's raw (unfiltered) Members —
        // fine for the owner's own full-roster view, but in read-only mode it would still let a
        // hidden member push the capacity/slot count up, hinting at something the grid isn't
        // actually showing. Recomputed here from whatever roster the caller is actually
        // displaying (VisibleMembers' result) using the same ComputeCapacity rule, so it always
        // agrees with what's on screen. Identical to _currentArmy.EffectiveCapacity whenever
        // `members` is the unfiltered roster (owner/edit mode).
        // An airfield shows its stored aircraft plus the slots the one shared rule still leaves
        // free (AviationRules.FreeAirfieldCapacity — own wings standing on the hex land into it).
        private int EffectiveCapacityFor(IReadOnlyList<UnitData> members) =>
            _currentArmy == null ? 0
            : _currentArmy.IsCarrierContainer ? AviationRules.ContainerCapacity(_currentArmy)
            : _currentArmy.IsAirfield || _currentArmy.IsCarrierFlightDeck
                ? members.Count + AviationRules.FreeContainerCapacity(_currentArmy)
            : System.Math.Max(ArmyData.ComputeCapacity(members, _currentArmy.IsGarrison), members.Count);

        // One slot per point of EffectiveCapacity, not just one per actual Member — the empty
        // ones render as faint placeholders (see ArmyUnitCardUI.Setup) so it's obvious a card
        // can be dropped there, instead of the grid just looking randomly short of a full row.
        // EffectiveCapacity, not the raw Capacity: an over-cap roster (hand-authored, or a
        // hero that died leaving more survivors than the no-hero baseline) must still show
        // every member it actually has.
        private void RefreshGrid()
        {
            TutorialHintController.Invalidate();
            ClearGrid();
            if (gridContainer == null || gameConfig == null || (gameConfig.armyUnitCardPrefab as ArmyUnitCardUI) == null || _currentArmy == null)
                return;

            var shown = VisibleMembers();
            if (_selectedUnit != null && !shown.Contains(_selectedUnit)) _selectedUnit = null;
            int slots = System.Math.Max(EffectiveCapacityFor(shown), shown.Count);
            FitGridContent(slots);
            for (int i = 0; i < slots; i++)
            {
                UnitData member = i < shown.Count ? shown[i] : null;
                ArmyUnitCardUI card = Instantiate((gameConfig.armyUnitCardPrefab as ArmyUnitCardUI), gridContainer);
                Game.Audio.SceneUIAudioBinder.BindCreatedRoot(card);
                card.Setup(this, member);
                card.SetSelected(member != null && member == _selectedUnit);
                card.SetSlot(SlotPosition(i), animated: false);
                _cards.Add(card);
            }
        }

        private void SetSelectedUnit(UnitData unit)
        {
            _selectedUnit = unit;
            foreach (var card in _cards)
                if (card != null) card.SetSelected(unit != null && card.Unit == unit);
        }

        private void ClearGrid()
        {
            ClearReorderPreview();
            UIUtility.DestroyAndClear(_cards, deactivate: true);
        }

        private void FitGridContent(int slots)
        {
            // Cards deliberately ignore GridLayoutGroup: this class already owns their
            // animated slots. Use those same metrics for scroll extent, never a competing
            // ContentSizeFitter that cannot see ignoreLayout children.
            if (!(gridContainer is RectTransform content) || grid == null)
                return;
            ScrollRect scroll = content.GetComponentInParent<ScrollRect>();
            if (scroll == null || scroll.content != content || scroll.viewport == null)
                return;
            int rows = Mathf.CeilToInt(slots / (float)Mathf.Max(1, grid.constraintCount));
            float height = grid.padding.vertical + rows * grid.cellSize.y
                + Mathf.Max(0, rows - 1) * grid.spacing.y;
            content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
                Mathf.Max(scroll.viewport.rect.height, height));
            scroll.StopMovement();
            content.anchoredPosition = new Vector2(content.anchoredPosition.x,
                Mathf.Clamp(content.anchoredPosition.y, 0f,
                    Mathf.Max(0f, content.rect.height - scroll.viewport.rect.height)));
        }

        // Default detail-panel state — the army's own aggregate stats, shown whenever nothing
        // is selected (on open, on switching army, after transferring the selected unit out).
        // Experience/Battle Honors/Prestige are declined mechanics (see MECHANICS_CHECKLIST.md
        // pt. 10) and are omitted entirely rather than stubbed. Leader/capacity, Movement Range
        // and Fate Points are real, computed from
        // Members. Terrain/Construction Def mirror the in-battle lookup
        // of this same info — shown here too so the player can
        // see what this army's hex would give it before it's actually attacked.
        private void ShowArmySummary()
        {
            SetSelectedUnit(null);
            ResetDetailScroll();
            if (detailArt != null)
                detailArt.gameObject.SetActive(false);
            if (detailText == null || _currentArmy == null)
                return;

            // Same observer-aware roster RefreshGrid's own cards are built from (see
            // VisibleMembers) — every stat below derives from THIS, not _currentArmy.Members
            // directly, so a fully-hidden hero/unit can never shape a number here that its own
            // card isn't shown for.
            var members = VisibleMembers();
            int effectiveCapacity = EffectiveCapacityFor(members);

            if (_currentArmy.IsCarrierContainer)
            {
                UnitData carrier = _currentArmy.CarrierUnit;
                ArmyData host = ArmyRegistry.FindArmyContaining(carrier);
                int stored = carrier.CarrierAirfield?.Members.Count ?? 0;
                int ready = carrier.CarrierFlightDeck?.Members.Count ?? 0;
                detailText.text = $"{_currentArmy.Name}\n"
                    + $"Aircraft aboard: {stored + ready}/{carrier.AirfieldCapacity}\n"
                    + $"Stored: {stored}\nReady: {ready}\n"
                    + (_currentArmy.IsAirfield ? "Stored aircraft" : "Ready for take-off")
                    + $"\nCarrier Move: {host?.CurrentMovement ?? 0}/{host?.MaxMovement ?? 0}";
                return;
            }

            UnitData hero = ArmyData.CommanderOf(members);
            string leaderLine = hero != null
                ? $"{hero.Name} Commanding ({effectiveCapacity})"
                : $"No Hero Commanding ({effectiveCapacity})";

            int heroCount = hero != null ? 1 : 0;
            int unitCount = members.Count - heroCount;
            string membersLine = heroCount > 0
                ? $"1 Hero and {unitCount} Unit{(unitCount == 1 ? "" : "s")}"
                : $"{unitCount} Unit{(unitCount == 1 ? "" : "s")}";

            int fatePoints = hero != null ? hero.FateMax : 0;

            bool isAirArmy = AviationRules.IsAirArmy(_currentArmy);
            int terrainDefMod = 0;
            if (!isAirArmy && map != null && map.TryGetTerrainAt(_currentArmy.Hex, out TerrainTypeEntry terrain))
                terrainDefMod = terrain.defenseModifier;
            int buildingDefMod = 0;
            if (!isAirArmy && _currentArmy.VisualSnapshotConstructionDefense.HasValue)
                buildingDefMod = _currentArmy.VisualSnapshotConstructionDefense.Value;
            else if (!isAirArmy)
                buildingDefMod = DisruptionRules.OwnBaseDefense(_currentArmy.Hex, _currentArmy.Owner);

            // Same "slowest member caps the whole army" rule as ArmyData.CurrentMovement/
            // MaxMovement, just recomputed against `members` instead of reading those
            // properties straight off _currentArmy — those always read the raw, unfiltered
            // roster, which in read-only mode could let a hidden slow (or fast) unit shift the
            // displayed Move numbers even though it isn't shown anywhere in the grid.
            int currentMovement = members.Count > 0 ? members.Min(AviationRules.EffectiveMoveCurrent) : 0;
            int maxMovement = members.Count > 0 ? members.Min(m => m.MoveMax) : 0;

            detailText.text = $"{_currentArmy.Name}\n{leaderLine}\n{membersLine}\n" +
                $"{fatePoints} Fate Points\n" +
                $"Move: {currentMovement}/{maxMovement}\n" +
                $"Terrain Def: {terrainDefMod:+0;-0;+0}\nConstruction Def: {buildingDefMod:+0;-0;+0}";
        }

        private void OnContextButtonClicked()
        {
            if (_currentArmy == null)
                return;

            if (_currentArmy.IsCarrierContainer)
            {
                ArmyData paired = _currentArmy.IsAirfield ? _currentArmy.CarrierUnit.CarrierFlightDeck
                    : _currentArmy.CarrierUnit.CarrierAirfield;
                if (paired != null) SwitchTo(paired);
            }
            else if (_currentArmy.IsGarrison || _currentArmy.IsAirfield)
                CreateArmy();
            else
                renamePopup?.Show(_currentArmy, OnRenamed);
        }

        private void CreateArmy()
        {
            if (_currentArmy == null)
                return;
            FactionCardCatalog catalog = ResolveCatalog(_currentArmy.Owner);
            if (catalog == null)
                return;

            // Every army needs its own map marker (see Game.Map.ArmyController) — starts
            // invisible (RestackArmiesOn never shows an empty army) until units are dragged
            // into it from the garrison. The shared transaction also reports map/resource
            // failures, so a missing dependency must not be presented as an AP shortage.
            ArmyData army = ArmyActions.CreateArmy(_currentArmy.Owner, _currentArmy.Hex, catalog,
                hexSelectionController, out string failReason);
            if (army == null)
            {
                turnController?.ShowSpawnHint(failReason);
                return;
            }

            TutorialHintController.Complete(TutorialHintId.CreateArmy);

            // Stays on whatever's currently shown (the garrison, always, since that's the only
            // thing Create Army is ever clicked from) — the new army just needs to show up as a
            // button in the row, not take over the view.
            RefreshButtonRow();
        }

        private void OnRenamed()
        {
            RefreshTitle();
            RefreshButtonRow();
        }
    }
}


