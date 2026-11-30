namespace Game.Net
{
    // A network message: Write puts its fields in declaration order; a static Read(NetReader) is registered in the codec.
    public interface INetMessage { NetMessageType Type { get; } void Write(NetWriter w); }
}
