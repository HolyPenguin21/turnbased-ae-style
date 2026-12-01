using System;
using System.Collections.Generic;
using Game.Multiplayer;
using Game.Net;
using Game.Terrain;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // Lobby settings before it is created: name, visibility (+ password for Public/Friends only), player slots 2–4,
    // map size and biome (MapOptionsDropdowns), turn timer. Enter does not submit (S06) — Create button; Esc or
    // Cancel closes, also while the lobby is being created (the browser then leaves it). The dropdown options are
    // filled here; layout and skin are the scene's.
    public sealed class LobbyCreateDialogUI : MonoBehaviour
    {
        // Shared with the lobby room's settings panel (LobbySettingsPanelUI).
        internal static readonly string[] VisibilityLabels = { "Public", "Friends only", "Invite only" };
        internal static readonly LobbyVisibility[] VisibilityValues =
            { LobbyVisibility.Public, LobbyVisibility.FriendsOnly, LobbyVisibility.InviteOnly };
        internal static readonly int[] SlotValues = { 2, 3, 4 };
        internal static readonly int[] TimerSeconds = { 0, 120, 300, 600 };

        [SerializeField] private TMP_InputField nameField;
        [SerializeField] private TMP_Dropdown visibilityDropdown;
        [SerializeField] private TMP_InputField passwordField;
        [SerializeField] private TMP_Dropdown slotsDropdown, mapSizeDropdown, biomeDropdown, timerDropdown;
        [SerializeField] private Button loadSaveButton;       // optional: S19, hidden until then
        [SerializeField] private Button createButton, cancelButton;

        private Action<CreateLobbyOptions> onCreate;
        private Action onCancel;
        private string defaultName;
        private MapSize mapSize = MapSize.Medium;
        private Biome biome = Biome.Arid;
        private bool busy;

        public bool IsShowing { get; private set; }

        private void Awake()
        {
            if (createButton != null) createButton.onClick.AddListener(Submit);
            if (cancelButton != null) cancelButton.onClick.AddListener(Cancel);
        }

        // Each opening starts from the defaults; onCreate gets the options, and the browser answers with Hide
        // (created) or SetBusy(false) (failed, the dialog stays for another try).
        public void Show(string lobbyName, Action<CreateLobbyOptions> create, Action cancel)
        {
            onCreate = create;
            onCancel = cancel;
            defaultName = lobbyName ?? "";
            busy = false;
            mapSize = MapSize.Medium;
            biome = Biome.Arid;
            if (nameField != null) nameField.text = defaultName;
            if (passwordField != null) passwordField.text = "";
            Fill(visibilityDropdown, VisibilityLabels, 0, _ => RefreshPassword());
            Fill(slotsDropdown, Labels(SlotValues), SlotValues.Length - 1, null);
            Fill(timerDropdown, Array.ConvertAll(TimerSeconds, LobbyBrowserRowUI.TimerLabel), 0, null);
            MapOptionsDropdowns.Populate(mapSizeDropdown, biomeDropdown, mapSize, biome, s => mapSize = s, b => biome = b);
            if (loadSaveButton != null) loadSaveButton.gameObject.SetActive(false);
            IsShowing = true;
            gameObject.SetActive(true);
            UIFocusUtility.SetModal(this, gameObject, ModalBlock.Full, createButton);
            RefreshPassword();
            RefreshButtons();
        }

        public void Hide()
        {
            if (!IsShowing) return;
            gameObject.SetActive(false);
        }

        public void SetBusy(bool value)
        {
            busy = value;
            RefreshButtons();
        }

        private void Update()
        {
            if (IsShowing && UIFocusUtility.WasEscapePressedOutsideDropdown(this)) Cancel();
        }

        private LobbyVisibility Visibility =>
            VisibilityValues[Mathf.Clamp(visibilityDropdown != null ? visibilityDropdown.value : 0, 0, VisibilityValues.Length - 1)];

        private void Submit()
        {
            if (!IsShowing || busy) return;
            string lobbyName = nameField != null ? nameField.text.Trim() : "";
            LobbyVisibility visibility = Visibility;
            string password = visibility != LobbyVisibility.InviteOnly && passwordField != null ? passwordField.text : null;
            var options = new CreateLobbyOptions
            {
                Name = lobbyName.Length > 0 ? lobbyName : defaultName,
                Visibility = visibility,
                Password = string.IsNullOrEmpty(password) ? null : password,
                MaxSlots = SlotValues[Index(slotsDropdown, SlotValues.Length, SlotValues.Length - 1)],
                MapSize = mapSize,
                Biome = biome,
                TurnTimerSeconds = TimerSeconds[Index(timerDropdown, TimerSeconds.Length, 0)],
            };
            SetBusy(true);
            onCreate?.Invoke(options);
        }

        private void Cancel()
        {
            if (!IsShowing) return;
            Action cancel = onCancel;
            Hide();
            cancel?.Invoke();
        }

        // A password is offered only for lobbies others can find (Public, Friends only).
        private void RefreshPassword()
        {
            if (passwordField == null) return;
            bool allowed = Visibility != LobbyVisibility.InviteOnly;
            if (!allowed) passwordField.text = "";
            passwordField.interactable = allowed;
        }

        private void RefreshButtons()
        {
            if (createButton != null) createButton.interactable = !busy;
        }

        internal static void Fill(TMP_Dropdown dropdown, IList<string> labels, int value, Action<int> onChanged)
        {
            if (dropdown == null) return;
            dropdown.ClearOptions();
            dropdown.AddOptions(new List<string>(labels));
            dropdown.SetValueWithoutNotify(value);
            dropdown.onValueChanged.RemoveAllListeners();
            if (onChanged != null) dropdown.onValueChanged.AddListener(v => onChanged(v));
        }

        private static int Index(TMP_Dropdown dropdown, int count, int fallback) =>
            dropdown != null ? Mathf.Clamp(dropdown.value, 0, count - 1) : fallback;

        internal static List<string> Labels(int[] values)
        {
            var labels = new List<string>(values.Length);
            foreach (int v in values) labels.Add(v.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return labels;
        }

        private void OnDisable()
        {
            IsShowing = false;
            busy = false;
            onCreate = null;
            onCancel = null;
            UIFocusUtility.SetModal(this, null);
        }
    }
}
