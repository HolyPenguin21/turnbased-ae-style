using System;
using System.Collections.Generic;
using Game.Cards;
using Game.Core;
using Game.Map;
using Game.Net;
using Game.Net.Chat;
using Game.Players;
using Game.Setup;
using Game.Terrain;
using Game.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.Multiplayer
{
    // The start of an online match (S09, Protocol.md §3.2). The host turns the room into a roster (ids, real factions,
    // authored AI decks), the map seed and the weather, sends MatchStart to everyone and then goes the same way as every
    // client: OnMatchStart builds the same players, seeds map generation, hands placement to OnlineSetupAuthority and
    // loads the Game scene. Beyond the plan's contract (owner's answer 2026-12-02): both take the GameConfig and report
    // whether they went ahead, with a text when something failed.
    public static class OnlineMatchLauncher
    {
        public const string StartLog = "[MP] Match start ";

        // Host: lobby is the room's own state (with the humans' decks). Seat order = setup order; the host is seat 0.
        // false: nothing was sent, the room stays as it was. true: MatchStart left the room; error is set only when the
        // host itself could not start afterwards (everyone was told to stop and the session is closed).
        public static bool StartAsHost(LobbyState lobby, GameConfig config, out string error)
        {
            error = null;
            if (config == null) throw new ArgumentNullException(nameof(config));
            HostSession host = MultiplayerServices.Host;
            if (host == null || lobby?.Settings == null) { error = "There is no lobby to start."; return false; }
            var rng = new System.Random();
            if (!TryBuildRoster(lobby, config, rng, out List<PlayerSetupData> roster, out error)) return false;
            MatchWeatherConditions weather = GameSession.ResolveWeather();
            var start = new MatchStart
            {
                MatchId = Guid.NewGuid().ToString("N"),
                Roster = ToDtos(roster, lobby),
                MapSize = lobby.Settings.MapSize,
                Biome = lobby.Settings.Biome,
                WeatherProfile = (int)weather.Profile,
                WeatherSeed = weather.Seed,
                MapSeed = rng.Next(),
                TurnTimerSeconds = lobby.Settings.TimerSeconds,
                FirstCanonSeq = 1,
            };
            // The host reads the message back exactly as a client will before anyone is told.
            if (!TryReadRoster(start, config, LocalPeer(), out _, out error)) return false;

            host.Broadcast(start);
            host.MaxMembers = host.Roster.Count;   // nobody new joins a running match; a return keeps its token
            MultiplayerServices.Platform?.Lobbies.SetData("state", "ingame");
            if (OnMatchStart(start, config, out error)) return true;
            MultiplayerServices.BroadcastMatchError(host, error);
            MultiplayerServices.EndSessionAndLeaveLobby();
            return true;
        }

        // Everyone (the host too): from MatchStart to the Game scene. A client that cannot start leaves the session.
        public static bool OnMatchStart(MatchStart message, GameConfig config, out string error)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            bool isHost = MultiplayerServices.Host != null;
            if (!isHost && MultiplayerServices.Client == null) { error = "Not connected."; return false; }
            if (Prepare(message, config, isHost, out error))
            {
                Debug.Log(StartLog + message.MatchId + (isHost ? " (host)" : " (client)"));
                // The match channel starts with the match (a new channel starts empty), before any line of it: a client's
                // scene may load after the host's first lines; the panel of each loaded scene binds to it (S11c).
                ChatBridge.Service?.SetChannel(ChatChannel.Match);
                SceneManager.sceneLoaded -= BindMatchScene;
                SceneManager.sceneLoaded += BindMatchScene;
                SceneLoadCurtain.LoadScene(SceneNames.Game, config.PickLoadingScreenImage());
                return true;
            }
            Debug.LogWarning("[MP] The match cannot start here: " + error);
            NetMatchContext.End();
            GameSession.ClearMatch();
            if (!isHost) MultiplayerServices.EndSessionAndLeaveLobby(MultiplayerServices.Client);
            return false;
        }

        // Every load of the Game scene in an online match (the first one and each reload for a canon): the scene's views
        // of what lives with the session.
        private static void BindMatchScene(Scene scene, LoadSceneMode mode)
        {
            if (!NetMatchContext.IsOnline || scene.name != SceneNames.Game) return;
            BindMatchChat();
            BindTurnFeed();
        }

        // The scene's chat panel shows the match's chat (S11c). The chat lives with the session, so a reload brings its
        // lines back.
        private static void BindMatchChat()
        {
            ChatService chat = ChatBridge.Service;
            if (chat == null) return;
            ChatPanelUI panel = UnityEngine.Object.FindAnyObjectByType<ChatPanelUI>();
            if (panel == null) { Debug.Log("[MP] No chat panel in the Game scene"); return; }
            panel.Bind(chat, peer => NetMatchContext.PlayerOf(peer)?.ColorIndex);
        }

        // The scene's TurnFeedPresenter shows the others' turns that reach the match's coordinator (S14b).
        private static void BindTurnFeed()
        {
            OnlineTurnCoordinator coordinator = NetMatchContext.TurnCoordinator;
            if (coordinator == null) return;
            TurnFeedPresenter presenter = UnityEngine.Object.FindAnyObjectByType<TurnFeedPresenter>();
            // Until the scene object is placed (UI_Assembly) the others' turns show only as their result.
            if (presenter == null) { Debug.LogWarning("[MP] No TurnFeedPresenter in the Game scene: the others' turns are not shown"); return; }
            coordinator.ShowFeedIn(presenter.Enqueue);
        }

        private static bool Prepare(MatchStart message, GameConfig config, bool isHost, out string error)
        {
            NetPeerId local = LocalPeer();
            if (!TryReadRoster(message, config, local, out List<PlayerSetupData> players, out error)) return false;
            if (!Enum.IsDefined(typeof(MapSize), message.MapSize) || !Enum.IsDefined(typeof(Biome), message.Biome)
                || !MatchWeatherConditions.IsValid((MatchWeatherProfile)message.WeatherProfile))
            { error = "The match settings are not known to this version."; return false; }

            var peers = new Dictionary<string, NetPeerId>(StringComparer.Ordinal);
            var clients = new List<NetPeerId>();
            string localId = null;
            foreach (RosterPlayerDto dto in message.Roster)
            {
                if (!dto.Peer.IsValid) continue;
                peers[dto.PlayerId] = dto.Peer;
                if (dto.Peer == local) localId = dto.PlayerId;
                else clients.Add(dto.Peer);
            }
            NetMatchContext.Begin(message.MatchId, localId, peers, isHost);
            // The match's one turn coordinator, before any scene of the match exists (S10b): it outlives every reload
            // for a canon; NetMatchContext.End disposes it.
            NetMatchContext.UseTurnCoordinator(new OnlineTurnCoordinator());
            OnlineControlMapper.Apply(players, localId);
            if (!GameSession.TryPrepareOnlineMatch(players, config, message.MatchId, out error)) return false;
            // After the prepare: a new launch clears every map condition (as CampaignMatchBridge does it).
            GameSession.SelectedMapSize = (MapSize)message.MapSize;
            GameSession.SelectedBiome = (Biome)message.Biome;
            GameSession.SelectedWeather = new MatchWeatherConditions((MatchWeatherProfile)message.WeatherProfile,
                message.WeatherSeed);
            MapGenerationRandomSource.UseSeed(message.MapSeed);
            CitadelSetupController.AuthorityOverride = new OnlineSetupAuthority(
                isHost ? MultiplayerServices.Host : null, isHost ? null : MultiplayerServices.Client,
                message.MatchId, message.Roster[0].PlayerId, isHost ? clients : null);
            return true;
        }

        // The room's occupied seats in order: new ids, Random resolved, decks read back, AI decks picked (host only).
        internal static bool TryBuildRoster(LobbyState lobby, GameConfig config, System.Random rng,
            out List<PlayerSetupData> roster, out string error)
        {
            roster = new List<PlayerSetupData>();
            error = null;
            foreach (LobbySlot slot in lobby.Slots ?? Array.Empty<LobbySlot>())
            {
                if (slot == null || !slot.IsOccupied) continue;
                var player = new PlayerSetupData
                {
                    PlayerId = Guid.NewGuid().ToString("N"),
                    Nickname = slot.Name,
                    ColorIndex = slot.ColorIndex,
                    Faction = PlayerSlotRules.ResolveRandomFaction((Faction)slot.Faction, rng),
                    Control = slot.Kind == LobbySlotKind.Human
                        ? slot.Index == 0 ? PlayerControl.LocalHuman : PlayerControl.RemoteHuman
                        : PlayerControl.Ai,
                    AiDeckName = slot.Kind == LobbySlotKind.Ai ? slot.AiDeckName : null,
                };
                if (player.IsHuman)
                {
                    if (!LoadoutTransfer.TryRead(slot.LoadoutBytes, config, out MatchLoadout loadout, out error))
                    { error = "The deck of " + slot.Name + " cannot be read: " + error; return false; }
                    player.MatchLoadout = loadout;
                }
                roster.Add(player);
            }
            if (roster.Count == 0 || roster[0].Control != PlayerControl.LocalHuman)
            { error = "The host must sit in the first seat."; return false; }
            GameSession.AssignAiDecks(roster, config.collectionDeckCatalog);
            return true;
        }

        // MatchStart's roster as this machine's players: the host's ids, factions and decks; local = this peer.
        internal static bool TryReadRoster(MatchStart message, GameConfig config, NetPeerId local,
            out List<PlayerSetupData> players, out string error)
        {
            players = new List<PlayerSetupData>();
            error = null;
            if (message == null || string.IsNullOrEmpty(message.MatchId) || message.Roster == null || message.Roster.Length == 0)
            { error = "The match start is incomplete."; return false; }
            bool localSeated = false;
            foreach (RosterPlayerDto dto in message.Roster)
            {
                var player = new PlayerSetupData
                {
                    PlayerId = dto.PlayerId,
                    Nickname = dto.Nickname,
                    ColorIndex = dto.ColorIndex,
                    Faction = (Faction)dto.Faction,
                    Control = !dto.Peer.IsValid ? PlayerControl.Ai
                        : dto.Peer == local ? PlayerControl.LocalHuman : PlayerControl.RemoteHuman,
                    AiDeckName = dto.Peer.IsValid ? null : dto.AiDeckName,
                };
                if (player.Control == PlayerControl.LocalHuman) localSeated = true;
                if (player.IsHuman)
                {
                    if (!LoadoutTransfer.TryRead(dto.LoadoutBytes, config, out MatchLoadout loadout, out error))
                    { error = "The deck of " + dto.Nickname + " cannot be read: " + error; return false; }
                    player.MatchLoadout = loadout;
                }
                players.Add(player);
            }
            if (!localSeated) { error = "This player has no seat in the match."; return false; }
            if (!message.Roster[0].Peer.IsValid) { error = "The host's seat is missing."; return false; }
            return true;
        }

        internal static RosterPlayerDto[] ToDtos(List<PlayerSetupData> roster, LobbyState lobby)
        {
            var dtos = new RosterPlayerDto[roster.Count];
            int i = 0;
            foreach (LobbySlot slot in lobby.Slots)
            {
                if (slot == null || !slot.IsOccupied) continue;
                PlayerSetupData p = roster[i];
                dtos[i++] = new RosterPlayerDto
                {
                    PlayerId = p.PlayerId,
                    Peer = slot.Kind == LobbySlotKind.Human ? slot.Peer : NetPeerId.None,
                    Nickname = p.Nickname,
                    ColorIndex = p.ColorIndex,
                    Faction = (int)p.Faction,
                    AiDeckName = p.AiDeckName,
                    LoadoutBytes = slot.Kind == LobbySlotKind.Human ? slot.LoadoutBytes : null,
                };
            }
            return dtos;
        }

        // The host's own peer (HostSession.HostPeer); a client's comes from Welcome.
        private static NetPeerId LocalPeer() =>
            MultiplayerServices.Host?.HostPeer ?? MultiplayerServices.Client?.LocalPeer ?? NetPeerId.None;
    }
}
