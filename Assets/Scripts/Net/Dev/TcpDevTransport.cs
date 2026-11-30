using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Game.Net.Dev
{
    // Development transport over loopback TCP: several game instances on one PC, no Steam.
    // Wire format: an 8-byte little-endian NetPeerId preamble from each side right after the TCP connect, then frames
    // as a 4-byte little-endian length + payload (at most NetProtocol.MaxBytes). The peer id is NOT authenticated.
    // Threads: one accept thread while listening and one reader thread per connection (it also performs the client's
    // TCP connect). Events go through a thread-safe queue and are handed out only by Poll on the main thread.
    // Semantics follow ITransport (as LoopbackTransport): a local Close raises no event on this side; the remote side
    // gets Disconnected after every frame sent before the close (FIN after the data); a failed Connect still returns an
    // id and queues Disconnected("unreachable"); Send to a closed connection loses the frame.
    public sealed class TcpDevTransport : ITransport
    {
        public const int DefaultPort = 27777;
        private const int PreambleBytes = 8, HeaderBytes = 4;
        private const int DisposeWaitMs = 1000;

        private sealed class Conn
        {
            public NetConnectionId Id;
            public TcpClient Client;
            public NetworkStream Stream;            // null until the client-side connect completed
            public NetPeerId RemotePeer;
            public Thread Reader;
            public bool Closed;                     // closed locally: no more events for this id; guarded by State
            public List<byte[]> Pending;            // frames sent before the client-side connect completed
            public readonly object Write = new object();   // serializes writes; never held while enqueuing events
            public readonly object State = new object();   // Closed + event enqueue, never held across socket I/O
        }

        private readonly NetPeerId localPeer;
        private readonly int listenPort;
        private readonly object gate = new object();
        private readonly Dictionary<NetConnectionId, Conn> conns = new Dictionary<NetConnectionId, Conn>();
        private readonly ConcurrentQueue<TransportEvent> events = new ConcurrentQueue<TransportEvent>();
        private TcpListener listener;
        private Thread acceptThread;
        private uint nextId;
        private volatile bool disposed;

        public TcpDevTransport(NetPeerId localPeer, int listenPort = DefaultPort)
        {
            if (listenPort < 0 || listenPort > 65535) throw new ArgumentOutOfRangeException(nameof(listenPort));
            this.localPeer = localPeer;
            this.listenPort = listenPort;
        }

        // The port the listener is bound to (tests listen on port 0 and read it here); 0 before Listen.
        public int BoundPort { get; private set; }
        public bool IsListening { get; private set; }

        public void Listen()
        {
            ThrowIfDisposed();
            if (IsListening) return;
            var l = new TcpListener(IPAddress.Loopback, listenPort);
            l.Start();
            listener = l;
            BoundPort = ((IPEndPoint)l.LocalEndpoint).Port;
            IsListening = true;
            acceptThread = new Thread(() => AcceptLoop(l)) { IsBackground = true, Name = "TcpDevTransport accept" };
            acceptThread.Start();
        }

        // address: "host:port"; the host is an IP literal or "localhost".
        public NetConnectionId Connect(string address)
        {
            ThrowIfDisposed();
            var c = new Conn { Pending = new List<byte[]>() };
            lock (gate)
            {
                c.Id = NewId();
                conns.Add(c.Id, c);
            }
            if (!TryParseAddress(address, out IPEndPoint endPoint))
            {
                Finish(c, "unreachable");
                return c.Id;
            }
            c.Client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            c.Reader = new Thread(() => ClientLoop(c, endPoint)) { IsBackground = true, Name = "TcpDevTransport " + c.Id };
            c.Reader.Start();
            return c.Id;
        }

        public void Send(NetConnectionId connection, byte[] frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Length > NetProtocol.MaxBytes) throw new ArgumentException("Frame over NetProtocol.MaxBytes", nameof(frame));
            Conn c = Find(connection);
            if (c == null) return; // closed: the frame is lost
            lock (c.Write)
            {
                NetworkStream stream;
                lock (c.State)
                {
                    if (c.Closed) return;
                    stream = c.Stream;
                    if (stream == null)
                    {
                        var copy = new byte[frame.Length];
                        Buffer.BlockCopy(frame, 0, copy, 0, frame.Length);
                        c.Pending.Add(copy);
                        return;
                    }
                }
                try { WriteFrame(stream, frame); }
                catch (Exception) { } // the reader reports the broken connection
            }
        }

        public void Close(NetConnectionId connection, string reason)
        {
            Conn c = Find(connection);
            if (c != null) CloseLocally(c, Timeout.Infinite);
        }

        public void Poll(List<TransportEvent> into)
        {
            if (into == null) throw new ArgumentNullException(nameof(into));
            while (events.TryDequeue(out TransportEvent ev)) into.Add(ev);
        }

        // Closes the listener and every connection (the remote sides get Disconnected after the frames already sent),
        // then waits for the threads at most DisposeWaitMs in total and cuts whatever still runs.
        public void Dispose()
        {
            List<Conn> all;
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                all = new List<Conn>(conns.Values);
            }
            IsListening = false;
            try { listener?.Stop(); } catch (Exception) { }
            var clock = Stopwatch.StartNew();
            foreach (Conn c in all)
            {
                CloseLocally(c, Remaining(clock));
                bool connecting;
                lock (c.State) connecting = c.Stream == null;
                if (connecting) c.Client?.Close(); // disposing aborts a connect still in progress
            }
            acceptThread?.Join(Remaining(clock));
            foreach (Conn c in all)
                if (c.Reader != null && !c.Reader.Join(Remaining(clock))) c.Client?.Close();
            foreach (Conn c in all)
            {
                c.Client?.Close();
                c.Reader?.Join(Remaining(clock));
            }
            while (events.TryDequeue(out _)) { }
        }

        private static int Remaining(Stopwatch clock) => (int)Math.Max(0, DisposeWaitMs - clock.ElapsedMilliseconds);

        // No more events for this id; the remote side gets FIN after every frame sent before (a write in progress is
        // awaited up to writeWaitMs, else the socket is cut). Still connecting: the connect thread sends the queued
        // frames, then the FIN. The reader keeps draining (and discarding) until the remote side closes too, so the
        // close stays an orderly end of stream.
        private void CloseLocally(Conn c, int writeWaitMs)
        {
            bool locked = false;
            try
            {
                Monitor.TryEnter(c.Write, writeWaitMs, ref locked);
                NetworkStream stream;
                lock (c.State)
                {
                    if (c.Closed) return;
                    c.Closed = true;
                    stream = c.Stream;
                }
                if (!locked) c.Client?.Close();
                else if (stream != null) ShutdownSend(c);
            }
            finally
            {
                if (locked) Monitor.Exit(c.Write);
            }
        }

        private static void ShutdownSend(Conn c)
        {
            try { c.Client.Client.Shutdown(SocketShutdown.Send); }
            catch (Exception) { c.Client.Close(); }
        }

        private void AcceptLoop(TcpListener l)
        {
            while (!disposed)
            {
                TcpClient client;
                try { client = l.AcceptTcpClient(); }
                catch (Exception) { return; } // the listener was stopped
                client.NoDelay = true;
                var c = new Conn { Client = client, Stream = client.GetStream() };
                lock (gate)
                {
                    if (disposed) { client.Close(); return; }
                    c.Id = NewId();
                    conns.Add(c.Id, c);
                }
                c.Reader = new Thread(() => HostLoop(c)) { IsBackground = true, Name = "TcpDevTransport " + c.Id };
                c.Reader.Start();
            }
        }

        private void HostLoop(Conn c)
        {
            string reason;
            try
            {
                lock (c.Write) WritePreamble(c.Stream);
                reason = ReadLoop(c);
            }
            catch (Exception ex) { reason = ex.Message; }
            Finish(c, reason);
        }

        private void ClientLoop(Conn c, IPEndPoint endPoint)
        {
            try { c.Client.Connect(endPoint); }
            catch (Exception)
            {
                Finish(c, "unreachable");
                return;
            }
            string reason;
            try
            {
                NetworkStream stream = c.Client.GetStream();
                lock (c.Write)
                {
                    WritePreamble(stream);
                    List<byte[]> pending;
                    bool closed;
                    lock (c.State)
                    {
                        pending = c.Pending;
                        c.Pending = null;
                        c.Stream = stream;
                        closed = c.Closed;
                    }
                    foreach (byte[] frame in pending) WriteFrame(stream, frame);
                    if (closed) ShutdownSend(c); // closed while connecting: the queued frames, then the FIN
                }
                reason = ReadLoop(c);
            }
            catch (Exception ex) { reason = ex.Message; }
            Finish(c, reason);
        }

        // Returns the disconnect reason when the remote side closed; throws on a broken stream or a bad frame.
        private string ReadLoop(Conn c)
        {
            NetworkStream s = c.Stream;
            var peer = new NetPeerId(ReadUInt64(s));
            c.RemotePeer = peer;
            Enqueue(c, new TransportEvent(TransportEventKind.Connected, c.Id, peer, null, null));
            while (true)
            {
                var header = new byte[HeaderBytes];
                if (!TryReadExactly(s, header, true)) return "closed";
                int length = header[0] | header[1] << 8 | header[2] << 16 | header[3] << 24;
                if (length < 0 || length > NetProtocol.MaxBytes) throw new IOException("frame size");
                var data = new byte[length];
                TryReadExactly(s, data, false);
                Enqueue(c, new TransportEvent(TransportEventKind.Data, c.Id, peer, data, null));
            }
        }

        // The reader thread is done: report the disconnect (unless closed locally), release the socket and the id.
        private void Finish(Conn c, string reason)
        {
            lock (c.State)
            {
                if (!c.Closed)
                {
                    c.Closed = true;
                    if (!disposed)
                        events.Enqueue(new TransportEvent(TransportEventKind.Disconnected, c.Id, c.RemotePeer, null, reason));
                }
            }
            try { c.Client?.Close(); } catch (Exception) { }
            lock (gate) conns.Remove(c.Id);
        }

        private void Enqueue(Conn c, TransportEvent ev)
        {
            lock (c.State)
                if (!c.Closed) events.Enqueue(ev);
        }

        private Conn Find(NetConnectionId id)
        {
            lock (gate)
                return !disposed && conns.TryGetValue(id, out Conn c) ? c : null;
        }

        private NetConnectionId NewId() => new NetConnectionId(++nextId); // under gate

        private void WritePreamble(Stream s)
        {
            var bytes = new byte[PreambleBytes];
            ulong v = localPeer.Value;
            for (int i = 0; i < PreambleBytes; i++) bytes[i] = (byte)(v >> (8 * i));
            s.Write(bytes, 0, bytes.Length);
        }

        private static void WriteFrame(Stream s, byte[] frame)
        {
            int n = frame.Length;
            var header = new[] { (byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)(n >> 24) };
            s.Write(header, 0, HeaderBytes);
            s.Write(frame, 0, n);
        }

        private static ulong ReadUInt64(Stream s)
        {
            var bytes = new byte[PreambleBytes];
            if (!TryReadExactly(s, bytes, true)) throw new IOException("closed before the preamble");
            ulong v = 0;
            for (int i = 0; i < PreambleBytes; i++) v |= (ulong)bytes[i] << (8 * i);
            return v;
        }

        // False when the stream ended cleanly before the first byte and endAllowed; throws when it ends mid-buffer.
        private static bool TryReadExactly(Stream s, byte[] buffer, bool endAllowed)
        {
            int read = 0;
            while (read < buffer.Length)
            {
                int n = s.Read(buffer, read, buffer.Length - read);
                if (n <= 0)
                {
                    if (read == 0 && endAllowed) return false;
                    throw new EndOfStreamException("closed mid-frame");
                }
                read += n;
            }
            return true;
        }

        private static bool TryParseAddress(string address, out IPEndPoint endPoint)
        {
            endPoint = null;
            if (string.IsNullOrEmpty(address)) return false;
            int colon = address.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(address.Substring(colon + 1), out int port) || port <= 0 || port > 65535)
                return false;
            string host = address.Substring(0, colon);
            IPAddress ip;
            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) ip = IPAddress.Loopback;
            else if (!IPAddress.TryParse(host, out ip) || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            endPoint = new IPEndPoint(ip, port);
            return true;
        }

        private void ThrowIfDisposed()
        {
            if (disposed) throw new ObjectDisposedException(nameof(TcpDevTransport));
        }
    }
}
