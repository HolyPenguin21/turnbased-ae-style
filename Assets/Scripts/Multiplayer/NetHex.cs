using Game.HexGrid;
using Game.Net;

namespace Game.Multiplayer
{
    // A map hex on the wire and back (Game.Net does not know the map's types).
    internal static class NetHex
    {
        internal static HexDto ToDto(this HexCoord hex) => new HexDto(hex.Q, hex.R);
        internal static HexCoord ToHex(this HexDto hex) => new HexCoord(hex.Q, hex.R);
    }
}
