#if STEAMWORKS_NET
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using Steamworks;

namespace Game.Net.Steam
{
    // ILobbyService over ISteamMatchmaking. Lobby data keys are Protocol.md §4 (game, ver, name, host, players, max,
    // map, biome, timer, pwd, state, mpsave); "game" is always SteamConfig.GameKey (AppID 480 is shared), and a lobby
    // without it is never listed or joined. Lobby id = the lobby's SteamID64 in decimal.
    // Callbacks are invoked from SteamAPI.RunCallbacks (SteamBootstrap.Update) on the main thread. A newer request of
    // the same kind (or Leave for Create/Join) ends the previous one with an error instead of leaving it unanswered.
    public sealed class SteamLobbyService : ILobbyService, IDisposable
    {
        public const string KeyGame = "game";
        public const int MaxSearchResults = 50;
        // Friend lobbies are read one by one (RequestLobbyData); a friend's lobby that does not answer is skipped.
        public const long FriendLobbyTimeoutMs = 5000;
        private const string LaunchLobbyArgument = "+connect_lobby";

        private readonly IPlatformIdentity identity;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly CallResult<LobbyCreated_t> createResult;
        private readonly CallResult<LobbyMatchList_t> listResult;
        private readonly CallResult<LobbyEnter_t> enterResult;
        private readonly Callback<LobbyDataUpdate_t> dataUpdated;
        private readonly Callback<GameLobbyJoinRequested_t> joinRequested;

        private CSteamID lobby = CSteamID.Nil;   // the lobby this client created or joined; Nil outside
        private bool isOwner;
        private string launchLobbyId;            // "+connect_lobby <id>" from a launch through an invite

        private Action<bool, string, string> createDone;
        private LobbyCreateRequest createRequest;
        private Action<bool, LobbyInfo, string> joinDone;

        // The running search: the public list and the friends' lobbies are merged by id.
        private sealed class SearchState
        {
            public LobbySearchFilter Filter;
            public Action<IReadOnlyList<LobbyInfo>, string> Done;
            public readonly Dictionary<ulong, LobbyInfo> Found = new Dictionary<ulong, LobbyInfo>();
            public readonly HashSet<ulong> FriendLobbies = new HashSet<ulong>();
            public bool ListDone;
            public string Error;
            public long FriendDeadlineMs;
        }

        private SearchState search;

        // Requires an initialized Steam API (SteamNetPlatform.TryInitialize).
        public SteamLobbyService(IPlatformIdentity identity, string[] commandLineArgs)
        {
            this.identity = identity ?? throw new ArgumentNullException(nameof(identity));
            createResult = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
            listResult = CallResult<LobbyMatchList_t>.Create(OnLobbyList);
            enterResult = CallResult<LobbyEnter_t>.Create(OnLobbyEntered);
            dataUpdated = Callback<LobbyDataUpdate_t>.Create(OnLobbyDataUpdated);
            joinRequested = Callback<GameLobbyJoinRequested_t>.Create(OnJoinRequested);
            launchLobbyId = ArgumentValue(commandLineArgs, LaunchLobbyArgument);
        }

        // Steam overlay invites (GameLobbyJoinRequested_t) and a launch through an invite (+connect_lobby, raised on the
        // first Tick that has a subscriber).
        public event Action<string> JoinRequestedExternally;

        public void Create(LobbyCreateRequest request, Action<bool, string, string> done)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (done == null) throw new ArgumentNullException(nameof(done));
            Leave();
            createRequest = request;
            createDone = done;
            createResult.Set(SteamMatchmaking.CreateLobby(ToSteam(request.Visibility), request.MaxMembers));
        }

        public void Search(LobbySearchFilter filter, Action<IReadOnlyList<LobbyInfo>, string> done)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            filter = filter ?? new LobbySearchFilter();
            EndSearch("Cancelled by a newer search.");
            search = new SearchState { Filter = filter, Done = done, FriendDeadlineMs = clock.ElapsedMilliseconds + FriendLobbyTimeoutMs };

            SteamMatchmaking.AddRequestLobbyListStringFilter(KeyGame, SteamConfig.GameKey, ELobbyComparison.k_ELobbyComparisonEqual);
            if (!string.IsNullOrEmpty(filter.BuildHash))
                SteamMatchmaking.AddRequestLobbyListStringFilter("ver", filter.BuildHash, ELobbyComparison.k_ELobbyComparisonEqual);
            SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
            SteamMatchmaking.AddRequestLobbyListResultCountFilter(MaxSearchResults);
            if (!filter.ShowFull) SteamMatchmaking.AddRequestLobbyListFilterSlotsAvailable(1);
            listResult.Set(SteamMatchmaking.RequestLobbyList());

            // Friends' lobbies are not in RequestLobbyList (Friends only / Invite only): ask each one for its data.
            int friends = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
            for (int i = 0; i < friends; i++)
            {
                CSteamID friend = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                if (!SteamFriends.GetFriendGamePlayed(friend, out FriendGameInfo_t game)) continue;
                if (game.m_gameID.AppID().m_AppId != SteamConfig.AppId || !game.m_steamIDLobby.IsValid()) continue;
                ulong id = game.m_steamIDLobby.m_SteamID;
                if (search.FriendLobbies.Contains(id)) continue;
                if (SteamMatchmaking.RequestLobbyData(game.m_steamIDLobby)) search.FriendLobbies.Add(id);
            }
            TryFinishSearch();
        }

        public void Join(string lobbyId, Action<bool, LobbyInfo, string> done)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            if (!ulong.TryParse(lobbyId, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id)
                || !new CSteamID(id).IsValid())
            {
                done(false, null, "The lobby is no longer available.");
                return;
            }
            Leave();
            joinDone = done;
            enterResult.Set(SteamMatchmaking.JoinLobby(new CSteamID(id)));
        }

        // Leaves the current lobby (the owner's lobby passes to another member or closes) and ends a pending
        // Create/Join with an error.
        public void Leave()
        {
            CancelPending();
            if (lobby.IsValid()) SteamMatchmaking.LeaveLobby(lobby);
            lobby = CSteamID.Nil;
            isOwner = false;
        }

        private void CancelPending()
        {
            if (createDone != null)
            {
                createResult.Cancel();
                Finish(ref createDone, false, null, "Cancelled.");
                createRequest = null;
            }
            if (joinDone != null)
            {
                enterResult.Cancel();
                Action<bool, LobbyInfo, string> done = joinDone;
                joinDone = null;
                done(false, null, "Cancelled.");
            }
        }

        // Only the owner changes lobby data (Steam refuses others); "game" is fixed; null removes a key.
        public void SetData(string key, string value)
        {
            if (!isOwner || key == null || key == KeyGame) return;
            if (value == null) SteamMatchmaking.DeleteLobbyData(lobby, key);
            else SteamMatchmaking.SetLobbyData(lobby, key, value);
        }

        public string GetData(string key)
        {
            if (!lobby.IsValid() || key == null) return null;
            return NullIfEmpty(SteamMatchmaking.GetLobbyData(lobby, key));
        }

        public void Tick()
        {
            if (launchLobbyId != null && JoinRequestedExternally != null)
            {
                string id = launchLobbyId;
                launchLobbyId = null;
                JoinRequestedExternally(id);
            }
            if (search != null && search.FriendLobbies.Count > 0 && clock.ElapsedMilliseconds >= search.FriendDeadlineMs)
            {
                search.FriendLobbies.Clear();
                TryFinishSearch();
            }
        }

        // Drops the Steam callbacks without calling Steam (it may be shut down already); SteamNetPlatform.Shutdown
        // leaves the lobby first while Steam is up.
        public void Dispose()
        {
            CancelPending();
            EndSearch("Cancelled.");
            lobby = CSteamID.Nil;
            isOwner = false;
            createResult.Dispose();
            listResult.Dispose();
            enterResult.Dispose();
            dataUpdated.Dispose();
            joinRequested.Dispose();
        }

        private void OnLobbyCreated(LobbyCreated_t created, bool ioFailure)
        {
            if (createDone == null) return;
            LobbyCreateRequest request = createRequest;
            createRequest = null;
            if (ioFailure || created.m_eResult != EResult.k_EResultOK)
            {
                Finish(ref createDone, false, null,
                    "Steam could not create the lobby (" + (ioFailure ? "I/O failure" : created.m_eResult.ToString()) + ").");
                return;
            }
            lobby = new CSteamID(created.m_ulSteamIDLobby);
            isOwner = true;
            var data = new Dictionary<string, string>(StringComparer.Ordinal);
            if (request.Data != null)
                foreach (KeyValuePair<string, string> pair in request.Data)
                    if (pair.Key != null && pair.Value != null) data[pair.Key] = pair.Value;
            if (!data.ContainsKey("name") && request.Name != null) data["name"] = request.Name;
            if (!data.ContainsKey("host")) data["host"] = identity.DisplayName ?? "";
            if (!data.ContainsKey("max")) data["max"] = request.MaxMembers.ToString(CultureInfo.InvariantCulture);
            data[KeyGame] = SteamConfig.GameKey;
            foreach (KeyValuePair<string, string> pair in data) SteamMatchmaking.SetLobbyData(lobby, pair.Key, pair.Value);
            Finish(ref createDone, true, lobby.m_SteamID.ToString(CultureInfo.InvariantCulture), null);
        }

        private void OnLobbyList(LobbyMatchList_t list, bool ioFailure)
        {
            if (search == null) return;
            if (ioFailure) search.Error = "Steam lobby search failed.";
            else
                for (int i = 0; i < list.m_nLobbiesMatching; i++)
                    Collect(SteamMatchmaking.GetLobbyByIndex(i), false);
            search.ListDone = true;
            TryFinishSearch();
        }

        // Answers RequestLobbyData for friends' lobbies; also raised for data changes of the lobby this client is in.
        private void OnLobbyDataUpdated(LobbyDataUpdate_t update)
        {
            if (search == null || update.m_ulSteamIDLobby != update.m_ulSteamIDMember) return;
            if (!search.FriendLobbies.Remove(update.m_ulSteamIDLobby)) return;
            if (update.m_bSuccess != 0) Collect(new CSteamID(update.m_ulSteamIDLobby), true);
            TryFinishSearch();
        }

        private void OnLobbyEntered(LobbyEnter_t entered, bool ioFailure)
        {
            if (joinDone == null) return;
            var id = new CSteamID(entered.m_ulSteamIDLobby);
            Action<bool, LobbyInfo, string> done = joinDone;
            joinDone = null;
            if (ioFailure || entered.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                done(false, null, "Could not join the lobby ("
                    + (ioFailure ? "I/O failure" : ((EChatRoomEnterResponse)entered.m_EChatRoomEnterResponse).ToString()) + ").");
                return;
            }
            if (SteamMatchmaking.GetLobbyData(id, KeyGame) != SteamConfig.GameKey)
            {
                SteamMatchmaking.LeaveLobby(id);
                done(false, null, "Not a Rustmarch lobby.");
                return;
            }
            lobby = id;
            CSteamID owner = SteamMatchmaking.GetLobbyOwner(id);
            isOwner = owner.m_SteamID == identity.LocalPeer.Value;
            LobbyInfo info = ToInfo(id, false);
            info.Owner = new NetPeerId(owner.m_SteamID);
            info.HostAddress = owner.m_SteamID.ToString(CultureInfo.InvariantCulture);
            done(true, info, null);
        }

        private void OnJoinRequested(GameLobbyJoinRequested_t request) =>
            JoinRequestedExternally?.Invoke(request.m_steamIDLobby.m_SteamID.ToString(CultureInfo.InvariantCulture));

        // Friends' lobbies skip the server-side filters: the same rules are applied here to both sources.
        private void Collect(CSteamID id, bool isFriendLobby)
        {
            if (SteamMatchmaking.GetLobbyData(id, KeyGame) != SteamConfig.GameKey) return;
            LobbyInfo info = ToInfo(id, isFriendLobby);
            LobbySearchFilter filter = search.Filter;
            if (!string.IsNullOrEmpty(filter.BuildHash) && !string.Equals(filter.BuildHash, info.BuildHash, StringComparison.Ordinal))
                return;
            if (!filter.ShowFull && info.Max > 0 && info.Players >= info.Max) return;
            if (!filter.ShowPassworded && info.HasPassword) return;
            if (search.Found.TryGetValue(id.m_SteamID, out LobbyInfo known)) known.IsFriendLobby |= isFriendLobby;
            else search.Found.Add(id.m_SteamID, info);
        }

        private void TryFinishSearch()
        {
            if (search == null || !search.ListDone || search.FriendLobbies.Count > 0) return;
            var result = new List<LobbyInfo>(search.Found.Values);
            result.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            Action<IReadOnlyList<LobbyInfo>, string> done = search.Done;
            string error = search.Error;
            search = null;
            done(result, error);
        }

        private void EndSearch(string error)
        {
            if (search == null) return;
            listResult.Cancel();
            Action<IReadOnlyList<LobbyInfo>, string> done = search.Done;
            search = null;
            done(new List<LobbyInfo>(), error);
        }

        // Owner and HostAddress are known only to members (Join fills them).
        private static LobbyInfo ToInfo(CSteamID id, bool isFriendLobby)
        {
            int players = Int(id, "players", SteamMatchmaking.GetNumLobbyMembers(id));
            int max = Int(id, "max", SteamMatchmaking.GetLobbyMemberLimit(id));
            return new LobbyInfo
            {
                Id = id.m_SteamID.ToString(CultureInfo.InvariantCulture),
                Name = Get(id, "name"),
                HostName = Get(id, "host"),
                Map = Get(id, "map"),
                Biome = Get(id, "biome"),
                BuildHash = Get(id, "ver"),
                MpSaveMatchId = Get(id, "mpsave"),
                Players = players,
                Max = max,
                TimerSeconds = Int(id, "timer", 0),
                HasPassword = Get(id, "pwd") == "1",
                InGame = Get(id, "state") == "ingame",
                IsFriendLobby = isFriendLobby,
            };
        }

        private static string Get(CSteamID id, string key) => NullIfEmpty(SteamMatchmaking.GetLobbyData(id, key));

        private static int Int(CSteamID id, string key, int fallback) =>
            int.TryParse(Get(id, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

        private static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;

        private static ELobbyType ToSteam(LobbyVisibility visibility)
        {
            switch (visibility)
            {
                case LobbyVisibility.FriendsOnly: return ELobbyType.k_ELobbyTypeFriendsOnly;
                case LobbyVisibility.InviteOnly: return ELobbyType.k_ELobbyTypePrivate;
                default: return ELobbyType.k_ELobbyTypePublic;
            }
        }

        private static void Finish(ref Action<bool, string, string> done, bool ok, string id, string error)
        {
            Action<bool, string, string> callback = done;
            done = null;
            callback(ok, id, error);
        }

        private static string ArgumentValue(string[] args, string flag)
        {
            if (args == null) return null;
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], flag, StringComparison.Ordinal)) return args[i + 1];
            return null;
        }
    }
}
#endif
