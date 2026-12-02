namespace Game.Net
{
    // Citadel placement of an online match (Docs/Multiplayer/Messages.md §3.3, Protocol.md §3.3). Fields are written in
    // declaration order. The host decides every placement; a client places only its own citadel when the host asks.

    // Host → everyone: a human's placement turn and the hexes it may choose.
    public sealed class PlacementTurn : INetMessage
    {
        public NetMessageType Type => NetMessageType.PlacementTurn;
        public string PlayerId;
        public HexDto[] ValidHexes;

        public void Write(NetWriter w)
        {
            w.WriteString(PlayerId);
            HexDto.WriteArray(w, ValidHexes);
        }

        public static PlacementTurn Read(NetReader r) => new PlacementTurn
        {
            PlayerId = SetupWire.ReadPlayerId(r),
            ValidHexes = HexDto.ReadArray(r),
        };
    }

    // Client → host: the hex the client's own player chose.
    public sealed class PlacementChosen : INetMessage
    {
        public NetMessageType Type => NetMessageType.PlacementChosen;
        public string PlayerId;
        public HexDto Hex;

        public void Write(NetWriter w)
        {
            w.WriteString(PlayerId);
            Hex.Write(w);
        }

        public static PlacementChosen Read(NetReader r) => new PlacementChosen
        {
            PlayerId = SetupWire.ReadPlayerId(r),
            Hex = HexDto.Read(r),
        };
    }

    // Host → everyone: a player's final citadel hex (AI, the host's own and every client's).
    public sealed class PlacementDone : INetMessage
    {
        public NetMessageType Type => NetMessageType.PlacementDone;
        public string PlayerId;
        public HexDto Hex;

        public void Write(NetWriter w)
        {
            w.WriteString(PlayerId);
            Hex.Write(w);
        }

        public static PlacementDone Read(NetReader r) => new PlacementDone
        {
            PlayerId = SetupWire.ReadPlayerId(r),
            Hex = HexDto.Read(r),
        };
    }

    public struct HexDto
    {
        public int Q;
        public int R;

        public HexDto(int q, int r) { Q = q; R = r; }

        public void Write(NetWriter w)
        {
            w.WriteInt(Q);
            w.WriteInt(R);
        }

        public static HexDto Read(NetReader r) => new HexDto { Q = r.ReadInt(), R = r.ReadInt() };

        internal const int MaxArray = 64;   // a placement region is the candidate and its neighbours

        internal static void WriteArray(NetWriter w, HexDto[] hexes)
        {
            if (hexes == null) { w.WriteInt(-1); return; }
            w.WriteInt(hexes.Length);
            for (int i = 0; i < hexes.Length; i++) hexes[i].Write(w);
        }

        internal static HexDto[] ReadArray(NetReader r)
        {
            int n = r.ReadInt();
            if (n == -1) return null;
            if (n < 0 || n > MaxArray) throw new NetProtocolException("Bad hex list length: " + n);
            var result = new HexDto[n];
            for (int i = 0; i < n; i++) result[i] = Read(r);
            return result;
        }
    }

    internal static class SetupWire
    {
        internal const int MaxPlayerId = 64;   // GameSession ids are 32-character GUIDs

        internal static string ReadPlayerId(NetReader r)
        {
            string id = r.ReadString();
            if (id != null && id.Length > MaxPlayerId) throw new NetProtocolException("Player id too long: " + id.Length);
            return id;
        }
    }
}
