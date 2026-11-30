using System;
using System.Collections.Generic;

namespace Game.Net
{
    // One connection of a transport. Ids are local to the transport that issued them.
    public readonly struct NetConnectionId : IEquatable<NetConnectionId>
    {
        public readonly uint Value;
        public NetConnectionId(uint v) { Value = v; }
        public bool IsValid => Value != 0;
        public bool Equals(NetConnectionId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is NetConnectionId o && Equals(o);
        public override int GetHashCode() => Value.GetHashCode();
        public override string ToString() => "conn#" + Value;
        public static bool operator ==(NetConnectionId a, NetConnectionId b) => a.Value == b.Value;
        public static bool operator !=(NetConnectionId a, NetConnectionId b) => a.Value != b.Value;
    }

    public enum TransportEventKind { Connected, Data, Disconnected }

    public readonly struct TransportEvent
    {
        public readonly TransportEventKind Kind;
        public readonly NetConnectionId Connection;
        // The identity of the remote side is known to the TRANSPORT (Steam: the connection's SteamID), never to a message.
        public readonly NetPeerId RemotePeer;
        public readonly byte[] Data;    // only Kind == Data
        public readonly string Reason;  // only Kind == Disconnected

        public TransportEvent(TransportEventKind k, NetConnectionId c, NetPeerId p, byte[] d, string r)
        {
            Kind = k; Connection = c; RemotePeer = p; Data = d; Reason = r;
        }
    }

    // A reliable ordered frame channel. Closing a connection locally raises no event on this side; the remote side
    // receives Disconnected after every frame sent before the close.
    public interface ITransport : IDisposable
    {
        bool IsListening { get; }
        void Listen();
        NetConnectionId Connect(string address);             // SteamID64 (decimal) or "host:port"
        void Send(NetConnectionId connection, byte[] frame); // reliable and ordered
        void Close(NetConnectionId connection, string reason);
        void Poll(List<TransportEvent> into);                // main thread only
    }
}
