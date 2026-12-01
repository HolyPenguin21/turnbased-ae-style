using Game.Net;
using Game.Saves;
using UnityEngine;

namespace Game.Multiplayer
{
    // The build identity two machines must share to play together (Protocol.md §2): save structure, content,
    // game version and protocol. Sent in Hello (a different hash is refused with VersionMismatch); its first
    // 16 hex digits are the lobby key "ver" the browser filters on.
    public static class NetBuildInfo
    {
        // sha256 hex of MatchSaveSchema.Hash | ContentFingerprint | Application.version | NetProtocol.Version.
        // Computed on first use, then fixed for the process.
        public static string Hash => Computed.Value;

        public static string Short16 => Hash.Substring(0, 16);

        // Lazy holder: the explicit static constructor keeps initialization at the first read of Value.
        private static class Computed
        {
            internal static readonly string Value;

            static Computed()
            {
                Value = MatchSaveCodec.Sha256(MatchSaveSchema.Hash + "|" + MatchSaveAssets.ContentFingerprint
                    + "|" + Application.version + "|" + NetProtocol.Version);
            }
        }
    }
}
