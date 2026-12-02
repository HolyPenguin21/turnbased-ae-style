namespace Game.Net
{
    // Pause and disconnects (Docs/Multiplayer/Messages.md §3.9, Protocol.md §3.9). S09 needs only MatchAborted
    // (a launch that cannot continue); MatchPaused, MatchResumed and PlayerReplacedByAi come with their stages.

    public enum AbortReason : byte { HostLeft, Error }

    // Host → everyone: the match ends now; the text says why.
    public sealed class MatchAborted : INetMessage
    {
        public NetMessageType Type => NetMessageType.MatchAborted;
        public AbortReason Reason;
        public string Text;

        public void Write(NetWriter w)
        {
            w.WriteByte((byte)Reason);
            w.WriteString(Text);
        }

        public static MatchAborted Read(NetReader r) => new MatchAborted
        {
            Reason = (AbortReason)SessionWire.ReadEnum(r, (byte)AbortReason.Error),
            Text = LobbyWire.Clamp(r.ReadString(), NetProtocol.MaxChat),
        };
    }
}
