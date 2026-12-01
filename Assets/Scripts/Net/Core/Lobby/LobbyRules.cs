using System;
using System.Collections.Generic;

namespace Game.Net
{
    // The only place the lobby state changes (S08): the host applies its own actions and the clients' intents here,
    // then broadcasts the state. Permissions: a human edits only its own slot; the host edits AI slots, opens/closes
    // slots, kicks and changes the settings. Settings.MaxSlots always equals the number of slots that are not Closed.
    public static class LobbyRules
    {
        public const int SlotCount = 4, MinSlots = 2;

        public static bool Apply(LobbyState state, LobbyIntent intent, NetPeerId from, NetPeerId host,
                                 ILobbyRuleHooks hooks, out string error)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (intent == null) throw new ArgumentNullException(nameof(intent));
            if (hooks == null) throw new ArgumentNullException(nameof(hooks));
            error = null;
            bool byHost = from.IsValid && from == host;

            if (intent.Kind == LobbyIntentKind.ChangeSettings)
            {
                if (!byHost) return Fail("Only the host changes the settings.", out error);
                return ChangeSettings(state, intent.Settings, out error);
            }

            LobbySlot slot = state.SlotAt(intent.SlotIndex);
            if (slot == null) return Fail("No such slot.", out error);
            bool ownHuman = slot.Kind == LobbySlotKind.Human && slot.Peer.IsValid && slot.Peer == from;
            bool hostsAi = byHost && slot.Kind == LobbySlotKind.Ai;

            switch (intent.Kind)
            {
                case LobbyIntentKind.SetFaction:
                case LobbyIntentKind.SetAiFaction:
                {
                    bool allowed = intent.Kind == LobbyIntentKind.SetAiFaction ? hostsAi : ownHuman || hostsAi;
                    if (!allowed) return Fail("Not your slot.", out error);
                    bool human = slot.Kind == LobbySlotKind.Human;
                    if (!hooks.IsSelectableFaction(intent.IntValue, human)) return Fail("This faction cannot be chosen here.", out error);
                    slot.Faction = intent.IntValue;
                    if (human)
                    {
                        // The deck belongs to the old faction: it has to be sent again.
                        slot.DeckName = null;
                        slot.LoadoutBytes = null;
                        slot.DeckValid = false;
                        slot.Ready = false;
                    }
                    else slot.AiDeckName = null;   // authored AI decks are per faction
                    return true;
                }
                case LobbyIntentKind.SetColor:
                    if (!ownHuman && !hostsAi) return Fail("Not your slot.", out error);
                    if (!hooks.IsSelectableColor(intent.IntValue)) return Fail("No such colour.", out error);
                    if (ColorTaken(state, intent.IntValue, slot.Index)) return Fail("This colour is taken.", out error);
                    slot.ColorIndex = intent.IntValue;
                    slot.Ready = false;
                    return true;
                case LobbyIntentKind.SetDeck:
                {
                    if (!ownHuman) return Fail("Not your slot.", out error);
                    string deckName = null;
                    bool valid = intent.Payload != null && intent.Payload.Length > 0
                        && hooks.ValidateLoadout(intent.Payload, slot.Faction, out deckName);
                    // An invalid deck is kept as such: the slot shows it and cannot be Ready.
                    slot.DeckName = deckName;
                    slot.DeckValid = valid;
                    slot.LoadoutBytes = valid ? (byte[])intent.Payload.Clone() : null;
                    slot.Ready = false;
                    return true;
                }
                case LobbyIntentKind.SetReady:
                    if (!ownHuman) return Fail("Not your slot.", out error);
                    if (intent.IntValue != 0 && !slot.DeckValid) return Fail("Choose a valid deck first.", out error);
                    slot.Ready = intent.IntValue != 0;
                    return true;
                case LobbyIntentKind.AddAi:
                    if (!byHost) return Fail("Only the host adds AI players.", out error);
                    if (slot.Kind != LobbySlotKind.Open) return Fail("The slot is not open.", out error);
                    int color = hooks.PickColor(state, slot.Index);
                    string name = hooks.PickAiName(state);
                    slot.Reset(LobbySlotKind.Ai);
                    slot.Name = name;
                    slot.Faction = hooks.RandomFaction();
                    slot.ColorIndex = color;
                    return true;
                case LobbyIntentKind.RemoveSlot:
                    if (!hostsAi) return Fail("Only the host removes AI players.", out error);
                    slot.Reset(LobbySlotKind.Open);
                    return true;
                case LobbyIntentKind.SetAiDeck:
                    if (!hostsAi) return Fail("Only the host chooses AI decks.", out error);
                    slot.AiDeckName = string.IsNullOrEmpty(intent.StringValue) ? null : intent.StringValue;
                    return true;
                case LobbyIntentKind.OpenSlot:
                    if (!byHost) return Fail("Only the host opens slots.", out error);
                    if (slot.Kind != LobbySlotKind.Closed) return Fail("The slot is not closed.", out error);
                    slot.Reset(LobbySlotKind.Open);
                    state.Settings.MaxSlots = SlotCount - state.Count(LobbySlotKind.Closed);
                    return true;
                case LobbyIntentKind.CloseSlot:
                    if (!byHost) return Fail("Only the host closes slots.", out error);
                    if (slot.Kind == LobbySlotKind.Human || slot.Kind == LobbySlotKind.Closed)
                        return Fail("This slot cannot be closed.", out error);
                    if (SlotCount - state.Count(LobbySlotKind.Closed) <= MinSlots)
                        return Fail("A lobby keeps at least " + MinSlots + " slots.", out error);
                    slot.Reset(LobbySlotKind.Closed);   // an AI there is removed
                    state.Settings.MaxSlots = SlotCount - state.Count(LobbySlotKind.Closed);
                    return true;
                case LobbyIntentKind.Kick:
                    if (!byHost) return Fail("Only the host kicks players.", out error);
                    if (slot.Kind != LobbySlotKind.Human || slot.Peer == host) return Fail("Nobody to kick there.", out error);
                    slot.Reset(LobbySlotKind.Open);   // the bridge closes the session member itself
                    return true;
                default:
                    return Fail("Unknown action.", out error);
            }
        }

        // Ready to launch: at least two seats taken, the host seated (slot 0), every human ready with a valid deck,
        // no shared colour. reason (null when true) is shown to the host.
        public static bool CanStart(LobbyState state, out string reason)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            reason = null;
            if (state.Occupied < 2) return Fail("At least two players are needed.", out reason);
            LobbySlot hostSlot = state.SlotAt(0);
            if (hostSlot == null || hostSlot.Kind != LobbySlotKind.Human) return Fail("The host has no seat.", out reason);
            var colors = new HashSet<int>();
            foreach (LobbySlot slot in state.Slots)
            {
                if (slot == null || !slot.IsOccupied) continue;
                if (!colors.Add(slot.ColorIndex)) return Fail("Two players have the same colour.", out reason);
                if (slot.Kind != LobbySlotKind.Human) continue;
                if (!slot.DeckValid) return Fail(slot.Name + " has no valid deck.", out reason);
                if (!slot.Ready) return Fail("Waiting for " + slot.Name + " to be ready.", out reason);
            }
            return true;
        }

        // Seats a joining human in the first open slot (or returns the slot it already has); -1 = no open slot.
        public static int Join(LobbyState state, NetPeerId peer, string name, ILobbyRuleHooks hooks)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (hooks == null) throw new ArgumentNullException(nameof(hooks));
            if (!peer.IsValid) return -1;
            LobbySlot seated = state.SlotOf(peer);
            if (seated != null) return seated.Index;
            foreach (LobbySlot slot in state.Slots)
            {
                if (slot == null || slot.Kind != LobbySlotKind.Open) continue;
                int color = hooks.PickColor(state, slot.Index);
                slot.Reset(LobbySlotKind.Human);
                slot.Peer = peer;
                slot.Name = name;
                slot.Faction = hooks.HumanFaction();
                slot.ColorIndex = color;
                return slot.Index;
            }
            return -1;
        }

        // The member's slot becomes Open again; nothing when it has none.
        public static void Leave(LobbyState state, NetPeerId peer)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            state.SlotOf(peer)?.Reset(LobbySlotKind.Open);
        }

        // How many people the session may hold (the host included): the seated humans plus the open slots.
        public static int HumanCapacity(LobbyState state) =>
            state.Count(LobbySlotKind.Human) + state.Count(LobbySlotKind.Open);

        private static bool ChangeSettings(LobbyState state, LobbySettings settings, out string error)
        {
            error = null;
            if (settings == null) return Fail("No settings.", out error);
            if (settings.MaxSlots < MinSlots || settings.MaxSlots > SlotCount)
                return Fail("A lobby has " + MinSlots + " to " + SlotCount + " slots.", out error);
            if (settings.MaxSlots < state.Occupied) return Fail("More players than slots.", out error);
            if (settings.TimerSeconds < 0) return Fail("Bad turn timer.", out error);

            // Close free slots from the end, open closed ones from the start, until MaxSlots are not Closed.
            int notClosed = SlotCount - state.Count(LobbySlotKind.Closed);
            for (int i = state.Slots.Length - 1; i >= 0 && notClosed > settings.MaxSlots; i--)
                if (state.Slots[i].Kind == LobbySlotKind.Open) { state.Slots[i].Reset(LobbySlotKind.Closed); notClosed--; }
            for (int i = 0; i < state.Slots.Length && notClosed < settings.MaxSlots; i++)
                if (state.Slots[i].Kind == LobbySlotKind.Closed) { state.Slots[i].Reset(LobbySlotKind.Open); notClosed++; }

            string name = string.IsNullOrEmpty(settings.Name) ? state.Settings?.Name : settings.Name;
            state.Settings = settings.Clone();
            state.Settings.Name = name;
            state.Settings.MaxSlots = notClosed;
            foreach (LobbySlot slot in state.Slots)
                if (slot.Kind == LobbySlotKind.Human) slot.Ready = false;
            return true;
        }

        private static bool ColorTaken(LobbyState state, int color, int except)
        {
            foreach (LobbySlot other in state.Slots)
                if (other != null && other.Index != except && other.IsOccupied && other.ColorIndex == color) return true;
            return false;
        }

        private static bool Fail(string text, out string error)
        {
            error = text;
            return false;
        }
    }
}
