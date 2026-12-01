using System;
using System.Collections.Generic;
using Game.Core;
using Game.Multiplayer;
using Game.Net;
using Game.Players;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    // One slot of the lobby room (S08). A taken slot shows the existing player row (PlayerRowUI, nested prefab) bound to
    // a draft built from the LobbySlot; when the player changes the draft, the row sends the matching LobbyIntent.
    // Rights: own slot — faction, colour, deck; the host for an AI — faction, colour, AI deck; else read-only.
    // An open or closed slot shows its text and the host's buttons (Add AI / Close slot, Open slot).
    public sealed class LobbySlotRowUI : MonoBehaviour
    {
        [SerializeField] private RawImage avatarImage;     // optional
        [SerializeField] private Image hostStar;
        [SerializeField] private PlayerRowUI playerRow;
        [SerializeField] private Image readyIcon;
        [SerializeField] private TMP_Text pingText;
        [SerializeField] private Button kickButton, removeAiButton, addAiButton, openSlotButton, closeSlotButton;
        [SerializeField] private TMP_Text openSlotText;
        [SerializeField] private Button chatOptionsButton;

        private LobbyRoomController room;
        private GameConfig config;
        private Action<string> report;              // a refused action's reason (the window's status line)
        private Action<NetPeerId> openChatOptions;
        private LobbySlot slot;
        private PlayerSetupData draft;
        private ICollection<int> pendingTakenColors;
        private LobbySlotKind boundKind;
        private int boundFaction = -1;
        private string sentDeckKey;                 // own slot: the faction + deck last sent (SetDeck)
        private bool own, hostsAi;

        public int SlotIndex { get; private set; } = -1;

        private void Awake()
        {
            Listen(kickButton, () => SendAction(LobbyIntentKind.Kick));
            Listen(removeAiButton, () => SendAction(LobbyIntentKind.RemoveSlot));
            Listen(addAiButton, () => SendAction(LobbyIntentKind.AddAi));
            Listen(openSlotButton, () => SendAction(LobbyIntentKind.OpenSlot));
            Listen(closeSlotButton, () => SendAction(LobbyIntentKind.CloseSlot));
            Listen(chatOptionsButton, OnChatOptionsClicked);
            if (playerRow != null) playerRow.DeckChanged += OnDeckChanged;
        }

        private void OnDestroy()
        {
            if (playerRow != null) playerRow.DeckChanged -= OnDeckChanged;
        }

        public void Init(LobbyRoomController controller, GameConfig gameConfig, Action<string> onRefused,
            Action<NetPeerId> onChatOptions)
        {
            room = controller;
            config = gameConfig;
            report = onRefused;
            openChatOptions = onChatOptions;
            slot = null;
            draft = null;
            pendingTakenColors = null;
            boundFaction = -1;
            sentDeckKey = null;
        }

        // takenByOthers: the colours of the other taken slots (the colour list offers the rest). full: the state
        // changed; otherwise only ping and avatar are redrawn (an open dropdown stays open).
        public void Refresh(LobbySlot value, ICollection<int> takenByOthers, bool full)
        {
            if (room == null || value == null) return;
            if (!full && slot != null && slot.Index == value.Index)
            {
                RefreshPeer(value);
                return;
            }
            slot = value;
            SlotIndex = value.Index;
            bool host = room.IsHost;
            bool taken = value.IsOccupied;
            own = value.Kind == LobbySlotKind.Human && value.Peer == room.LocalPeer;
            hostsAi = host && value.Kind == LobbySlotKind.Ai;

            if (playerRow != null) playerRow.gameObject.SetActive(taken);
            if (openSlotText != null)
            {
                openSlotText.gameObject.SetActive(!taken);
                openSlotText.text = value.Kind == LobbySlotKind.Closed ? "Closed" : "Open slot";
            }
            Show(addAiButton, host && value.Kind == LobbySlotKind.Open);
            Show(closeSlotButton, host && value.Kind == LobbySlotKind.Open);
            Show(openSlotButton, host && value.Kind == LobbySlotKind.Closed);
            Show(kickButton, host && value.Kind == LobbySlotKind.Human && !own);
            Show(removeAiButton, hostsAi);
            Show(chatOptionsButton, openChatOptions != null && value.Kind == LobbySlotKind.Human && !own);
            if (hostStar != null) hostStar.gameObject.SetActive(value.Kind == LobbySlotKind.Human && value.Index == 0);
            if (readyIcon != null) readyIcon.gameObject.SetActive(value.Kind == LobbySlotKind.Human && value.Ready);
            RefreshPeer(value);
            if (taken) BindPlayer(takenByOthers);
            else pendingTakenColors = null;
        }

        // TMP keeps the visible list until it closes. Keep the index-to-colour mapping in sync with that list.
        private void Update()
        {
            if (pendingTakenColors != null && playerRow != null && !playerRow.IsColorDropdownExpanded)
            {
                playerRow.RefreshAvailableColors(pendingTakenColors);
                pendingTakenColors = null;
            }
        }

        // Ping and avatar (a Steam avatar may still be loading: asked again on every redraw).
        private void RefreshPeer(LobbySlot value)
        {
            if (pingText != null)
            {
                int ping = value.Kind == LobbySlotKind.Human && !own ? room.PingOf(value.Peer) : -1;
                pingText.text = ping >= 0 ? ping + " ms" : "";
            }
            if (avatarImage != null)
            {
                var avatar = value.Kind == LobbySlotKind.Human
                    ? MultiplayerServices.Platform?.Identity?.TryGetAvatar(value.Peer) as Texture : null;
                avatarImage.texture = avatar;
                avatarImage.gameObject.SetActive(avatar != null);
            }
        }

        private void BindPlayer(ICollection<int> takenByOthers)
        {
            if (playerRow == null) return;
            bool rebind = draft == null || boundKind != slot.Kind || boundFaction != slot.Faction;
            if (draft == null) draft = new PlayerSetupData();
            draft.Nickname = slot.Name;
            draft.ColorIndex = slot.ColorIndex;
            draft.Faction = (Faction)slot.Faction;
            draft.IsHuman = slot.Kind == LobbySlotKind.Human;
            draft.AiDeckName = slot.AiDeckName;
            if (rebind)
            {
                if (!own) draft.SelectedDeckId = null;   // the own choice survives a redraw of the same faction
                boundKind = slot.Kind;
                boundFaction = slot.Faction;
                playerRow.OfferCollectionDecksToAi = false;
                playerRow.Bind(draft, OnRowChanged, null);
                playerRow.ConfigureDeckSelection(config);
            }
            else playerRow.Bind(draft, OnRowChanged, null);   // the dropdowns show the slot's current values

            if (own || hostsAi) playerRow.SetEditable(false, true, true, false, true, false);
            else
            {
                playerRow.SetEditable(false, false, false, false, false, false);
                playerRow.ShowDeckLabel(slot.Kind == LobbySlotKind.Ai ? slot.AiDeckName ?? "Random AI deck"
                    : slot.DeckName == null ? "No deck" : slot.DeckValid ? slot.DeckName : slot.DeckName + " (not valid)");
            }
            if (playerRow.IsColorDropdownExpanded) pendingTakenColors = takenByOthers;
            else
            {
                pendingTakenColors = null;
                playerRow.RefreshAvailableColors(takenByOthers);
            }
            if (own) SendDeckIfChanged(force: false);
        }

        // The player changed the colour or faction on the row: send it (the host answers with the new state).
        private void OnRowChanged()
        {
            if (slot == null || draft == null || !(own || hostsAi)) return;
            if (draft.ColorIndex != slot.ColorIndex)
                SendValue(LobbyIntentKind.SetColor, draft.ColorIndex);
            if ((int)draft.Faction != slot.Faction)
            {
                SendValue(hostsAi ? LobbyIntentKind.SetAiFaction : LobbyIntentKind.SetFaction, (int)draft.Faction);
                if (own) SendDeckIfChanged(force: true);
            }
        }

        private void OnDeckChanged()
        {
            if (slot == null || draft == null) return;
            if (own) SendDeckIfChanged(force: true);
            else if (hostsAi && draft.AiDeckName != slot.AiDeckName)
                Send(new LobbyIntent { Kind = LobbyIntentKind.SetAiDeck, SlotIndex = slot.Index, StringValue = draft.AiDeckName });
        }

        // Own slot: the chosen deck goes to the host once per faction + deck (again when the deck builder closed).
        private void SendDeckIfChanged(bool force)
        {
            if (draft.Faction == Faction.Random) return;   // a human picks a real faction first
            string key = (int)draft.Faction + ":" + draft.SelectedDeckId;
            if (!force && key == sentDeckKey) return;
            sentDeckKey = key;
            if (!LoadoutTransfer.TryBuild(draft, out byte[] bytes, out _, out string error))
            {
                report?.Invoke(error);
                bytes = null;   // the host marks the slot without a valid deck
            }
            Send(new LobbyIntent { Kind = LobbyIntentKind.SetDeck, SlotIndex = slot.Index, Payload = bytes });
        }

        private void OnChatOptionsClicked()
        {
            if (slot != null && slot.Kind == LobbySlotKind.Human && !own)
                openChatOptions?.Invoke(slot.Peer);
        }

        private void SendAction(LobbyIntentKind kind)
        {
            if (slot != null) Send(new LobbyIntent { Kind = kind, SlotIndex = slot.Index });
        }

        private void SendValue(LobbyIntentKind kind, int value) =>
            Send(new LobbyIntent { Kind = kind, SlotIndex = slot.Index, IntValue = value });

        private void Send(LobbyIntent intent)
        {
            if (room == null || !room.IsOpen) return;
            if (!room.Send(intent, out string error) && error != null) report?.Invoke(error);
        }

        private static void Listen(Button button, Action action)
        {
            if (button != null) button.onClick.AddListener(() => action());
        }

        private static void Show(Button button, bool visible)
        {
            if (button != null) button.gameObject.SetActive(visible);
        }
    }
}
