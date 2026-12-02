using System;

namespace Game.Net
{
    // Lobby room messages (Docs/Multiplayer/Messages.md §3.2, Protocol.md §3.2). Fields are written in declaration order.

    // Host → everyone: the whole room after any change. Loadout bytes stay on the host.
    public sealed class LobbyStateMsg : INetMessage
    {
        public NetMessageType Type => NetMessageType.LobbyStateMsg;
        public LobbyStateDto State;

        public void Write(NetWriter w) => State.Write(w);
        public static LobbyStateMsg Read(NetReader r) => new LobbyStateMsg { State = LobbyStateDto.Read(r) };

        public static LobbyStateMsg From(LobbyState state) => new LobbyStateMsg { State = LobbyStateDto.From(state) };
    }

    // Client → host: one action in the room; the host applies it with LobbyRules.Apply (the sender is the transport's peer).
    public sealed class LobbyIntentMsg : INetMessage
    {
        public NetMessageType Type => NetMessageType.LobbyIntentMsg;
        public LobbyIntentKind Kind;
        public int SlotIndex;
        public int IntValue;
        public string StringValue;
        public byte[] Payload;               // SetDeck: loadout bytes
        public LobbySettingsDto Settings;    // ChangeSettings

        public void Write(NetWriter w)
        {
            w.WriteByte((byte)Kind);
            w.WriteInt(SlotIndex);
            w.WriteInt(IntValue);
            w.WriteString(StringValue);
            w.WriteBytes(Payload);
            Settings.Write(w);
        }

        public static LobbyIntentMsg Read(NetReader r)
        {
            var m = new LobbyIntentMsg
            {
                Kind = (LobbyIntentKind)SessionWire.ReadEnum(r, (byte)LobbyIntentKind.Kick),
                SlotIndex = r.ReadInt(),
                IntValue = r.ReadInt(),
                StringValue = LobbyWire.Clamp(r.ReadString(), LobbyWire.MaxDeckName),
                Payload = r.ReadBytes(),
                Settings = LobbySettingsDto.Read(r),
            };
            if (m.Payload != null && m.Payload.Length > LobbyWire.MaxLoadoutBytes)
                throw new NetProtocolException("Loadout too large: " + m.Payload.Length);
            return m;
        }

        // A password never travels: ChangeSettings from a client is refused by the rules anyway.
        public static LobbyIntentMsg From(LobbyIntent intent) => new LobbyIntentMsg
        {
            Kind = intent.Kind,
            SlotIndex = intent.SlotIndex,
            IntValue = intent.IntValue,
            StringValue = intent.Kind == LobbyIntentKind.ChangeSettings ? null : intent.StringValue,
            Payload = intent.Payload,
            Settings = intent.Settings != null ? LobbySettingsDto.From(intent.Settings) : default,
        };

        public LobbyIntent ToIntent() => new LobbyIntent
        {
            Kind = Kind,
            SlotIndex = SlotIndex,
            IntValue = IntValue,
            StringValue = Kind == LobbyIntentKind.ChangeSettings ? null : StringValue,
            Payload = Payload,
            Settings = Kind == LobbyIntentKind.ChangeSettings ? Settings.ToSettings() : null,
        };
    }

    // Host → everyone: the match starts (S09). Every machine builds the same players and map from it; the humans'
    // decks travel here (the room kept them on the host).
    public sealed class MatchStart : INetMessage
    {
        public NetMessageType Type => NetMessageType.MatchStart;
        public string MatchId;
        public RosterPlayerDto[] Roster;
        public int MapSize;
        public int Biome;
        public int WeatherProfile;
        public long WeatherSeed;
        public int MapSeed;
        public int TurnTimerSeconds;
        public long FirstCanonSeq;
        public bool IsContinuation;          // S19: an MP save continues; always false in S09

        public void Write(NetWriter w)
        {
            w.WriteString(MatchId);
            if (Roster == null) w.WriteInt(-1);
            else
            {
                w.WriteInt(Roster.Length);
                for (int i = 0; i < Roster.Length; i++) Roster[i].Write(w);
            }
            w.WriteInt(MapSize);
            w.WriteInt(Biome);
            w.WriteInt(WeatherProfile);
            w.WriteLong(WeatherSeed);
            w.WriteInt(MapSeed);
            w.WriteInt(TurnTimerSeconds);
            w.WriteLong(FirstCanonSeq);
            w.WriteBool(IsContinuation);
        }

        public static MatchStart Read(NetReader r)
        {
            var m = new MatchStart { MatchId = LobbyWire.Clamp(r.ReadString(), LobbyWire.MaxId) };
            int n = r.ReadInt();
            if (n != -1)
            {
                if (n < 0 || n > LobbyRules.SlotCount) throw new NetProtocolException("Bad match roster length: " + n);
                m.Roster = new RosterPlayerDto[n];
                for (int i = 0; i < n; i++) m.Roster[i] = RosterPlayerDto.Read(r);
            }
            m.MapSize = r.ReadInt();
            m.Biome = r.ReadInt();
            m.WeatherProfile = r.ReadInt();
            m.WeatherSeed = r.ReadLong();
            m.MapSeed = r.ReadInt();
            m.TurnTimerSeconds = r.ReadInt();
            m.FirstCanonSeq = r.ReadLong();
            m.IsContinuation = r.ReadBool();
            return m;
        }
    }

    // Client → host: the client's scene is ready for placement; LayoutHash is the sha256 of its generated map layout.
    public sealed class MatchStartAck : INetMessage
    {
        public NetMessageType Type => NetMessageType.MatchStartAck;
        public string MatchId;
        public byte[] LayoutHash;

        public void Write(NetWriter w)
        {
            w.WriteString(MatchId);
            w.WriteBytes(LayoutHash);
        }

        public static MatchStartAck Read(NetReader r)
        {
            var m = new MatchStartAck { MatchId = LobbyWire.Clamp(r.ReadString(), LobbyWire.MaxId), LayoutHash = r.ReadBytes() };
            if (m.LayoutHash != null && m.LayoutHash.Length > LobbyWire.MaxHash)
                throw new NetProtocolException("Layout hash too long: " + m.LayoutHash.Length);
            return m;
        }
    }

    // One player of MatchStart. Peer is NetPeerId.None for an AI; LoadoutBytes is null for an AI (authored decks only).
    public struct RosterPlayerDto
    {
        public string PlayerId;
        public NetPeerId Peer;
        public string Nickname;
        public int ColorIndex;
        public int Faction;
        public string AiDeckName;
        public string SelectedDeckId;
        public byte[] LoadoutBytes;

        public void Write(NetWriter w)
        {
            w.WriteString(PlayerId);
            w.WritePeer(Peer);
            w.WriteString(Nickname);
            w.WriteInt(ColorIndex);
            w.WriteInt(Faction);
            w.WriteString(AiDeckName);
            w.WriteString(SelectedDeckId);
            w.WriteBytes(LoadoutBytes);
        }

        public static RosterPlayerDto Read(NetReader r)
        {
            var dto = new RosterPlayerDto
            {
                PlayerId = LobbyWire.Clamp(r.ReadString(), LobbyWire.MaxId),
                Peer = r.ReadPeer(),
                Nickname = NetProtocol.ClampNickname(r.ReadString()),
                ColorIndex = r.ReadInt(),
                Faction = r.ReadInt(),
                AiDeckName = LobbyWire.Clamp(r.ReadString(), LobbyWire.MaxDeckName),
                SelectedDeckId = LobbyWire.Clamp(r.ReadString(), LobbyWire.MaxId),
                LoadoutBytes = r.ReadBytes(),
            };
            if (dto.LoadoutBytes != null && dto.LoadoutBytes.Length > LobbyWire.MaxLoadoutBytes)
                throw new NetProtocolException("Loadout too large: " + dto.LoadoutBytes.Length);
            return dto;
        }
    }

    public struct LobbySettingsDto
    {
        public int MapSize;
        public int Biome;
        public int TimerSeconds;
        public byte Visibility;
        public bool HasPassword;
        public int MaxSlots;
        public string Name;

        public void Write(NetWriter w)
        {
            w.WriteInt(MapSize);
            w.WriteInt(Biome);
            w.WriteInt(TimerSeconds);
            w.WriteByte(Visibility);
            w.WriteBool(HasPassword);
            w.WriteInt(MaxSlots);
            w.WriteString(Name);
        }

        public static LobbySettingsDto Read(NetReader r) => new LobbySettingsDto
        {
            MapSize = r.ReadInt(),
            Biome = r.ReadInt(),
            TimerSeconds = r.ReadInt(),
            Visibility = SessionWire.ReadEnum(r, (byte)LobbyVisibility.InviteOnly),
            HasPassword = r.ReadBool(),
            MaxSlots = r.ReadInt(),
            Name = LobbyWire.Clamp(r.ReadString(), NetProtocol.MaxLobbyName),
        };

        public static LobbySettingsDto From(LobbySettings s) => new LobbySettingsDto
        {
            MapSize = s.MapSize, Biome = s.Biome, TimerSeconds = s.TimerSeconds, Visibility = (byte)s.Visibility,
            HasPassword = s.HasPassword, MaxSlots = s.MaxSlots, Name = s.Name,
        };

        public LobbySettings ToSettings() => new LobbySettings
        {
            MapSize = MapSize, Biome = Biome, TimerSeconds = TimerSeconds, Visibility = (LobbyVisibility)Visibility,
            HasPassword = HasPassword, MaxSlots = MaxSlots, Name = Name,
        };
    }

    public struct LobbySlotDto
    {
        public int Index;
        public byte Kind;                    // LobbySlotKind
        public NetPeerId Peer;
        public string Name;
        public int Faction;
        public int ColorIndex;
        public string DeckName;
        public bool DeckValid;
        public string AiDeckName;
        public bool Ready;

        public void Write(NetWriter w)
        {
            w.WriteInt(Index);
            w.WriteByte(Kind);
            w.WritePeer(Peer);
            w.WriteString(Name);
            w.WriteInt(Faction);
            w.WriteInt(ColorIndex);
            w.WriteString(DeckName);
            w.WriteBool(DeckValid);
            w.WriteString(AiDeckName);
            w.WriteBool(Ready);
        }

        public static LobbySlotDto Read(NetReader r) => new LobbySlotDto
        {
            Index = r.ReadInt(),
            Kind = SessionWire.ReadEnum(r, (byte)LobbySlotKind.Ai),
            Peer = r.ReadPeer(),
            Name = NetProtocol.ClampNickname(r.ReadString()),
            Faction = r.ReadInt(),
            ColorIndex = r.ReadInt(),
            DeckName = LobbyWire.Clamp(r.ReadString(), LobbyWire.MaxDeckName),
            DeckValid = r.ReadBool(),
            AiDeckName = LobbyWire.Clamp(r.ReadString(), LobbyWire.MaxDeckName),
            Ready = r.ReadBool(),
        };

        public static LobbySlotDto From(LobbySlot s) => new LobbySlotDto
        {
            Index = s.Index, Kind = (byte)s.Kind, Peer = s.Peer, Name = s.Name, Faction = s.Faction,
            ColorIndex = s.ColorIndex, DeckName = s.DeckName, DeckValid = s.DeckValid, AiDeckName = s.AiDeckName,
            Ready = s.Ready,
        };

        public LobbySlot ToSlot() => new LobbySlot
        {
            Index = Index, Kind = (LobbySlotKind)Kind, Peer = Peer, Name = Name, Faction = Faction,
            ColorIndex = ColorIndex, DeckName = DeckName, DeckValid = DeckValid, AiDeckName = AiDeckName, Ready = Ready,
        };
    }

    public struct LobbyStateDto
    {
        public LobbySettingsDto Settings;
        public LobbySlotDto[] Slots;
        public string MpSaveMatchId;

        public void Write(NetWriter w)
        {
            Settings.Write(w);
            if (Slots == null) w.WriteInt(-1);
            else
            {
                w.WriteInt(Slots.Length);
                for (int i = 0; i < Slots.Length; i++) Slots[i].Write(w);
            }
            w.WriteString(MpSaveMatchId);
        }

        public static LobbyStateDto Read(NetReader r)
        {
            var dto = new LobbyStateDto { Settings = LobbySettingsDto.Read(r) };
            int n = r.ReadInt();
            if (n != -1)
            {
                if (n < 0 || n > LobbyRules.SlotCount) throw new NetProtocolException("Bad lobby slot count: " + n);
                dto.Slots = new LobbySlotDto[n];
                for (int i = 0; i < n; i++)
                {
                    dto.Slots[i] = LobbySlotDto.Read(r);
                    if (dto.Slots[i].Index != i) throw new NetProtocolException("Lobby slot out of order: " + dto.Slots[i].Index);
                }
            }
            dto.MpSaveMatchId = r.ReadString();
            return dto;
        }

        public static LobbyStateDto From(LobbyState state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            var dto = new LobbyStateDto
            {
                Settings = state.Settings != null ? LobbySettingsDto.From(state.Settings) : default,
                MpSaveMatchId = state.MpSaveMatchId,
            };
            if (state.Slots != null)
            {
                dto.Slots = new LobbySlotDto[state.Slots.Length];
                for (int i = 0; i < state.Slots.Length; i++) dto.Slots[i] = LobbySlotDto.From(state.Slots[i]);
            }
            return dto;
        }

        public LobbyState ToState()
        {
            var state = new LobbyState { Settings = Settings.ToSettings(), MpSaveMatchId = MpSaveMatchId };
            state.Slots = new LobbySlot[Slots?.Length ?? 0];
            for (int i = 0; i < state.Slots.Length; i++) state.Slots[i] = Slots[i].ToSlot();
            return state;
        }
    }

    internal static class LobbyWire
    {
        internal const int MaxDeckName = 64;
        internal const int MaxLoadoutBytes = 64 * 1024;
        internal const int MaxId = 64;               // match and player ids, deck ids
        internal const int MaxHash = 64;             // a sha256 is 32 bytes
        internal static string Clamp(string s, int max) => s == null || s.Length <= max ? s : s.Substring(0, max);
    }
}
