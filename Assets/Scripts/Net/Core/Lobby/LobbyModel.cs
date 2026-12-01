using System;

namespace Game.Net
{
    // The lobby room's state (Protocol.md §3.2): the core types only, no game types. Faction, colour, map size and
    // biome are the game's enum values as ints; the rules that need game data ask ILobbyRuleHooks. Every change goes
    // through LobbyRules (Apply/Join/Leave); the host broadcasts the result as LobbyStateMsg.

    public enum LobbySlotKind : byte { Open, Closed, Human, Ai }

    public enum LobbyIntentKind : byte
    {
        SetFaction, SetColor, SetDeck, SetReady, AddAi, RemoveSlot, SetAiFaction, SetAiDeck, OpenSlot, CloseSlot,
        ChangeSettings, Kick,
    }

    public sealed class LobbySettings
    {
        public string Name;
        public int MapSize, Biome, TimerSeconds;
        public int MaxSlots;                 // slots that are not Closed (LobbyRules keeps it so)
        public LobbyVisibility Visibility;
        public bool HasPassword;             // the password itself never leaves the host

        public LobbySettings Clone() => (LobbySettings)MemberwiseClone();
    }

    public sealed class LobbySlot
    {
        public int Index;
        public LobbySlotKind Kind;
        public NetPeerId Peer;               // Human only
        public string Name;
        public int Faction, ColorIndex;
        public string DeckName;              // Human: the deck sent with SetDeck
        public bool DeckValid;
        public byte[] LoadoutBytes;          // Human, host side only (never broadcast)
        public string AiDeckName;            // Ai: an authored AI deck, null = random
        public bool Ready;

        public bool IsOccupied => Kind == LobbySlotKind.Human || Kind == LobbySlotKind.Ai;

        public LobbySlot Clone()
        {
            var copy = (LobbySlot)MemberwiseClone();
            copy.LoadoutBytes = LoadoutBytes == null ? null : (byte[])LoadoutBytes.Clone();
            return copy;
        }

        // Back to an empty (Open or Closed) slot.
        internal void Reset(LobbySlotKind kind)
        {
            Kind = kind;
            Peer = NetPeerId.None;
            Name = null;
            Faction = 0;
            ColorIndex = 0;
            DeckName = null;
            DeckValid = false;
            LoadoutBytes = null;
            AiDeckName = null;
            Ready = false;
        }
    }

    public sealed class LobbyState
    {
        public LobbySettings Settings;
        public LobbySlot[] Slots;
        public string MpSaveMatchId;         // null: a new match (S19 continues saves)

        // LobbyRules.SlotCount slots; those past settings.MaxSlots start Closed.
        public static LobbyState Create(LobbySettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var state = new LobbyState { Settings = settings.Clone(), Slots = new LobbySlot[LobbyRules.SlotCount] };
            int open = Math.Max(LobbyRules.MinSlots, Math.Min(LobbyRules.SlotCount, settings.MaxSlots));
            for (int i = 0; i < state.Slots.Length; i++)
            {
                state.Slots[i] = new LobbySlot { Index = i };
                state.Slots[i].Reset(i < open ? LobbySlotKind.Open : LobbySlotKind.Closed);
            }
            state.Settings.MaxSlots = open;
            return state;
        }

        public LobbyState Clone()
        {
            var copy = new LobbyState { Settings = Settings?.Clone(), MpSaveMatchId = MpSaveMatchId };
            if (Slots != null)
            {
                copy.Slots = new LobbySlot[Slots.Length];
                for (int i = 0; i < Slots.Length; i++) copy.Slots[i] = Slots[i]?.Clone();
            }
            return copy;
        }

        public LobbySlot SlotAt(int index) =>
            Slots != null && index >= 0 && index < Slots.Length ? Slots[index] : null;

        public LobbySlot SlotOf(NetPeerId peer)
        {
            if (Slots == null || !peer.IsValid) return null;
            foreach (LobbySlot slot in Slots)
                if (slot != null && slot.Kind == LobbySlotKind.Human && slot.Peer == peer) return slot;
            return null;
        }

        public int Count(LobbySlotKind kind)
        {
            int n = 0;
            if (Slots != null)
                foreach (LobbySlot slot in Slots)
                    if (slot != null && slot.Kind == kind) n++;
            return n;
        }

        public int Occupied => Count(LobbySlotKind.Human) + Count(LobbySlotKind.Ai);
    }

    // One action in the room: from a client (LobbyIntentMsg) or the host's own, applied by the same LobbyRules.Apply.
    public sealed class LobbyIntent
    {
        public LobbyIntentKind Kind;
        public int SlotIndex;
        public int IntValue;                 // faction, colour, ready (0/1)
        public string StringValue;           // SetAiDeck: the AI deck name; ChangeSettings (host only, local): a new password
        public byte[] Payload;               // SetDeck: loadout bytes
        public LobbySettings Settings;       // ChangeSettings
    }

    // The rules that need the game's data (the core sees no game types). Implemented by the bridge.
    public interface ILobbyRuleHooks
    {
        bool ValidateLoadout(byte[] loadoutBytes, int faction, out string deckName);
        int PickColor(LobbyState state, int slotIndex);   // a free colour for that slot
        int RandomFaction();                               // the Faction value of Random
        // Beyond the plan's contract (S08 clarifications): values the core cannot check itself.
        bool IsSelectableFaction(int faction, bool human); // a human cannot take Random: its deck is built before the match
        bool IsSelectableColor(int colorIndex);
        int HumanFaction();                                // a joining human's first faction
        string PickAiName(LobbyState state);
    }
}
