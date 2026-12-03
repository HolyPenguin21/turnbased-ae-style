using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;
using Game.Core;
using Game.Campaign;
using Game.Multiplayer;
using UnityEngine.SceneManagement;

namespace Game.UI
{
    [DefaultExecutionOrder(-10000)]
    public sealed class GameMenuPanelUI : MonoBehaviour
    {
        // Online (S11c): no save until S19 (the host's MP saves) and no load of an offline slot (its world would become the
        // match's canon). The menu has no hint for a disabled button; the texts wait for one.
        public const string OnlineSaveHint = "Only the host saves an online match";
        public const string OnlineLoadHint = "Leave the online match to load a save";
        // Online Exit asks once more on the button itself (as Overwrite in the save slots); closing the menu forgets it.
        public const string LeaveOnlineText = "Leave match?";

        [SerializeField] private GameObject blockingRoot;
        [SerializeField] private GameObject menuPanel;
        [SerializeField] private GameSettingsPanelUI optionsPanel;
        [SerializeField] private MatchSaveSlotsUI saveSlots;
        [SerializeField] private BattleScreenUI battleScreen;
        [SerializeField] private Button gearButton;
        [SerializeField] private Button helpButton;
        [SerializeField] private GameHelpPanelUI helpPanel;
        [SerializeField] private Button optionsButton;
        [SerializeField] private Button saveButton;
        [SerializeField] private Button loadButton;
        [SerializeField] private Button continueButton;
        [SerializeField] private Button exitButton;
        [SerializeField] private TMP_Text exitButtonText;
        private Game.Turns.GameTurnController turnController;
        private bool leaveArmed;
        // An AI-only match has no human turn at all (also after its winner is announced): the
        // spectator may open the menu at any moment outside a battle.
        private bool ObserverMatch => turnController != null && turnController.IsAiObserverMatch;
        private bool HumanTurn => turnController != null && turnController.CurrentPlayer != null && turnController.CurrentPlayer.IsHuman;
        private bool CanOpenOutsideHumanTurn => turnController != null
            && (ObserverMatch || turnController.IsPostMatchInspection
                || (GameSession.HasHuman && !GameSession.Players.Exists(player => player != null && player.IsHuman && !player.IsEliminated)));
        private bool MenuAvailable => !UIFocusUtility.HasOverlay && !BattleActive && (CanOpenOutsideHumanTurn || HumanTurn);
        // The whole panel (menu/help buttons, play-pause, utility) sits over the battle screen,
        // so it is hidden for the duration of a battle.
        private CanvasGroup panelGroup;
        private static GameMenuPanelUI instance;
        public bool IsShowing { get; private set; }
        private bool BattleActive => battleScreen != null && battleScreen.IsShowing;
        public event Action VisibilityChanged;
        internal static GameMenuPanelUI Current => instance;
        public static bool OwnsKeyboardSelection
        {
            get
            {
                var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
                return instance != null && selected != null && selected.activeInHierarchy && selected.transform.IsChildOf(instance.transform);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => instance = null;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RestoreInstance() => instance = UnityEngine.Object.FindAnyObjectByType<GameMenuPanelUI>();
        private void OnEnable()
        {
            instance = this;
            turnController = UnityEngine.Object.FindAnyObjectByType<Game.Turns.GameTurnController>();
            if (turnController != null) turnController.TurnStateChanged += RefreshBattleAvailability;
            if (gearButton != null) gearButton.onClick.AddListener(OpenMenu);
            if (helpButton != null) helpButton.onClick.AddListener(OpenHelp);
            if (helpPanel != null) helpPanel.Closed += OnHelpClosed;
            if (optionsButton != null) optionsButton.onClick.AddListener(OpenOptions);
            if (saveButton != null) saveButton.onClick.AddListener(OpenSave);
            if (loadButton != null) loadButton.onClick.AddListener(OpenLoad);
            if (continueButton != null) continueButton.onClick.AddListener(OnContinueClicked);
            if (exitButton != null) exitButton.onClick.AddListener(ExitMatch);
            if (optionsPanel != null) optionsPanel.Closed += OnOptionsClosed;
            if (saveSlots != null) saveSlots.Closed += OnSlotsClosed;
            if (battleScreen != null) battleScreen.VisibilityChanged += RefreshBattleAvailability;
            UIFocusUtility.BlockingChanged += RefreshMenuButtons;
            RefreshBattleAvailability();
        }
        private void RefreshBattleAvailability()
        {
            bool online = NetMatchContext.IsOnline;
            if (saveButton != null) saveButton.interactable = !online && turnController != null && turnController.CanSaveMatch(out _);
            if (loadButton != null) loadButton.interactable = !online && turnController != null && turnController.SaveConfiguration != null;
            bool closeForTurn = BattleActive || (!CanOpenOutsideHumanTurn && !HumanTurn);
            if (IsShowing && closeForTurn) ContinueGame();
            SetPanelHidden(BattleActive);
            RefreshMenuButtons();
        }

        private void RefreshMenuButtons()
        {
            bool available = MenuAvailable;
            if (helpButton != null)
            {
                helpButton.gameObject.SetActive(!IsShowing);
                helpButton.interactable = available;
            }
            if (gearButton != null)
            {
                gearButton.gameObject.SetActive(!IsShowing);
                gearButton.interactable = available;
            }
        }
        private void SetPanelHidden(bool hidden)
        {
            if (panelGroup == null)
            {
                if (!hidden) return;
                panelGroup = GetComponent<CanvasGroup>();
                if (panelGroup == null) panelGroup = gameObject.AddComponent<CanvasGroup>();
            }
            panelGroup.alpha = hidden ? 0f : 1f;
            panelGroup.interactable = !hidden;
            panelGroup.blocksRaycasts = !hidden;
        }
        public void OpenHelp()
        {
            if (!MenuAvailable || !isActiveAndEnabled || IsShowing || helpPanel == null || !helpPanel.HasBindings) return;
            BeginModal();
            helpPanel.Show(transform);
            VisibilityChanged?.Invoke();
            RefreshBattleAvailability();
        }
        private void BeginModal()
        {
            instance = this;
            IsShowing = true;
            turnController.SetAiObserverMenuHold(true);
        }
        public void OpenMenu()
        {
            if (!MenuAvailable || !isActiveAndEnabled || IsShowing || blockingRoot == null || menuPanel == null) return;
            BeginModal();
            blockingRoot.SetActive(true);
            menuPanel.SetActive(true);
            leaveArmed = false;
            if (exitButtonText != null)
                exitButtonText.text = CampaignMatchBridge.ReturnScene(GameSession.MatchId) == SceneNames.Campaign
                    ? "Campaign" : "Main Menu";
            if (optionsPanel != null) optionsPanel.gameObject.SetActive(false);
            UIFocusUtility.SetModal(this, blockingRoot, ModalBlock.Full, optionsButton, transform);
            VisibilityChanged?.Invoke();
            RefreshBattleAvailability();
        }
        private void OpenSave() => OpenSlots(true);
        private void OpenLoad() => OpenSlots(false);
        private void OpenSlots(bool saving)
        {
            if (!IsShowing || !UIFocusUtility.IsTop(this) || saveSlots == null || turnController == null || NetMatchContext.IsOnline) return;
            if (saveSlots.Show(turnController.SaveConfiguration, turnController, saving)) menuPanel.SetActive(false);
        }
        private void OnSlotsClosed()
        {
            if (!isActiveAndEnabled || !IsShowing) return;
            menuPanel.SetActive(true);
            RefreshBattleAvailability();
        }
        public void OpenOptions()
        {
            if (!IsShowing || !UIFocusUtility.IsTop(this) || optionsPanel == null) return;
            optionsPanel.gameObject.SetActive(true);
            menuPanel.SetActive(false);
        }
        private void OnOptionsClosed()
        {
            if (!IsShowing) return;
            menuPanel.SetActive(true);
        }
        private void OnContinueClicked()
        {
            if (UIFocusUtility.IsTop(this)) ContinueGame();
        }

        private void OnHelpClosed() => ContinueGame(helpButton);

        public void ContinueGame() => ContinueGame(gearButton);

        private void ContinueGame(Button returnButton)
        {
            if (!IsShowing) return;
            IsShowing = false;
            leaveArmed = false;
            if (turnController != null) turnController.SetAiObserverMenuHold(false);
            if (helpPanel != null) helpPanel.Close();
            if (saveSlots != null) saveSlots.Close();
            if (optionsPanel != null) optionsPanel.gameObject.SetActive(false);
            if (blockingRoot != null) blockingRoot.SetActive(false);
            UIFocusUtility.SetModal(this, null);
            RefreshBattleAvailability();
            VisibilityChanged?.Invoke();
            if (!UIFocusUtility.HasModal && MenuAvailable
                && EventSystem.current != null && EventSystem.current.currentSelectedGameObject == null)
                returnButton?.Select();
        }

        public void ExitMatch()
        {
            if (!IsShowing || !UIFocusUtility.IsTop(this)) return;
            OnlineTurnCoordinator online = NetMatchContext.IsOnline ? NetMatchContext.TurnCoordinator : null;
            if (online != null && !leaveArmed)
            {
                leaveArmed = true;
                if (exitButtonText != null) exitButtonText.text = LeaveOnlineText;
                return;
            }
            string destination = CampaignMatchBridge.ReturnScene(GameSession.MatchId);
            ContinueGame();
            if (turnController != null && turnController.RetryPendingMatchResult()) return;
            // The others go on (a client) or are told the match ends (the host); the session closes before the scene.
            online?.LeaveMatch();
            Game.Setup.MatchStateInventory.EndMatch(turnController);
            SceneManager.LoadScene(destination);
        }
        private void Update()
        {
            if (IsShowing && UIFocusUtility.WasEscapePressed(this)) ContinueGame();
        }

        private void LateUpdate()
        {
            // Popups reorder themselves on show; keep the gear/menu above those siblings.
            if (transform.parent != null && transform.GetSiblingIndex() != transform.parent.childCount - 1)
                transform.SetAsLastSibling();
        }
        private void OnDisable()
        {
            UIFocusUtility.BlockingChanged -= RefreshMenuButtons;
            ContinueGame();
            SetPanelHidden(false);
            if (gearButton != null) gearButton.onClick.RemoveListener(OpenMenu);
            if (helpButton != null) helpButton.onClick.RemoveListener(OpenHelp);
            if (helpPanel != null) helpPanel.Closed -= OnHelpClosed;
            if (optionsButton != null) optionsButton.onClick.RemoveListener(OpenOptions);
            if (saveButton != null) saveButton.onClick.RemoveListener(OpenSave);
            if (loadButton != null) loadButton.onClick.RemoveListener(OpenLoad);
            if (continueButton != null) continueButton.onClick.RemoveListener(OnContinueClicked);
            if (exitButton != null) exitButton.onClick.RemoveListener(ExitMatch);
            if (optionsPanel != null) optionsPanel.Closed -= OnOptionsClosed;
            if (saveSlots != null) saveSlots.Closed -= OnSlotsClosed;
            if (battleScreen != null) battleScreen.VisibilityChanged -= RefreshBattleAvailability;
            if (turnController != null) turnController.TurnStateChanged -= RefreshBattleAvailability;
            if (instance == this) instance = null;
        }
    }
}

