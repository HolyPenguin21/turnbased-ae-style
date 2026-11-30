using System;
using System.Collections.Generic;

namespace Game.Net
{
    // In-memory network for tests: transports are found by address; frames are delivered on the receiver's next Poll,
    // in send order. Test hooks: DropConnection (a silent cut, no Disconnect message) and SetPaused (hold delivery).
    public sealed class LoopbackNetwork
    {
        private readonly Dictionary<string, LoopbackTransport> byAddress = new Dictionary<string, LoopbackTransport>();

        public bool Paused { get; private set; }

        public LoopbackTransport Create(string address, NetPeerId peer)
        {
            if (address == null) throw new ArgumentNullException(nameof(address));
            if (byAddress.ContainsKey(address)) throw new InvalidOperationException("Address in use: " + address);
            var transport = new LoopbackTransport(this, address, peer);
            byAddress.Add(address, transport);
            return transport;
        }

        // Cuts every connection of the transports owned by this peer: both sides get Disconnected("dropped").
        public void DropConnection(NetPeerId peer)
        {
            foreach (LoopbackTransport transport in new List<LoopbackTransport>(byAddress.Values))
                if (transport.LocalPeer == peer) transport.DropAll("dropped");
        }

        // While paused, Poll returns nothing; queued events are delivered after the pause ends.
        public void SetPaused(bool paused) { Paused = paused; }

        internal LoopbackTransport Find(string address) =>
            address != null && byAddress.TryGetValue(address, out LoopbackTransport t) ? t : null;

        internal void Remove(LoopbackTransport transport)
        {
            if (Find(transport.Address) == transport) byAddress.Remove(transport.Address);
        }
    }

    public sealed class LoopbackTransport : ITransport
    {
        private sealed class Link
        {
            public LoopbackTransport A, B;
            public NetConnectionId AId, BId;
            public LoopbackTransport Other(LoopbackTransport self) => self == A ? B : A;
            public NetConnectionId IdAt(LoopbackTransport side) => side == A ? AId : BId;
        }

        private readonly LoopbackNetwork network;
        private readonly Dictionary<NetConnectionId, Link> links = new Dictionary<NetConnectionId, Link>();
        private readonly List<TransportEvent> inbox = new List<TransportEvent>();
        private uint nextId;
        private bool disposed;

        internal LoopbackTransport(LoopbackNetwork network, string address, NetPeerId peer)
        {
            this.network = network;
            Address = address;
            LocalPeer = peer;
        }

        public string Address { get; }
        public NetPeerId LocalPeer { get; }
        public bool IsListening { get; private set; }

        // Test helper: the connections currently open on this side.
        public IReadOnlyList<NetConnectionId> OpenConnections => new List<NetConnectionId>(links.Keys);

        public void Listen()
        {
            ThrowIfDisposed();
            IsListening = true;
        }

        public NetConnectionId Connect(string address)
        {
            ThrowIfDisposed();
            NetConnectionId id = NewId();
            LoopbackTransport target = network.Find(address);
            if (target == null || target == this || !target.IsListening || target.disposed)
            {
                inbox.Add(new TransportEvent(TransportEventKind.Disconnected, id, default, null, "unreachable"));
                return id;
            }
            var link = new Link { A = this, AId = id, B = target, BId = target.NewId() };
            links.Add(link.AId, link);
            target.links.Add(link.BId, link);
            inbox.Add(new TransportEvent(TransportEventKind.Connected, link.AId, target.LocalPeer, null, null));
            target.inbox.Add(new TransportEvent(TransportEventKind.Connected, link.BId, LocalPeer, null, null));
            return id;
        }

        public void Send(NetConnectionId connection, byte[] frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (disposed || !links.TryGetValue(connection, out Link link)) return; // closed: the frame is lost
            LoopbackTransport other = link.Other(this);
            var copy = new byte[frame.Length];
            Buffer.BlockCopy(frame, 0, copy, 0, frame.Length);
            other.inbox.Add(new TransportEvent(TransportEventKind.Data, link.IdAt(other), LocalPeer, copy, null));
        }

        public void Close(NetConnectionId connection, string reason)
        {
            if (!links.TryGetValue(connection, out Link link)) return;
            Unlink(link);
            LoopbackTransport other = link.Other(this);
            other.inbox.Add(new TransportEvent(TransportEventKind.Disconnected, link.IdAt(other), LocalPeer, null, reason));
        }

        public void Poll(List<TransportEvent> into)
        {
            if (into == null) throw new ArgumentNullException(nameof(into));
            if (network.Paused || inbox.Count == 0) return;
            into.AddRange(inbox);
            inbox.Clear();
        }

        public void Dispose()
        {
            if (disposed) return;
            foreach (NetConnectionId id in new List<NetConnectionId>(links.Keys)) Close(id, "disposed");
            disposed = true;
            IsListening = false;
            inbox.Clear();
            network.Remove(this);
        }

        internal void DropAll(string reason)
        {
            foreach (Link link in new List<Link>(links.Values))
            {
                Unlink(link);
                link.A.inbox.Add(new TransportEvent(TransportEventKind.Disconnected, link.AId, link.B.LocalPeer, null, reason));
                link.B.inbox.Add(new TransportEvent(TransportEventKind.Disconnected, link.BId, link.A.LocalPeer, null, reason));
            }
        }

        private static void Unlink(Link link)
        {
            link.A.links.Remove(link.AId);
            link.B.links.Remove(link.BId);
        }

        private NetConnectionId NewId() => new NetConnectionId(++nextId);

        private void ThrowIfDisposed()
        {
            if (disposed) throw new ObjectDisposedException(nameof(LoopbackTransport));
        }
    }
}
