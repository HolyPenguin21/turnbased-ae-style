namespace Game.Net
{
    // Malformed or oversized network data. The receiver closes the connection with Disconnect(ProtocolError).
    public sealed class NetProtocolException : System.Exception { public NetProtocolException(string m) : base(m) { } }
}
