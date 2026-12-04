using System;
using System.Collections.Generic;
using Game.Core;
using Game.Multiplayer;
using Game.Net;
using Game.Net.Dev;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // The lobby room window (S08, UI_Assembly §2): four slot rows, the host's settings, the lobby chat (docked), Ready,
    // Start (host: OnlineMatchLauncher, S09) and Leave. The logic is LobbyRoomController's; this window redraws from its
    // state. Leave: a client leaves at once; the host confirms "Close the lobby for everyone?". When the room ends
    // without the player (host left, connection lost, kicked) onClosed gets the reason; after the player's own
    // Leave it gets null.
    public sealed class LobbyRoomUI : MonoBehaviour
    {
        public const string CloseForEveryoneText = "Close the lobby for everyone?";

        [SerializeField] private TMP_Text lobbyNameText;
        [SerializeField] private Button inviteButton, leaveButton;
        [SerializeField] private Transform slotsContent;
        [SerializeField] private LobbySlotRowUI slotRowPrefab;
        [SerializeField] private LobbySettingsPanelUI settingsPanel;
        [SerializeField] private ChatPanelUI chatPanel;
        [SerializeField] private Button readyButton;
        [SerializeField] private TMP_Text readyText;
        [SerializeField] private Button startButton;
        [SerializeField] private TMP_Text statusText;
        [SerializeField] private GameObject leaveConfirm;
        [SerializeField] private Button leaveConfirmYesButton, leaveConfirmNoButton;

        private readonly List<LobbySlotRowUI> rows = new List<LobbySlotRowUI>();
        private LobbyRoomController room;
        private GameConfig config;
        private Action<string> onClosed;
        private int drawnVersion = -1;
        private string drawnSettings;
        private const float RefusalSeconds = 4f;
        private string refusal;                 // the last refused action, shown for RefusalSeconds
        private float refusalUntil;
        private bool dirty;

        public bool IsShowing { get; private set; }

        private void Awake()
        {
            if (leaveButton != null) leaveButton.onClick.AddListener(OnLeaveClicked);
            if (inviteButton != null) inviteButton.onClick.AddListener(OnInviteClicked);
            if (readyButton != null) readyButton.onClick.AddListener(OnReadyClicked);
            if (startButton != null) startButton.onClick.AddListener(OnStartClicked);
            if (leaveConfirmYesButton != null) leaveConfirmYesButton.onClick.AddListener(LeaveNow);
            if (leaveConfirmNoButton != null) leaveConfirmNoButton.onClick.AddListener(CloseConfirm);
        }

        // lobby: the browser's controller that created or joined the lobby (its session is the room's).
        // hosted: the creation options on the host, null on a client.
        public void Show(LobbyController lobby, CreateLobbyOptions hosted, GameConfig gameConfig, Action<string> closed)
        {
            if (IsShowing || lobby == null || gameConfig == null) return;
            config = gameConfig;
            room = new LobbyRoomController(lobby, new GameLobbyRuleHooks(gameConfig), hosted);
            room.Changed += OnChanged;
            room.Closed += OnRoomClosed;
            room.MatchStarting += OnMatchStarting;
            onClosed = closed;
            drawnVersion = -1;
            drawnSettings = null;
            refusal = null;
            IsShowing = true;
            gameObject.SetActive(true);
            if (leaveConfirm != null) leaveConfirm.SetActive(false);
            if (inviteButton != null)
                inviteButton.gameObject.SetActive(MultiplayerServices.Platform?.Name != DevNetPlatform.PlatformName);
            if (startButton != null) startButton.gameObject.SetActive(room.IsHost);
            SetText(lobbyNameText, "Lobby");
            if (settingsPanel != null) settingsPanel.gameObject.SetActive(false);
            EnsureRows();
            Action<NetPeerId> openChatOptions = chatPanel != null ? chatPanel.OpenMuteMenu : null;
            foreach (LobbySlotRowUI row in rows)
            {
                row.gameObject.SetActive(false);
                row.Init(room, config, ShowRefusal, openChatOptions);
            }
            UIFocusUtility.SetModal(this, gameObject, ModalBlock.Full, readyButton);
            Redraw();
        }

        private void Update()
        {
            if (!IsShowing || room == null) return;
            room.Tick();
            if (!IsShowing) return;   // the room closed during the tick
            if (refusal != null && Time.unscaledTime >= refusalUntil) { refusal = null; dirty = true; }
            if (dirty) Redraw();
            if (!UIFocusUtility.WasEscapePressedOutsideDropdown(this)) return;
            if (leaveConfirm != null && leaveConfirm.activeSelf) CloseConfirm();
            else OnLeaveClicked();
        }

        // Changes arrive from the session's tick and from the window's own actions: drawn once per frame.
        private void OnChanged() => dirty = true;

        private void Redraw()
        {
            dirty = false;
            LobbyState state = room?.State;
            if (state == null)
            {
                SetText(statusText, LobbyRoomController.WaitingForStateText);
                if (readyButton != null) readyButton.interactable = false;
                if (startButton != null) startButton.interactable = false;
                return;
            }
            if (drawnVersion < 0 && chatPanel != null) chatPanel.Bind(ChatBridge.Service, ColorOf);
            bool full = room.Version != drawnVersion;
            drawnVersion = room.Version;
            SetText(lobbyNameText, state.Settings?.Name ?? "");

            for (int i = 0; i < rows.Count; i++)
            {
                LobbySlot slot = state.SlotAt(i);
                rows[i].gameObject.SetActive(slot != null);
                if (slot == null) continue;
                var taken = new List<int>();
                foreach (LobbySlot other in state.Slots)
                    if (other != null && other.Index != i && other.IsOccupied) taken.Add(other.ColorIndex);
                rows[i].Refresh(slot, taken, full);
            }

            string settingsKey = SettingsKey(state.Settings) + "|" + room.Password;
            if (settingsPanel != null && settingsKey != drawnSettings)
            {
                drawnSettings = settingsKey;
                settingsPanel.gameObject.SetActive(true);
                settingsPanel.Show(state.Settings, room.Password, room.IsHost, OnSettingsChanged);
            }

            LobbySlot own = room.LocalSlot;
            if (readyButton != null) readyButton.interactable = own != null && (own.Ready || own.DeckValid);
            SetText(readyText, own != null && own.Ready ? "Not ready" : "Ready");
            bool canStart = room.CanStart(out string reason);
            if (startButton != null) startButton.interactable = room.IsHost && canStart;
            SetText(statusText, refusal ?? Status(own, canStart, reason));
        }

        private string Status(LobbySlot own, bool canStart, string reason)
        {
            if (room.IsHost) return canStart ? "Ready to start." : reason;
            if (own == null) return "Waiting for a seat…";
            if (!own.DeckValid) return "Choose a valid deck.";
            if (!own.Ready) return "Press Ready when you are set.";
            return "Waiting for the host to start.";
        }

        private void ShowRefusal(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            refusal = text;
            refusalUntil = Time.unscaledTime + RefusalSeconds;
            SetText(statusText, text);
        }

        private void OnSettingsChanged(LobbySettings settings, string password)
        {
            if (room == null) return;
            if (!room.ChangeSettings(settings, password, out string error)) ShowRefusal(error);
            drawnSettings = null;   // redraw the panel from the room's state (also after a refusal)
            dirty = true;
        }

        private void OnReadyClicked()
        {
            LobbySlot own = room?.LocalSlot;
            if (own == null) return;
            if (!room.Send(new LobbyIntent { Kind = LobbyIntentKind.SetReady, SlotIndex = own.Index, IntValue = own.Ready ? 0 : 1 },
                    out string error) && error != null) ShowRefusal(error);
        }

        private void OnInviteClicked()
        {
            ILobbyService lobbies = MultiplayerServices.Platform?.Lobbies;
            if (lobbies == null || !lobbies.ShowInviteDialog())
                CollectionScreensUI.ShowMessage(transform, "Invites are not available on this platform.");
        }

        private void OnLeaveClicked()
        {
            if (room == null) return;
            if (!room.IsHost || leaveConfirm == null) { LeaveNow(); return; }
            leaveConfirm.SetActive(true);
            leaveConfirm.transform.SetAsLastSibling();
            TMP_Text label = leaveConfirm.GetComponentInChildren<TMP_Text>();
            if (label != null) label.text = CloseForEveryoneText;
            UIFocusUtility.SetNestedModal(this, leaveConfirm, leaveConfirmNoButton);
        }

        private void CloseConfirm()
        {
            if (leaveConfirm != null) leaveConfirm.SetActive(false);
            UIFocusUtility.SetNestedModal(this, null);
        }

        private void LeaveNow()
        {
            CloseConfirm();
            room?.Leave();
            Close(null);
        }

        private void OnRoomClosed(string reason) => Close(reason);

        // Host: everyone gets MatchStart and the Game scene loads; a refusal before anything was sent stays in the room.
        private void OnStartClicked()
        {
            if (room == null || !room.IsHost) return;
            string error = null;
            if (room.TryStart(lobby => OnlineMatchLauncher.StartAsHost(lobby, config, out error)))
            {
                if (error != null) Close(error);   // the host's own start failed after MatchStart: the session is closed
            }
            else ShowRefusal(error);
        }

        // Client: the host started; the Game scene loads (or the reason this machine cannot join is shown).
        private void OnMatchStarting(MatchStart message)
        {
            if (!OnlineMatchLauncher.OnMatchStart(message, config, out string error)) Close(error);
        }

        private void Close(string reason)
        {
            if (!IsShowing) return;
            Action<string> closed = onClosed;
            gameObject.SetActive(false);   // OnDisable clears the state
            closed?.Invoke(reason);
        }

        private int? ColorOf(NetPeerId peer) => room?.State?.SlotOf(peer)?.ColorIndex;

        private void EnsureRows()
        {
            if (slotsContent == null || rows.Count == LobbyRules.SlotCount) return;
            // MainMenu authors the four rows as prefab instances, in seat order.
            rows.Clear();
            foreach (Transform child in slotsContent)
            {
                if (child.TryGetComponent(out LobbySlotRowUI authoredRow)) rows.Add(authoredRow);
                if (rows.Count == LobbyRules.SlotCount) return;
            }
            while (slotRowPrefab != null && rows.Count < LobbyRules.SlotCount)
            {
                LobbySlotRowUI row = Instantiate(slotRowPrefab, slotsContent);
                Game.Audio.SceneUIAudioBinder.BindCreatedRoot(row);
                rows.Add(row);
            }
        }

        private static string SettingsKey(LobbySettings s) => s == null ? "" :
            s.MapSize + "/" + s.Biome + "/" + s.TimerSeconds + "/" + s.MaxSlots + "/" + s.Visibility + "/" + s.HasPassword;

        private static void SetText(TMP_Text text, string value)
        {
            if (text != null) text.text = value ?? "";
        }

        private void OnDisable()
        {
            IsShowing = false;
            if (room != null)
            {
                room.Changed -= OnChanged;
                room.Closed -= OnRoomClosed;
                room.MatchStarting -= OnMatchStarting;
                if (MultiplayerServices.IsInitialized) room.Leave();   // nothing once the match took the session
            }
            room = null;
            onClosed = null;
            if (chatPanel != null) chatPanel.Unbind();
            if (leaveConfirm != null) leaveConfirm.SetActive(false);
            UIFocusUtility.SetNestedModal(this, null);
            UIFocusUtility.SetModal(this, null);
        }
    }
}
