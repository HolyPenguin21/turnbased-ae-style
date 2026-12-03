using System;
using System.Collections.Generic;
using System.Globalization;
using Game.Multiplayer;
using Game.Net;
using Game.Net.Chat;
using Game.Styles;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Game.UI
{
    public enum ChatPanelMode { Docked, Overlay }

    // The one chat panel of the lobby (Docked: always shown, input always visible) and the match (Overlay: the last
    // lines, fading out after overlayFadeSeconds). Enter is the chat's key only (UiSubmitKeys keeps it off UI Submit):
    // it opens the input, even with a button selected, and sends from it. Built by hand from
    // Docs/Multiplayer/UI_Assembly.md §3; every field is optional. Runs before window scripts so an Esc that leaves
    // the input field is consumed before a window under it reads it.
    [DefaultExecutionOrder(-100)]
    public sealed class ChatPanelUI : MonoBehaviour
    {
        private const int OverlayLines = 5;
        private const float OverlayFadeOutSeconds = 0.5f;
        private const string SystemColor = "9A9A9A";

        [SerializeField] private RectTransform messagesContent;
        [SerializeField] private ScrollRect messagesScroll;
        [SerializeField] private TMP_InputField inputField;
        [SerializeField] private Button sendButton;
        [SerializeField] private GameObject unreadBadge;
        [SerializeField] private TMP_Text unreadText;
        [SerializeField] private GameObject muteMenu;
        [SerializeField] private Button muteButton;
        [SerializeField] private Button unmuteButton;
        [SerializeField] private ChatMessageRowUI messageRowPrefab;
        [SerializeField] private TMP_FontAsset chatFont;   // optional (README Q1)
        [SerializeField] private ChatPanelMode mode = ChatPanelMode.Docked;
        [SerializeField] private float overlayFadeSeconds = 8f;

        // rows[0..shown) are the lines on screen, oldest first; the rest are spare. Full → the oldest row is reused.
        private readonly List<ChatMessageRowUI> rows = new List<ChatMessageRowUI>();
        private int shown;
        private ChatService service;
        private Func<NetPeerId, int?> colorIndexOf;
        private CanvasGroup group;
        private NetPeerId menuPeer;
        private float wokeAt = float.NegativeInfinity;
        private int unread;
        private bool focusedLastFrame;
        private bool scrollToEnd;

        private int Capacity => mode == ChatPanelMode.Overlay ? OverlayLines : ChatService.HistoryLimit;
        private bool InputFocused => inputField != null && inputField.isFocused;

        public void Bind(ChatService service, Func<NetPeerId, int?> colorIndexOf)
        {
            Unbind();
            if (service == null) return;
            this.service = service;
            this.colorIndexOf = colorIndexOf;
            service.Received += OnReceived;
            service.VisibleReset += Redraw;
            Redraw();
            scrollToEnd = true;
        }

        public void Unbind()
        {
            if (service != null)
            {
                service.Received -= OnReceived;
                service.VisibleReset -= Redraw;
            }
            service = null;
            colorIndexOf = null;
            unread = 0;
            focusedLastFrame = false;
            scrollToEnd = false;
            wokeAt = float.NegativeInfinity;
            Unfocus();
            if (inputField != null) inputField.SetTextWithoutNotify(string.Empty);
            if (messagesScroll != null) messagesScroll.StopMovement();
            if (mode == ChatPanelMode.Overlay) SetAlpha(0f);
            ClearRows();
            CloseMuteMenu();
            UpdateBadge();
        }

        private void Awake()
        {
            // The match's panel is part of the Game scene: an offline match hides it (S11c). Not by
            // MultiplayerServices.IsInitialized: the services stay up after the lobby browser was left (S05).
            if (gameObject.scene.name == Game.Core.SceneNames.Game && !NetMatchContext.IsOnline) gameObject.SetActive(false);
            group = GetComponent<CanvasGroup>();
            if (sendButton != null) sendButton.onClick.AddListener(SendFromField);
            if (muteButton != null) muteButton.onClick.AddListener(() => SetMenuPeerMuted(true));
            if (unmuteButton != null) unmuteButton.onClick.AddListener(() => SetMenuPeerMuted(false));
            if (chatFont != null && inputField != null) inputField.fontAsset = chatFont;
            CloseMuteMenu();
            UpdateBadge();
            if (mode == ChatPanelMode.Overlay) SetAlpha(0f);
        }

        private void OnDestroy() => Unbind();

        private void Update()
        {
            if (service == null) { focusedLastFrame = false; return; }
            if (mode == ChatPanelMode.Docked && inputField != null && !inputField.IsInteractable())
            {
                focusedLastFrame = false;
                CloseMuteMenu();
                return;
            }
            Keyboard kb = Keyboard.current;
            bool enter = kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame);
            bool escape = kb != null && kb.escapeKey.wasPressedThisFrame;

            if (escape && muteMenu != null && muteMenu.activeSelf)
            {
                CloseMuteMenu();
                UIFocusUtility.ConsumeEscapeThisFrame();
                escape = false;
            }

            // The field may already have ended its edit on this key before this Update: the last frame counts too.
            if (InputFocused || focusedLastFrame)
            {
                if (enter) SendFromField();
                else if (escape)
                {
                    Unfocus();
                    UIFocusUtility.ConsumeEscapeThisFrame();
                }
            }
            else if (enter && CanOpenInput())
            {
                Wake();
                Focus();
            }

            focusedLastFrame = InputFocused;
            if (focusedLastFrame && unread > 0) { unread = 0; UpdateBadge(); }
            UpdateFade();
        }

        // Not under another window (its branch is not interactable then), not while another text field is selected
        // (this one may stay selected after its edit ended); the match overlay also waits while any window is open.
        private bool CanOpenInput()
        {
            if (UIFocusUtility.ClosedThisFrame || inputField == null || !inputField.isActiveAndEnabled || !inputField.IsInteractable())
                return false;
            EventSystem events = EventSystem.current;
            bool ownSelected = events != null && events.currentSelectedGameObject == inputField.gameObject;
            if (UIFocusUtility.IsTextFieldFocused() && !ownSelected) return false;
            return mode == ChatPanelMode.Docked || !UIFocusUtility.HasModal;
        }

        private void LateUpdate()
        {
            if (!scrollToEnd || messagesScroll == null) return;
            scrollToEnd = false;
            Canvas.ForceUpdateCanvases();
            messagesScroll.verticalNormalizedPosition = 0f;
        }

        private void SendFromField()
        {
            if (service == null || inputField == null) return;
            string text = inputField.text;
            inputField.text = string.Empty;
            service.Send(text);
            if (mode == ChatPanelMode.Overlay) Unfocus();
            else Focus();   // a single-line field ends its edit on Enter; Docked keeps typing
        }

        // Selected, so the EventSystem routes keys to the field, and editing (the activation lands next frame).
        private void Focus()
        {
            inputField.Select();
            inputField.ActivateInputField();
        }

        private void Unfocus()
        {
            if (inputField == null) return;
            inputField.DeactivateInputField();
            EventSystem events = EventSystem.current;
            if (events != null && events.currentSelectedGameObject == inputField.gameObject) events.SetSelectedGameObject(null);
        }

        private void OnReceived(ChatMessage line)
        {
            Append(line);
            if (mode != ChatPanelMode.Overlay) return;
            Wake();
            if (!InputFocused && line.Sender != service.LocalPeer) { unread++; UpdateBadge(); }
        }

        private void Redraw()
        {
            ClearRows();
            if (service == null) return;
            IReadOnlyList<ChatMessage> visible = service.Visible;
            for (int i = Math.Max(0, visible.Count - Capacity); i < visible.Count; i++) Append(visible[i]);
        }

        private void Append(ChatMessage line)
        {
            if (messageRowPrefab == null || messagesContent == null) return;
            bool atEnd = messagesScroll == null || messagesScroll.verticalNormalizedPosition <= 0.01f;
            ChatMessageRowUI row;
            if (shown < Capacity)
            {
                if (shown == rows.Count) rows.Add(Instantiate(messageRowPrefab, messagesContent));
                row = rows[shown++];
            }
            else
            {
                row = rows[0];
                rows.RemoveAt(0);
                rows.Insert(shown - 1, row);
            }
            row.transform.SetAsLastSibling();
            row.gameObject.SetActive(true);
            row.Show(Format(line), NamePeer(line), OpenMuteMenu, chatFont);
            if (atEnd) scrollToEnd = true;
        }

        private void ClearRows()
        {
            foreach (ChatMessageRowUI row in rows)
                if (row != null) row.gameObject.SetActive(false);
            shown = 0;
        }

        private NetPeerId NamePeer(ChatMessage line) =>
            line.Kind == ChatKind.Player && line.Sender.IsValid && line.Sender != service.LocalPeer ? line.Sender : NetPeerId.None;

        // The sender link defines the NameButton hit area. System lines are grey and italic.
        private string Format(ChatMessage line)
        {
            if (line.Kind == ChatKind.System) return "<i><color=#" + SystemColor + ">" + Escape(line.Text) + "</color></i>";
            string time = DateTimeOffset.FromUnixTimeMilliseconds(line.TimeUtcMs).ToLocalTime()
                .ToString("HH:mm", CultureInfo.InvariantCulture);
            return "[" + time + "] <link=sender><color=#" + ColorUtility.ToHtmlStringRGB(NameColor(line.Sender)) + ">"
                + Escape(line.SenderName) + "</color></link>: " + Escape(line.Text);
        }

        private Color NameColor(NetPeerId peer)
        {
            int? index = colorIndexOf?.Invoke(peer);
            return index.HasValue && index.Value >= 0 && index.Value < PlayerColorPalette.Colors.Length
                ? PlayerColorPalette.Colors[index.Value]
                : Color.white;
        }

        private static string Escape(string s) => s == null ? string.Empty : s.Replace('<', '‹');

        internal void OpenMuteMenu(NetPeerId peer)
        {
            if (service == null || muteMenu == null || !peer.IsValid || peer == service.LocalPeer) return;
            menuPeer = peer;
            bool muted = ChatBridge.IsMuted(peer);
            if (muteButton != null) muteButton.gameObject.SetActive(!muted);
            if (unmuteButton != null) unmuteButton.gameObject.SetActive(muted);
            muteMenu.SetActive(true);
        }

        private void SetMenuPeerMuted(bool muted)
        {
            NetPeerId peer = menuPeer;
            CloseMuteMenu();
            if (!peer.IsValid) return;
            ChatBridge.SetMuted(peer, muted);
            Redraw();
        }

        private void CloseMuteMenu()
        {
            menuPeer = NetPeerId.None;
            if (muteMenu != null) muteMenu.SetActive(false);
        }

        private void UpdateBadge()
        {
            bool show = mode == ChatPanelMode.Overlay && unread > 0;
            if (unreadBadge != null) unreadBadge.SetActive(show);
            if (unreadText != null) unreadText.SetText(unread > 99 ? "99+" : unread.ToString(CultureInfo.InvariantCulture));
        }

        // Overlay: shown while typing, using the mute menu, or for overlayFadeSeconds after a line; then fades out.
        private void Wake()
        {
            wokeAt = Time.unscaledTime;
            if (mode == ChatPanelMode.Overlay) SetAlpha(1f);
        }

        private void UpdateFade()
        {
            if (mode != ChatPanelMode.Overlay) return;
            if (InputFocused || (muteMenu != null && muteMenu.activeSelf)) wokeAt = Time.unscaledTime;
            float over = Time.unscaledTime - wokeAt - overlayFadeSeconds;
            SetAlpha(over <= 0f ? 1f : Mathf.Clamp01(1f - over / OverlayFadeOutSeconds));
        }

        // A faded-out overlay must not swallow clicks meant for the map under it.
        private void SetAlpha(float alpha)
        {
            if (group == null) return;
            group.alpha = alpha;
            bool blocks = alpha > 0f;
            if (group.blocksRaycasts != blocks) group.blocksRaycasts = blocks;
        }
    }
}
