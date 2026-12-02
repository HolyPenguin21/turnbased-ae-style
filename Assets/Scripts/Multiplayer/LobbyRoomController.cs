using System;
using System.Collections.Generic;
using Game.Cards;
using Game.Core;
using Game.Net;
using Game.Players;
using Game.Setup;
using UnityEngine;

namespace Game.Multiplayer
{
    // The lobby room (S08) between the session, LobbyRules and the window. The host owns the state: it seats members
    // as they join, applies its own actions and the clients' intents with LobbyRules, and after every change
    // broadcasts LobbyStateMsg, keeps the session's capacity (people + open slots) and updates the platform lobby.
    // A client shows the host's state and sends its actions as LobbyIntentMsg. Leaving says goodbye on the session
    // (host: Disconnect(HostLeft) to everyone; client: Disconnect(Normal)) before LobbyController.Leave closes it.
    // Starting the match (S09) hands the session over to the match: the room goes idle without leaving it.
    public sealed class LobbyRoomController
    {
        public const string HostClosedText = "The host closed the lobby.";
        public const string ConnectionLostText = "Connection to the host was lost.";
        public const string KickedText = "You were removed from the lobby.";

        private readonly LobbyController lobby;
        private readonly ILobbyRuleHooks hooks;
        private readonly HostSession host;        // null on a client
        private readonly ClientSession client;    // null on the host
        private readonly NetPeerId hostPeer;
        private readonly Dictionary<NetPeerId, int> clientPings = new Dictionary<NetPeerId, int>();
        private LobbyState state;                 // client: null until the host's first LobbyStateMsg
        private string password;                  // host: the current password (plain), null = none
        private bool detached;

        // hosted: the options the lobby was created with (host); null on a client.
        public LobbyRoomController(LobbyController lobby, ILobbyRuleHooks hooks, CreateLobbyOptions hosted)
        {
            this.lobby = lobby ?? throw new ArgumentNullException(nameof(lobby));
            this.hooks = hooks ?? throw new ArgumentNullException(nameof(hooks));
            if (hosted != null)
            {
                host = MultiplayerServices.Host ?? throw new InvalidOperationException("No host session.");
                foreach (SessionMember member in host.Roster.Members)
                    if (member.SlotIndex == 0) hostPeer = member.Peer;
                password = string.IsNullOrEmpty(hosted.Password) ? null : hosted.Password;
                state = LobbyState.Create(LobbyController.SettingsOf(hosted));
                LobbyRules.Join(state, hostPeer, host.Roster.Find(hostPeer)?.Name, hooks);
                host.MemberJoined += OnMemberJoined;
                host.MemberLeft += OnMemberLeft;
                host.MemberLost += OnMemberLost;
                host.Subscribe<LobbyIntentMsg>(OnIntent);
                // Anyone who got in between the lobby's creation and this room.
                foreach (SessionMember member in new List<SessionMember>(host.Roster.Members))
                    if (member.Peer != hostPeer) LobbyRules.Join(state, member.Peer, member.Name, hooks);
                Publish();
            }
            else
            {
                client = MultiplayerServices.Client ?? throw new InvalidOperationException("No client session.");
                client.Subscribe<LobbyStateMsg>(OnState);
                client.Subscribe<RosterUpdate>(OnRoster);
                client.Subscribe<MatchStart>(OnMatchStart);
                client.HostLeft += OnHostLeft;
                client.ConnectionLost += OnConnectionLost;
            }
        }

        public bool IsHost => host != null;
        public bool IsOpen => !detached;
        public NetPeerId LocalPeer => host != null ? hostPeer : client.LocalPeer;
        // Read-only for callers: change it through Send/ChangeSettings. Null on a client before the first state.
        public LobbyState State => state;
        public LobbySlot LocalSlot => state?.SlotOf(LocalPeer);
        public string Password => password;       // host only
        // Bumped whenever State changes (or a refused action must be redrawn); ping updates leave it alone.
        public int Version { get; private set; }

        public event Action Changed;
        // The room ended without this player choosing to leave (host left, connection lost, kicked); the text says why.
        public event Action<string> Closed;
        // Client: the host started the match; the room is already idle (the launch is OnlineMatchLauncher.OnMatchStart).
        public event Action<MatchStart> MatchStarting;

        // The local player's action: the host applies it here, a client sends it. false + error when the host refuses.
        public bool Send(LobbyIntent intent, out string error)
        {
            error = null;
            if (intent == null) throw new ArgumentNullException(nameof(intent));
            if (detached) return false;
            if (client != null)
            {
                client.Send(LobbyIntentMsg.From(intent));
                return true;
            }
            LobbySlot target = state.SlotAt(intent.SlotIndex);
            NetPeerId kicked = intent.Kind == LobbyIntentKind.Kick && target != null ? target.Peer : NetPeerId.None;
            if (!LobbyRules.Apply(state, intent, hostPeer, hostPeer, hooks, out error))
            {
                Version++;
                Changed?.Invoke();   // the window drops what it showed optimistically
                return false;
            }
            if (kicked.IsValid) host.Kick(kicked, "Kicked by the host");   // MemberLeft finds the slot already open
            Publish();
            return true;
        }

        // Host: new settings and password (null or empty = none; Invite only never has one). Ready is cleared for all.
        public bool ChangeSettings(LobbySettings settings, string newPassword, out string error)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            error = null;
            if (host == null) { error = "Only the host changes the settings."; return false; }
            settings = settings.Clone();
            string next = settings.Visibility == LobbyVisibility.InviteOnly || string.IsNullOrEmpty(newPassword) ? null : newPassword;
            settings.HasPassword = next != null;
            if (!Send(new LobbyIntent { Kind = LobbyIntentKind.ChangeSettings, Settings = settings }, out error)) return false;
            if (next != password)
            {
                password = next;
                host.SetPassword(next == null ? null : LobbyController.PasswordHash(next));
            }
            return true;
        }

        public bool CanStart(out string reason)
        {
            if (state == null) { reason = "Waiting for the host…"; return false; }
            return LobbyRules.CanStart(state, out reason);
        }

        // Host's Start: launch gets the room's state (with the humans' decks) and says whether the match went ahead;
        // then the room goes idle without leaving the session (no more kicks of the lost, state broadcasts or lobby
        // data). A launch that sent nothing leaves the room as it was.
        public bool TryStart(Func<LobbyState, bool> launch)
        {
            if (launch == null) throw new ArgumentNullException(nameof(launch));
            if (host == null || detached || !CanStart(out _)) return false;
            if (!launch(state)) return false;
            Detach();
            return true;
        }

        // Round trip to the host in ms; -1 when unknown (and for the host itself).
        public int PingOf(NetPeerId peer)
        {
            if (!peer.IsValid || peer == hostPeer && host != null) return -1;
            if (host != null) return host.Roster.Find(peer)?.PingMs ?? -1;
            return clientPings.TryGetValue(peer, out int ping) ? ping : -1;
        }

        // A client's refusal has no session event (State = Rejected): polled every frame by the window.
        public void Tick()
        {
            if (detached || client == null) return;
            if (client.State == ClientState.Rejected) Close(KickedText);
        }

        // The player leaves: a polite goodbye on the session, then the session, chat and platform lobby are closed.
        public void Leave()
        {
            if (detached) return;
            if (host != null) host.Broadcast(new Disconnect { Reason = DisconnectReason.HostLeft, Text = "The host left" });
            else if (client.State == ClientState.Connected) client.Send(new Disconnect { Reason = DisconnectReason.Normal, Text = "Left" });
            Detach();
            lobby.Leave();
        }

        private void Close(string reason)
        {
            if (detached) return;
            Detach();
            lobby.Leave();
            Closed?.Invoke(reason);
        }

        // Session message subscriptions cannot be removed: their handlers go idle.
        private void Detach()
        {
            detached = true;
            if (host != null)
            {
                host.MemberJoined -= OnMemberJoined;
                host.MemberLeft -= OnMemberLeft;
                host.MemberLost -= OnMemberLost;
            }
            if (client != null)
            {
                client.HostLeft -= OnHostLeft;
                client.ConnectionLost -= OnConnectionLost;
            }
        }

        // Host: after every change — everyone gets the state, the session admits only as many as there are seats,
        // the platform lobby shows the room.
        private void Publish()
        {
            host.Broadcast(LobbyStateMsg.From(state));
            host.MaxMembers = LobbyRules.HumanCapacity(state);
            lobby.UpdateLobbyData(state);
            Version++;
            Changed?.Invoke();
        }

        private void OnMemberJoined(NetPeerId peer)
        {
            if (detached) return;
            if (LobbyRules.Join(state, peer, host.Roster.Find(peer)?.Name, hooks) < 0)
            {
                host.Kick(peer, "Lobby is full");   // MaxMembers normally refuses before Welcome
                return;
            }
            Publish();
        }

        private void OnMemberLeft(NetPeerId peer)
        {
            if (detached) return;
            LobbyRules.Leave(state, peer);
            Publish();
        }

        // Before the match a lost member cannot come back without its token: the seat is freed at once.
        private void OnMemberLost(NetPeerId peer)
        {
            if (detached) return;
            host.Kick(peer, "Connection lost");
        }

        private void OnIntent(LobbyIntentMsg msg, NetPeerId from)
        {
            if (detached) return;
            if (LobbyRules.Apply(state, msg.ToIntent(), from, hostPeer, hooks, out string error))
            {
                Publish();
                return;
            }
            Debug.Log("[MP] Lobby action " + msg.Kind + " from " + from + " refused: " + error);
            host.SendTo(from, LobbyStateMsg.From(state));   // the sender's window drops what it showed
        }

        private void OnState(LobbyStateMsg msg, NetPeerId from)
        {
            if (detached) return;
            state = msg.State.ToState();
            Version++;
            Changed?.Invoke();
        }

        private void OnMatchStart(MatchStart msg, NetPeerId from)
        {
            if (detached) return;
            Detach();
            MatchStarting?.Invoke(msg);
        }

        private void OnRoster(RosterUpdate msg, NetPeerId from)
        {
            if (detached || msg.Members == null) return;
            clientPings.Clear();
            foreach (RosterEntry entry in msg.Members) clientPings[entry.Peer] = entry.PingMs;
            Changed?.Invoke();
        }

        private void OnHostLeft() => Close(HostClosedText);
        private void OnConnectionLost() => Close(ConnectionLostText);
    }

    // LobbyRules' questions to the game (faction, colour, decks, AI names).
    internal sealed class GameLobbyRuleHooks : ILobbyRuleHooks
    {
        private readonly GameConfig config;
        private readonly System.Random rng = new System.Random();

        public GameLobbyRuleHooks(GameConfig config)
        {
            this.config = config ?? throw new ArgumentNullException(nameof(config));
        }

        // A readable, legal deck of exactly that faction (Protocol.md §3.2).
        public bool ValidateLoadout(byte[] loadoutBytes, int faction, out string deckName)
        {
            deckName = null;
            if (!LoadoutTransfer.TryRead(loadoutBytes, config, out MatchLoadout loadout, out string error))
            {
                Debug.Log("[MP] Lobby deck refused: " + error);
                return false;
            }
            deckName = loadout.CaptureState()?.name;
            return (int)loadout.Faction == faction;
        }

        public int PickColor(LobbyState state, int slotIndex)
        {
            var taken = new List<int>();
            foreach (LobbySlot slot in state.Slots)
                if (slot != null && slot.Index != slotIndex && slot.IsOccupied) taken.Add(slot.ColorIndex);
            return PlayerSlotRules.PickColorIndex(slotIndex, taken, rng);
        }

        public int RandomFaction() => (int)Faction.Random;

        public bool IsSelectableFaction(int faction, bool human) =>
            Array.IndexOf(DeckRules.PlayableFactions, (Faction)faction) >= 0 || !human && faction == (int)Faction.Random;

        public bool IsSelectableColor(int colorIndex) => PlayerSlotRules.IsColorFree(colorIndex, null);

        public int HumanFaction() => (int)Faction.IronConcord;

        public string PickAiName(LobbyState state)
        {
            var taken = new List<string>();
            foreach (LobbySlot slot in state.Slots)
                if (slot != null && slot.IsOccupied && slot.Name != null) taken.Add(slot.Name);
            return PlayerSlotRules.PickNickname(taken, rng);
        }
    }
}
