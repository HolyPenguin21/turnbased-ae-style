using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Game.Net.Chat
{
    // Peers whose chat lines this machine hides (muting is local to the receiver, Protocol.md §3.8).
    public sealed class ChatMuteList
    {
        private readonly HashSet<NetPeerId> muted = new HashSet<NetPeerId>();

        public bool IsMuted(NetPeerId peer) => muted.Contains(peer);

        public void Mute(NetPeerId peer)
        {
            if (peer.IsValid) muted.Add(peer);
        }

        public void Unmute(NetPeerId peer) => muted.Remove(peer);

        // Hex ids separated by commas, sorted so the stored string does not depend on the order of muting.
        public string Serialize()
        {
            var ids = new List<ulong>(muted.Count);
            foreach (NetPeerId peer in muted) ids.Add(peer.Value);
            ids.Sort();
            var sb = new StringBuilder();
            foreach (ulong id in ids)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(id.ToString("X", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        // Anything that is not a non-zero hex id is skipped.
        public static ChatMuteList Parse(string s)
        {
            var list = new ChatMuteList();
            if (string.IsNullOrEmpty(s)) return list;
            foreach (string part in s.Split(','))
                if (ulong.TryParse(part.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong id))
                    list.Mute(new NetPeerId(id));
            return list;
        }
    }
}
