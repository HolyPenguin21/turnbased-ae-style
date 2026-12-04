using System;
using System.Collections.Generic;
using Game.Cards;
using Game.Core;
using Game.Economy;
using Game.Map;
using Game.Terrain;
using Game.Turns;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Game.UI
{
    // Presentation for a Base and its Facility slots. The real BuildingData remains the
    // gameplay source of truth; changes must be published after successful mutation.
    public class BaseViewerModalUI : MonoBehaviour
    {
        [SerializeField] private GameObject panelRoot;
        [SerializeField] private TMP_Text titleText;
        [SerializeField] private Button closeButton;
        [SerializeField] private Transform gridContainer;
        [SerializeField] private Image detailArt;
        [SerializeField] private TMP_Text detailText1;
        [SerializeField] private TMP_Text detailText2;
        [SerializeField] private GameConfig gameConfig;
        [SerializeField] private GameTurnController turnController;
        [SerializeField] private HexMap map;

        public GameConfig GameConfig => gameConfig;
        private readonly List<BaseSlotCardUI> _cards = new List<BaseSlotCardUI>();
        private BuildingData _currentBuilding;
        private Canvas _canvas;
        private bool _readOnly;
        private ScrollRect _detailScroll;

        public bool IsShowing => panelRoot != null && panelRoot.activeSelf;
        public bool CanManageCurrentBuilding => !_readOnly && _currentBuilding != null
            && (turnController == null || turnController.CurrentPlayer == null
                || turnController.CurrentPlayer == _currentBuilding.Owner);
        public event Action Closed;
        public event Action VisibilityChanged;
        public BuildingData CurrentBuilding => _currentBuilding;

        public void RefreshAfterExternalFacilityPlacement()
        {
            if (!IsShowing || _currentBuilding == null)
                return;
            RefreshGrid();
            ShowBaseSummary();
        }

        public bool ContainsScreenPoint(Vector2 screenPosition)
        {
            if (!IsShowing || panelRoot == null)
                return false;
            return RectTransformUtility.RectangleContainsScreenPoint((RectTransform)panelRoot.transform, screenPosition, ResolveEventCamera());
        }

        private Camera ResolveEventCamera()
        {
            return _canvas != null && _canvas.renderMode != RenderMode.ScreenSpaceOverlay ? _canvas.worldCamera : null;
        }

        private void Awake()
        {
            _canvas = GetComponentInParent<Canvas>();
            _detailScroll = UIUtility.EnsureDetailScroll(detailText2, "BaseDetailViewport");
            if (closeButton != null)
                closeButton.onClick.AddListener(Hide);
        }

        public void Show(BuildingData building)
        {
            _currentBuilding = building;
            _readOnly = building != null && turnController != null && turnController.CurrentPlayer != null
                && building.Owner != turnController.CurrentPlayer;
            ActivatePanel();
        }

        public void ShowReadOnly(BuildingData building)
        {
            _currentBuilding = building;
            _readOnly = true;
            ActivatePanel();
        }

        private void ActivatePanel()
        {
            if (panelRoot != null)
            {
                panelRoot.SetActive(true);
                panelRoot.transform.SetAsLastSibling();
                UIFocusUtility.SetModal(this, panelRoot, ModalBlock.Viewer);
            }
            RefreshTitle();
            RefreshGrid();
            ShowBaseSummary();
            VisibilityChanged?.Invoke();
        }

        public void Hide()
        {
            bool wasShowing = IsShowing;
            if (panelRoot != null)
                panelRoot.SetActive(false);
                UIFocusUtility.SetModal(this, null);
            ClearGrid();
            _currentBuilding = null;
            _readOnly = false;
            if (wasShowing)
            {
                Closed?.Invoke();
                VisibilityChanged?.Invoke();
            }
        }

        private void Update()
        {
            if (!IsShowing || !UIFocusUtility.WasEscapePressed(this))
                return;
            Hide();
        }

        private void RefreshTitle()
        {
            if (titleText == null)
                return;
            if (_currentBuilding == null)
            {
                titleText.text = string.Empty;
                return;
            }
            titleText.text = _currentBuilding.HasTieredUnlock
                ? $"{_currentBuilding.Name} - Level {_currentBuilding.Level}"
                : _currentBuilding.Name;
        }

        private void RefreshGrid()
        {
            ClearGrid();
            if (gridContainer == null || gameConfig == null || (gameConfig.baseSlotCardPrefab as BaseSlotCardUI) == null || _currentBuilding == null)
                return;
            int cellCount = _currentBuilding.HasTieredUnlock
                ? _currentBuilding.TotalFacilitySlots + 1
                : _currentBuilding.TotalFacilitySlots;
            for (int i = 0; i < cellCount; i++)
            {
                BaseSlotCardUI card = Instantiate((gameConfig.baseSlotCardPrefab as BaseSlotCardUI), gridContainer);
                Game.Audio.SceneUIAudioBinder.BindCreatedRoot(card);
                card.Setup(this, i, _currentBuilding);
                _cards.Add(card);
            }
        }

        private void ClearGrid() => UIUtility.DestroyAndClear(_cards, deactivate: true);

        public void ShowBaseSummary()
        {
            foreach (var card in _cards)
                if (card != null) card.RefreshSelection(null);
            UIUtility.ResetDetailScroll(_detailScroll);
            if (detailArt != null)
            {
                detailArt.sprite = _currentBuilding != null ? _currentBuilding.DetailArt : null;
                detailArt.gameObject.SetActive(_currentBuilding != null && _currentBuilding.DetailArt != null);
            }
            if (_currentBuilding == null)
                return;
            if (detailText1 != null)
                detailText1.text = DescribeBuilding(_currentBuilding.Name,
                    _currentBuilding.HasTieredUnlock ? $"Level {_currentBuilding.Level}" : null,
                    _currentBuilding.Defense, _currentBuilding.StructurePointsCurrent,
                    _currentBuilding.StructurePointsMax, _currentBuilding.LuckCurrent);
            if (detailText2 != null)
                detailText2.text = FormatAbilities(_currentBuilding.Abilities);
        }

        public void ShowFacilityDetail(FacilityData facility)
        {
            if (facility == null)
            {
                ShowBaseSummary();
                return;
            }
            foreach (var card in _cards)
                if (card != null) card.RefreshSelection(facility);
            UIUtility.ResetDetailScroll(_detailScroll);
            if (detailArt != null)
            {
                detailArt.sprite = facility.DetailArt;
                detailArt.gameObject.SetActive(true);
            }
            if (detailText1 != null)
                detailText1.text = DescribeBuilding(facility.Name, $"Level {facility.Level}",
                    facility.Defense, facility.StructurePointsCurrent, facility.StructurePointsMax,
                    facility.LuckCurrent);
            if (detailText2 != null)
                detailText2.text = FormatAbilities(facility.Abilities);
        }

        // Title, then the building stats in the card face's slot order (Level, Defense,
        // Structure Points, Luck); a null level line is skipped (Base without tiers).
        private static string DescribeBuilding(string name, string levelLine, int defense,
            int structureCurrent, int structureMax, int luck)
            => UnitDetailFormatter.Title(name) + "\n" + UnitDetailFormatter.StatList(
                levelLine,
                $"Defense: {defense}",
                $"Structure Points: {structureCurrent}/{structureMax}",
                $"Luck: {luck}");

        private string FormatAbilities(IEnumerable<string> abilities)
        {
            // Own text box: drop the leading blank line that separates blocks in the shared detail panels.
            return gameConfig != null ? gameConfig.FormatAbilitiesDetailed(abilities).TrimStart('\n') : string.Join(" ", abilities);
        }

        public BaseUpgradeTier PeekNextUpgradeTier(BuildingData building)
        {
            if (building == null || gameConfig == null || gameConfig.baseUpgradeTiers == null)
                return null;
            int tierIndex = building.Level - 1;
            if (tierIndex < 0 || tierIndex >= gameConfig.baseUpgradeTiers.Length)
                return null;
            return gameConfig.baseUpgradeTiers[tierIndex];
        }

        public void UpgradeBase()
        {
            if (!CanManageCurrentBuilding || _currentBuilding == null
                || gameConfig == null || gameConfig.baseUpgradeTiers == null)
                return;

            int tierIndex = _currentBuilding.Level - 1;
            if (tierIndex < 0 || tierIndex >= gameConfig.baseUpgradeTiers.Length)
            {
                turnController?.ShowSpawnHint($"{_currentBuilding.Name} is already fully upgraded.");
                return;
            }
            // One gameplay primitive owns the legality, the payment and the Level/Defense
            // mutation (the AI capacity step uses the same one); the UI only reports and refreshes.
            BaseUpgradeOutcome outcome = InfrastructureActions.TryUpgradeBase(
                _currentBuilding, gameConfig.baseUpgradeTiers);
            if (!outcome.Ok)
            {
                turnController?.ShowSpawnHint(outcome.FailReason);
                return;
            }
            RefreshTitle();
            RefreshGrid();
            ShowBaseSummary();
        }

        public void RepairBase()
        {
            if (!CanManageCurrentBuilding || _currentBuilding == null)
                return;
            _currentBuilding.StructurePointsCurrent = _currentBuilding.StructurePointsMax;
            ShowBaseSummary();
        }
    }
}
