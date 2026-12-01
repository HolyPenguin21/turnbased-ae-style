using System;
using System.Collections.Generic;
using Game.Multiplayer;
using Game.Net;
using Game.Net.Dev;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // Main menu → Multiplayer: the lobby list of this build (friends' lobbies first, then open ones, then by name),
    // filters, refresh, create, join (with a password prompt) and invites. A created or joined lobby is handed to the
    // lobby room (S08: the browser closes without leaving it); Back or Esc leaves whatever is pending and closes.
    // Rows come from rowPrefab under listContent; layout is the scene's.
    public sealed class LobbyBrowserUI : MonoBehaviour
    {
        public const string ShowFullPreference = "mp.filter.full";
        public const string ShowPasswordPreference = "mp.filter.pwd";

        [SerializeField] private TMP_Text titleText;          // optional
        [SerializeField] private TMP_Text platformText;
        [SerializeField] private Toggle showFullToggle, showPasswordToggle;
        [SerializeField] private Transform listContent;
        [SerializeField] private TMP_Text emptyText;
        [SerializeField] private Button refreshButton, joinButton, createButton, backButton;
        [SerializeField] private LobbyCreateDialogUI createDialog;
        [SerializeField] private LobbyPasswordPromptUI passwordPrompt;
        [SerializeField] private LobbyBrowserRowUI rowPrefab;

        private readonly List<LobbyBrowserRowUI> rows = new List<LobbyBrowserRowUI>();
        private readonly List<LobbyInfo> lobbies = new List<LobbyInfo>();
        private LobbyController controller;
        private Action onClosed;
        private Action<LobbyController, CreateLobbyOptions> onRoomEntered;
        private LobbyInfo selected;
        private bool searching, busy;
        private int searchSerial;

        public bool IsShowing { get; private set; }

        private void Awake()
        {
            if (refreshButton != null) refreshButton.onClick.AddListener(Refresh);
            if (joinButton != null) joinButton.onClick.AddListener(JoinSelected);
            if (createButton != null) createButton.onClick.AddListener(OpenCreateDialog);
            if (backButton != null) backButton.onClick.AddListener(Hide);
            if (showFullToggle != null) showFullToggle.onValueChanged.AddListener(OnFilterChanged);
            if (showPasswordToggle != null) showPasswordToggle.onValueChanged.AddListener(OnFilterChanged);
        }

        // MultiplayerServices must be initialized (MainMenuController.OnMultiplayerClicked). The first search starts at once.
        // onRoomEntered gets the lobby once created (with its options) or joined (options null); without it the lobby
        // stays in the browser until Back.
        public void Show(Action onClosed, Action<LobbyController, CreateLobbyOptions> onRoomEntered = null)
        {
            if (IsShowing || !MultiplayerServices.IsInitialized) return;
            INetPlatform platform = MultiplayerServices.Platform;
            controller = new LobbyController(platform, MultiplayerServices.NowMs);
            this.onClosed = onClosed;
            this.onRoomEntered = onRoomEntered;
            selected = null;
            busy = false;
            lobbies.Clear();
            IsShowing = true;
            gameObject.SetActive(true);
            if (createDialog != null) createDialog.gameObject.SetActive(false);
            if (passwordPrompt != null) passwordPrompt.gameObject.SetActive(false);
            if (titleText != null) titleText.text = "Multiplayer";
            if (platformText != null) platformText.text = PlatformLabel(platform.Name) + ": " + platform.Identity?.DisplayName;
            if (showFullToggle != null) showFullToggle.SetIsOnWithoutNotify(PlayerPrefs.GetInt(ShowFullPreference, 0) == 1);
            if (showPasswordToggle != null) showPasswordToggle.SetIsOnWithoutNotify(PlayerPrefs.GetInt(ShowPasswordPreference, 1) == 1);
            UIFocusUtility.SetModal(this, gameObject, ModalBlock.Full, refreshButton);
            Redraw();
            Refresh();
        }

        // Leaves the lobby and session made here, closes the window and reports onClosed.
        public void Hide()
        {
            if (!IsShowing) return;
            Action closed = onClosed;
            gameObject.SetActive(false);   // OnDisable clears the state
            closed?.Invoke();
        }

        // A platform invite or a "+connect_lobby" launch: join that lobby by id. A protected lobby asks for the password.
        public bool TryJoinInvite(string lobbyId)
        {
            if (!IsShowing || busy || !UIFocusUtility.IsTop(this) || string.IsNullOrEmpty(lobbyId)) return false;
            StartJoin(new LobbyInfo { Id = lobbyId }, null, fromPrompt: false, askPasswordOnRefusal: true);
            return true;
        }

        private void Update()
        {
            if (!IsShowing) return;
            controller?.Tick();
            if (UIFocusUtility.WasEscapePressed(this)) Hide();
        }

        private void Refresh()
        {
            if (!IsShowing || controller == null) return;
            int serial = ++searchSerial;
            searching = true;
            Redraw();
            var filter = new LobbySearchFilter
            {
                ShowFull = showFullToggle != null && showFullToggle.isOn,
                ShowPassworded = showPasswordToggle == null || showPasswordToggle.isOn,
            };
            controller.Search(filter, (found, error) =>
            {
                if (!IsShowing || serial != searchSerial) return;   // closed, or a newer search runs
                searching = false;
                lobbies.Clear();
                if (found != null) lobbies.AddRange(found);
                lobbies.Sort(CompareLobbies);
                if (selected != null) selected = lobbies.Find(l => l.Id == selected.Id);
                Redraw();
                if (!string.IsNullOrEmpty(error)) CollectionScreensUI.ShowMessage(transform, error);
            });
        }

        // Friends' lobbies, then the ones that can be joined, then by name.
        internal static int CompareLobbies(LobbyInfo a, LobbyInfo b)
        {
            int c = b.IsFriendLobby.CompareTo(a.IsFriendLobby);
            if (c != 0) return c;
            c = IsOpen(b).CompareTo(IsOpen(a));
            if (c != 0) return c;
            c = string.Compare(a.Name ?? "", b.Name ?? "", StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
        }

        private static bool IsOpen(LobbyInfo lobby) => !lobby.InGame && !IsFull(lobby);
        // Not the lobby hosted from here: joining it would first leave (destroy) it.
        private bool CanJoin(LobbyInfo lobby) =>
            lobby != null && IsOpen(lobby) && (controller == null || lobby.Id != controller.HostedLobbyId);
        private static bool IsFull(LobbyInfo lobby) => lobby.Max > 0 && lobby.Players >= lobby.Max;

        private void OnFilterChanged(bool _)
        {
            if (showFullToggle != null) PlayerPrefs.SetInt(ShowFullPreference, showFullToggle.isOn ? 1 : 0);
            if (showPasswordToggle != null) PlayerPrefs.SetInt(ShowPasswordPreference, showPasswordToggle.isOn ? 1 : 0);
            PlayerPrefs.Save();
            Refresh();
        }

        private void Redraw()
        {
            if (listContent != null && rowPrefab != null)
            {
                while (rows.Count < lobbies.Count)
                {
                    LobbyBrowserRowUI row = Instantiate(rowPrefab, listContent);
                    row.Selected += OnRowSelected;
                    rows.Add(row);
                }
                for (int i = 0; i < rows.Count; i++)
                {
                    bool used = i < lobbies.Count;
                    rows[i].gameObject.SetActive(used);
                    if (!used) continue;
                    rows[i].Bind(lobbies[i]);
                    rows[i].SetSelected(selected != null && lobbies[i].Id == selected.Id);
                }
            }
            if (emptyText != null)
            {
                emptyText.gameObject.SetActive(lobbies.Count == 0);
                emptyText.text = searching ? "Searching…" : "No lobbies found";
            }
            if (joinButton != null) joinButton.interactable = !busy && CanJoin(selected);
            if (createButton != null) createButton.interactable = !busy;
            if (refreshButton != null) refreshButton.interactable = !busy;
        }

        private void OnRowSelected(LobbyBrowserRowUI row)
        {
            if (!IsShowing || busy || row.Lobby == null) return;
            selected = row.Lobby;
            Redraw();
        }

        private void JoinSelected()
        {
            if (!IsShowing || busy || !CanJoin(selected)) return;
            LobbyInfo lobby = selected;
            if (lobby.HasPassword) AskPassword(lobby);
            else StartJoin(lobby, null, fromPrompt: false, askPasswordOnRefusal: false);
        }

        private void AskPassword(LobbyInfo lobby)
        {
            if (passwordPrompt == null)
            {
                CollectionScreensUI.ShowMessage(transform, "This lobby needs a password.");
                return;
            }
            passwordPrompt.Show(password => StartJoin(lobby, password, fromPrompt: true, askPasswordOnRefusal: false),
                CancelJoin);
        }

        private void StartJoin(LobbyInfo lobby, string password, bool fromPrompt, bool askPasswordOnRefusal)
        {
            busy = true;
            if (fromPrompt) passwordPrompt.SetBusy(true);
            Redraw();
            controller.Join(lobby, password, (ok, error) =>
            {
                if (!IsShowing) return;
                busy = false;
                if (ok)
                {
                    if (fromPrompt) passwordPrompt.Hide();
                    Debug.Log("[MP] Joined lobby " + (lobby.Name ?? lobby.Id));
                    if (EnterRoom(null)) return;
                }
                else if (error == LobbyController.WrongPasswordText && fromPrompt)
                {
                    passwordPrompt.SetBusy(false);
                    passwordPrompt.ShowError(error);
                }
                else if (error == LobbyController.WrongPasswordText && askPasswordOnRefusal && password == null)
                {
                    AskPassword(lobby);   // an invite does not say whether the lobby is protected
                }
                else
                {
                    if (fromPrompt) passwordPrompt.Hide();
                    CollectionScreensUI.ShowMessage(transform, error);
                }
                Redraw();
            });
        }

        // The prompt was closed: abandon a join that may still be running.
        private void CancelJoin()
        {
            if (!busy) return;
            busy = false;
            controller.Leave();
            Redraw();
        }

        private void OpenCreateDialog()
        {
            if (!IsShowing || busy || createDialog == null) return;
            string nick = MultiplayerServices.Platform?.Identity?.DisplayName ?? "Player";
            createDialog.Show(nick + "'s game", CreateLobby, CancelCreate);
        }

        private void CreateLobby(CreateLobbyOptions options)
        {
            busy = true;
            Redraw();
            controller.Create(options, (ok, error) =>
            {
                if (!IsShowing) return;
                busy = false;
                if (ok)
                {
                    createDialog.Hide();
                    Debug.Log("[MP] Lobby created: " + options.Name);
                    if (EnterRoom(options)) return;
                    Refresh();
                }
                else
                {
                    createDialog.SetBusy(false);
                    CollectionScreensUI.ShowMessage(transform, error);
                }
                Redraw();
            });
        }

        // The lobby is the room's now: the browser closes without leaving it. false without a room (the lobby stays here).
        private bool EnterRoom(CreateLobbyOptions hosted)
        {
            Action<LobbyController, CreateLobbyOptions> entered = onRoomEntered;
            LobbyController handed = controller;
            if (entered == null || handed == null) return false;
            controller = null;   // transferred to the room; OnDisable no longer owns this lobby
            gameObject.SetActive(false);
            entered(handed, hosted);
            return true;
        }

        // The dialog was closed: abandon a lobby that may still be in creation.
        private void CancelCreate()
        {
            if (!busy) return;
            busy = false;
            controller.Leave();
            Redraw();
        }

        private static string PlatformLabel(string name) =>
            name == DevNetPlatform.PlatformName ? "Dev" : name == MultiplayerServices.SteamPlatformName ? "Steam" : name ?? "";

        private void OnDisable()
        {
            IsShowing = false;
            busy = false;
            searching = false;
            searchSerial++;
            LobbyController leaving = controller;
            controller = null;
            onClosed = null;
            onRoomEntered = null;
            UIFocusUtility.SetModal(this, null);
            if (MultiplayerServices.IsInitialized) leaving?.Leave();
        }

        private void OnDestroy()
        {
            foreach (LobbyBrowserRowUI row in rows)
                if (row != null) row.Selected -= OnRowSelected;
        }
    }
}
