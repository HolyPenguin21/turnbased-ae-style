using System;
using System.Collections.Generic;

namespace Game.Net
{
    // Common frame pump of the host and client sessions: Poll → reassemble chunks per connection → decode → dispatch.
    // Single-threaded: every call comes from the owner's tick. Time is always the caller's nowMs.
    public abstract class NetSession
    {
        public const long PingIntervalMs = 2_000;
        public const long SilenceTimeoutMs = 10_000;   // no frame for this long → the connection is lost
        public const long HelloTimeoutMs = 10_000;     // host: a new connection must say Hello within this

        private readonly ITransport transport;
        private readonly NetMessageCodec codec;
        private readonly List<TransportEvent> events = new List<TransportEvent>();
        // One assembler per connection: TransferId is unique only per sender.
        private readonly Dictionary<NetConnectionId, NetChunkAssembler> assemblers =
            new Dictionary<NetConnectionId, NetChunkAssembler>();
        private readonly Dictionary<Type, List<Delegate>> handlers = new Dictionary<Type, List<Delegate>>();
        private uint lastTransferId;

        // Diagnostics sink (unknown messages, protocol errors, handler exceptions). Null = silent.
        public Action<string> Log;

        protected NetSession(ITransport transport, NetMessageCodec codec)
        {
            this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
            this.codec = codec ?? throw new ArgumentNullException(nameof(codec));
        }

        protected ITransport Transport => transport;
        protected long NowMs { get; private set; }

        public void Tick(long nowMs)
        {
            NowMs = nowMs;
            events.Clear();
            transport.Poll(events);
            for (int i = 0; i < events.Count; i++)
            {
                TransportEvent ev = events[i];
                switch (ev.Kind)
                {
                    case TransportEventKind.Connected:
                        assemblers[ev.Connection] = new NetChunkAssembler();
                        OnConnected(ev.Connection, ev.RemotePeer);
                        break;
                    case TransportEventKind.Disconnected:
                        assemblers.Remove(ev.Connection);
                        OnDisconnected(ev.Connection, ev.Reason);
                        break;
                    case TransportEventKind.Data:
                        // A connection this side already closed may still have frames in the same poll batch.
                        if (assemblers.TryGetValue(ev.Connection, out NetChunkAssembler assembler))
                            ReceiveFrame(ev.Connection, ev.Data, assembler);
                        break;
                }
            }
            foreach (NetChunkAssembler assembler in assemblers.Values) assembler.DropExpired(nowMs);
            OnTick(nowMs);
        }

        public void Subscribe<T>(Action<T, NetPeerId> handler) where T : INetMessage
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            if (!handlers.TryGetValue(typeof(T), out List<Delegate> list))
                handlers.Add(typeof(T), list = new List<Delegate>());
            Action<INetMessage, NetPeerId> call = (m, from) => handler((T)m, from);
            list.Add(call);
        }

        // Splits frames over NetProtocol.ChunkSize into Chunk frames itself.
        protected void SendRaw(NetConnectionId c, INetMessage m) => SendEncoded(c, codec.Encode(m));

        internal byte[] Encode(INetMessage m) => codec.Encode(m);

        internal void SendEncoded(NetConnectionId c, byte[] frame)
        {
            if (!NetChunker.NeedsChunking(frame)) { transport.Send(c, frame); return; }
            foreach (byte[] chunkFrame in NetChunker.Split(frame, ++lastTransferId)) transport.Send(c, chunkFrame);
        }

        // Closes a connection from this side and handles it as disconnected (a local close raises no transport event).
        protected void CloseConnection(NetConnectionId c, string reason)
        {
            transport.Close(c, reason);
            if (assemblers.Remove(c)) OnDisconnected(c, reason);
        }

        // Malformed data: Disconnect(ProtocolError), then close (Protocol.md §1).
        protected void ProtocolError(NetConnectionId c, string error)
        {
            Log?.Invoke("Protocol error on " + c + ": " + error);
            SendRaw(c, new Disconnect { Reason = DisconnectReason.ProtocolError, Text = Trim(error) });
            CloseConnection(c, "protocol");
        }

        // Hands a message to the subscribers of its type; false when nobody subscribes.
        protected bool Dispatch(INetMessage m, NetPeerId from)
        {
            if (!handlers.TryGetValue(m.GetType(), out List<Delegate> list) || list.Count == 0) return false;
            foreach (Delegate d in list.ToArray())
            {
                try { ((Action<INetMessage, NetPeerId>)d)(m, from); }
                catch (Exception e) { Log?.Invoke("Handler of " + m.Type + " failed: " + e); }
            }
            return true;
        }

        // Dispatch for messages the session itself does not consume; nobody listening is logged.
        protected void DispatchOrLog(INetMessage m, NetPeerId from, bool handledBySession)
        {
            if (!Dispatch(m, from) && !handledBySession) Log?.Invoke("Unhandled message " + m.Type + " from " + from);
        }

        protected abstract void OnConnected(NetConnectionId c, NetPeerId remotePeer);
        protected abstract void OnDisconnected(NetConnectionId c, string reason);
        protected abstract void OnFrameReceived(NetConnectionId c);
        protected abstract void OnMessage(NetConnectionId c, INetMessage m);
        protected abstract void OnTick(long nowMs);

        private void ReceiveFrame(NetConnectionId c, byte[] frame, NetChunkAssembler assembler)
        {
            OnFrameReceived(c);
            if (!codec.TryDecode(frame, out INetMessage message, out string error)) { ProtocolError(c, error); return; }
            if (message is Chunk chunk)
            {
                if (!assembler.TryAdd(chunk, NowMs, out byte[] whole, out string chunkError))
                {
                    if (chunkError != null) ProtocolError(c, chunkError);
                    return;
                }
                if (!codec.TryDecode(whole, out message, out error)) { ProtocolError(c, error); return; }
                if (message is Chunk) { ProtocolError(c, "Chunk inside a chunked frame"); return; }
            }
            OnMessage(c, message);
        }

        private static string Trim(string s) => s == null || s.Length <= 200 ? s : s.Substring(0, 200);
    }
}
