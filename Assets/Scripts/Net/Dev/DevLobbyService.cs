using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Game.Net.Dev
{
    // File-based lobby registry for several instances on one PC: one "<lobbyId>.lobby" file per lobby in a shared
    // directory, "key=value" per line ('\' escapes '\', '=', and line breaks). The keys are the platform lobby data
    // (Protocol.md §4: game, ver, name, host, players, max, map, biome, timer, pwd, state, mpsave) plus the reserved
    // keys below. The host rewrites HeartbeatMs every HeartbeatIntervalMs from Tick; Search hides lobbies whose heartbeat
    // is older than StaleAfterMs. The clock must be shared by every instance (wall-clock milliseconds), because the
    // heartbeat written by one process is compared with the clock of another.
    // Callbacks are invoked synchronously, before the call returns.
    public sealed class DevLobbyService : ILobbyService
    {
        public const string DirectoryName = "rustmarch-dev-lobbies";
        public const string FileExtension = ".lobby";
        public const long HeartbeatIntervalMs = 2000, StaleAfterMs = 10_000;
        public const string KeyHostAddress = "HostAddress", KeyHeartbeat = "HeartbeatMs", KeyOwner = "Owner",
            KeyVisibility = "Visibility";

        private readonly string directory;
        private readonly IPlatformIdentity identity;
        private readonly Func<long> clockMs;
        private string lobbyId;                     // the lobby this instance created or joined; null outside
        private bool isOwner;
        private Dictionary<string, string> data;    // the current lobby's keys (owner: authoritative copy)
        private long lastHeartbeatMs;

        // directory: null → Path.GetTempPath()/rustmarch-dev-lobbies (tests pass their own).
        public DevLobbyService(string directory, IPlatformIdentity identity, Func<long> clockMs)
        {
            this.directory = directory ?? DefaultDirectory();
            this.identity = identity ?? throw new ArgumentNullException(nameof(identity));
            this.clockMs = clockMs ?? throw new ArgumentNullException(nameof(clockMs));
        }

        public static string DefaultDirectory() => Path.Combine(Path.GetTempPath(), DirectoryName);

        public string LobbyDirectory => directory;

        // The port written into HostAddress on Create. DevNetPlatform points it at its listening transport; 0 = no
        // listening transport (Create fails). Unset: TcpDevTransport.DefaultPort.
        internal Func<int> ListenPort { get; set; }

        // Never raised: the Dev platform has no invites.
        public event Action<string> JoinRequestedExternally { add { } remove { } }

        public void Create(LobbyCreateRequest request, Action<bool, string, string> done)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (done == null) throw new ArgumentNullException(nameof(done));
            int port = ListenPort != null ? ListenPort() : TcpDevTransport.DefaultPort;
            if (port <= 0)
            {
                done(false, null, "Listen before creating a lobby.");
                return;
            }
            Leave();
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            if (request.Data != null)
                foreach (KeyValuePair<string, string> pair in request.Data)
                    if (!IsReserved(pair.Key) && pair.Value != null) fields[pair.Key] = pair.Value;
            if (!fields.ContainsKey("name") && request.Name != null) fields["name"] = request.Name;
            if (!fields.ContainsKey("host")) fields["host"] = identity.DisplayName ?? "";
            if (!fields.ContainsKey("max")) fields["max"] = request.MaxMembers.ToString(CultureInfo.InvariantCulture);
            fields[KeyOwner] = identity.LocalPeer.Value.ToString(CultureInfo.InvariantCulture);
            fields[KeyVisibility] = request.Visibility.ToString();
            fields[KeyHostAddress] = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);

            string id = Guid.NewGuid().ToString("N");
            long now = clockMs();
            fields[KeyHeartbeat] = now.ToString(CultureInfo.InvariantCulture);
            try
            {
                System.IO.Directory.CreateDirectory(directory);
                WriteFile(PathOf(id), fields);
            }
            catch (Exception ex)
            {
                done(false, null, "Cannot write the lobby file: " + ex.Message);
                return;
            }
            lobbyId = id;
            isOwner = true;
            data = fields;
            lastHeartbeatMs = now;
            done(true, id, null);
        }

        public void Search(LobbySearchFilter filter, Action<IReadOnlyList<LobbyInfo>, string> done)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            var found = new List<LobbyInfo>();
            if (!System.IO.Directory.Exists(directory))
            {
                done(found, null);
                return;
            }
            long now = clockMs();
            foreach (string path in System.IO.Directory.GetFiles(directory, "*" + FileExtension))
            {
                if (!string.Equals(Path.GetExtension(path), FileExtension, StringComparison.Ordinal)) continue;
                Dictionary<string, string> fields = TryReadFile(path);
                if (fields == null || IsStale(fields, now)) continue;
                LobbyInfo info = ToInfo(Path.GetFileNameWithoutExtension(path), fields);
                if (filter != null && !Passes(filter, info)) continue;
                found.Add(info);
            }
            found.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            done(found, null);
        }

        public void Join(string lobbyId, Action<bool, LobbyInfo, string> done)
        {
            if (done == null) throw new ArgumentNullException(nameof(done));
            Dictionary<string, string> fields = IsValidId(lobbyId) ? TryReadFile(PathOf(lobbyId)) : null;
            if (fields == null || IsStale(fields, clockMs()))
            {
                done(false, null, "The lobby is no longer available.");
                return;
            }
            Leave();
            this.lobbyId = lobbyId;
            isOwner = false;
            data = fields;
            done(true, ToInfo(lobbyId, fields), null);
        }

        // The owner deletes the lobby file; a member only forgets the lobby.
        public void Leave()
        {
            if (lobbyId == null) return;
            if (isOwner)
                try { File.Delete(PathOf(lobbyId)); }
                catch (Exception) { } // a stale file disappears from Search by its heartbeat
            lobbyId = null;
            isOwner = false;
            data = null;
        }

        // Only the owner changes lobby data (as on Steam); reserved keys are not data.
        public void SetData(string key, string value)
        {
            if (!isOwner || key == null || IsReserved(key)) return;
            if (value == null) data.Remove(key);
            else data[key] = value;
            TryWrite();
        }

        // Search shows every Dev lobby; the visibility is only recorded (reserved key) like Create does.
        public void SetVisibility(LobbyVisibility visibility)
        {
            if (!isOwner) return;
            data[KeyVisibility] = visibility.ToString();
            TryWrite();
        }

        // The Dev registry has no member limit of its own: the session refuses a full lobby (HostSession.MaxMembers).
        public void SetMemberLimit(int maxMembers) { }

        // The Dev platform has no invites.
        public bool ShowInviteDialog() => false;

        public string GetData(string key)
        {
            if (lobbyId == null || key == null) return null;
            if (!isOwner)
            {
                Dictionary<string, string> fresh = TryReadFile(PathOf(lobbyId));
                if (fresh != null) data = fresh;
            }
            return data.TryGetValue(key, out string value) ? value : null;
        }

        public void Tick()
        {
            if (!isOwner) return;
            if (clockMs() - lastHeartbeatMs >= HeartbeatIntervalMs) TryWrite();
        }

        private void TryWrite()
        {
            long now = clockMs();
            data[KeyHeartbeat] = now.ToString(CultureInfo.InvariantCulture);
            try
            {
                WriteFile(PathOf(lobbyId), data);
                lastHeartbeatMs = now;
            }
            catch (Exception) { } // a reader held the file: the next Tick writes again
        }

        private string PathOf(string id) => Path.Combine(directory, id + FileExtension);

        private static bool IsReserved(string key) =>
            key == KeyHostAddress || key == KeyHeartbeat || key == KeyOwner || key == KeyVisibility;

        // Lobby ids are Guid "N" strings: never a path.
        private static bool IsValidId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
            foreach (char ch in id)
                if (!(ch >= '0' && ch <= '9' || ch >= 'a' && ch <= 'z' || ch >= 'A' && ch <= 'Z')) return false;
            return true;
        }

        private static bool IsStale(Dictionary<string, string> fields, long now) =>
            !fields.TryGetValue(KeyHeartbeat, out string s)
            || !long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long heartbeat)
            || now - heartbeat > StaleAfterMs;

        private static bool Passes(LobbySearchFilter filter, LobbyInfo info)
        {
            if (!string.IsNullOrEmpty(filter.BuildHash) && !string.Equals(filter.BuildHash, info.BuildHash, StringComparison.Ordinal))
                return false;
            if (!filter.ShowFull && info.Max > 0 && info.Players >= info.Max) return false;
            if (!filter.ShowPassworded && info.HasPassword) return false;
            return true;
        }

        private static LobbyInfo ToInfo(string id, Dictionary<string, string> f)
        {
            ulong.TryParse(Get(f, KeyOwner), NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong owner);
            return new LobbyInfo
            {
                Id = id,
                Name = Get(f, "name"),
                HostName = Get(f, "host"),
                Map = Get(f, "map"),
                Biome = Get(f, "biome"),
                BuildHash = Get(f, "ver"),
                MpSaveMatchId = Get(f, "mpsave"),
                HostAddress = Get(f, KeyHostAddress),
                Players = Int(f, "players"),
                Max = Int(f, "max"),
                TimerSeconds = Int(f, "timer"),
                HasPassword = Get(f, "pwd") == "1",
                InGame = Get(f, "state") == "ingame",
                IsFriendLobby = false,
                Owner = new NetPeerId(owner),
            };
        }

        private static string Get(Dictionary<string, string> f, string key) =>
            f.TryGetValue(key, out string value) ? value : null;

        private static int Int(Dictionary<string, string> f, string key) =>
            int.TryParse(Get(f, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

        // Writes a temporary file and swaps it in, so a reader never sees half a lobby.
        private static void WriteFile(string path, Dictionary<string, string> fields)
        {
            var text = new StringBuilder();
            foreach (KeyValuePair<string, string> pair in fields)
                text.Append(Escape(pair.Key)).Append('=').Append(Escape(pair.Value)).Append('\n');
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, text.ToString(), new UTF8Encoding(false));
            try
            {
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        // Null when the file is missing, unreadable right now or malformed.
        private static Dictionary<string, string> TryReadFile(string path)
        {
            string text;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    text = reader.ReadToEnd();
            }
            catch (Exception) { return null; }
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string line in text.Split('\n'))
            {
                if (line.Length == 0) continue;
                int split = UnescapedEquals(line);
                if (split < 0) return null;
                fields[Unescape(line.Substring(0, split))] = Unescape(line.Substring(split + 1));
            }
            return fields;
        }

        private static string Escape(string s)
        {
            var b = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '\\': b.Append("\\\\"); break;
                    case '=': b.Append("\\="); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    default: b.Append(ch); break;
                }
            }
            return b.ToString();
        }

        private static string Unescape(string s)
        {
            var b = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch != '\\' || i + 1 == s.Length) { b.Append(ch); continue; }
                char next = s[++i];
                b.Append(next == 'n' ? '\n' : next == 'r' ? '\r' : next);
            }
            return b.ToString();
        }

        private static int UnescapedEquals(string line)
        {
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '\\') { i++; continue; }
                if (line[i] == '=') return i;
            }
            return -1;
        }
    }
}
