#if STEAMWORKS_NET
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using Steamworks;

namespace Game.Net.Steam
{
    // ITransport over ISteamNetworkingSockets P2P (Valve relays). Address = the host's SteamID64 in decimal.
    // The remote identity of a connection is m_identityRemote, authenticated by Steam (Protocol.md §3.1).
    //
    // ITransport semantics (S02):
    //  - Close raises no event on the closing side; it closes with linger, so the remote side receives every frame sent
    //    before the close and then Disconnected (reason = the closing side's text).
    //  - A failed Connect returns an id and queues Disconnected("unreachable") without Connected.
    //  - Send into a closed connection loses the frame silently. A frame Steam refuses on an open connection
    //    (send buffer full, ...) breaks the reliable stream: the connection ends and Disconnected is raised locally.
    //  - Frames are pulled in Poll; a connection lost by Steam reports Disconnected only after its received frames.
    // Callbacks arrive through SteamAPI.RunCallbacks (SteamBootstrap.Update) on the main thread.
    public sealed class SteamSocketsTransport : ITransport
    {
        private const int ReceiveBatch = 64;
        // Large snapshots are sent as a burst of chunks; Steam's default send buffer (512 KB) would refuse them.
        private const int SendBufferBytes = 2 * NetProtocol.MaxBytes;

        private sealed class Connection
        {
            public NetConnectionId Id;
            public HSteamNetConnection Handle;
            public NetPeerId Peer;
            public bool Outgoing;
            public bool Reported;        // Connected was queued
            public string LostReason;    // set when Steam ended the connection; reported after the received frames
        }

        private readonly Dictionary<uint, Connection> byHandle = new Dictionary<uint, Connection>();
        private readonly Dictionary<NetConnectionId, Connection> byId = new Dictionary<NetConnectionId, Connection>();
        private readonly List<TransportEvent> pending = new List<TransportEvent>();
        private readonly IntPtr[] received = new IntPtr[ReceiveBatch];
        private Callback<SteamNetConnectionStatusChangedCallback_t> statusChanged;
        private HSteamListenSocket listenSocket = HSteamListenSocket.Invalid;
        private uint nextId;
        private bool disposed;

        // Requires an initialized Steam API (SteamNetPlatform.CreateTransport).
        public SteamSocketsTransport()
        {
            statusChanged = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnStatusChanged);
        }

        public bool IsListening => listenSocket != HSteamListenSocket.Invalid;

        public void Listen()
        {
            ThrowIfDisposed();
            if (IsListening) return;
            listenSocket = SteamNetworkingSockets.CreateListenSocketP2P(0, 1, Options());
            if (!IsListening) throw new InvalidOperationException("Steam refused to open a P2P listen socket.");
        }

        public NetConnectionId Connect(string address)
        {
            ThrowIfDisposed();
            NetConnectionId id = NewId();
            if (!ulong.TryParse(address, NumberStyles.None, CultureInfo.InvariantCulture, out ulong steamId)
                || !new CSteamID(steamId).IsValid())
            {
                pending.Add(new TransportEvent(TransportEventKind.Disconnected, id, default, null, "unreachable"));
                return id;
            }
            var identity = new SteamNetworkingIdentity();
            identity.SetSteamID(new CSteamID(steamId));
            HSteamNetConnection handle = SteamNetworkingSockets.ConnectP2P(ref identity, 0, 1, Options());
            if (handle == HSteamNetConnection.Invalid)
            {
                pending.Add(new TransportEvent(TransportEventKind.Disconnected, id, default, null, "unreachable"));
                return id;
            }
            Add(new Connection { Id = id, Handle = handle, Outgoing = true });
            return id;
        }

        public void Send(NetConnectionId connection, byte[] frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Length > Constants.k_cbMaxSteamNetworkingSocketsMessageSizeSend)
                throw new ArgumentException("Frame of " + frame.Length + " bytes exceeds a Steam message; chunk it first.",
                    nameof(frame));
            if (disposed || !byId.TryGetValue(connection, out Connection c) || c.LostReason != null) return;
            EResult result;
            GCHandle pinned = GCHandle.Alloc(frame, GCHandleType.Pinned);
            try
            {
                result = SteamNetworkingSockets.SendMessageToConnection(c.Handle, pinned.AddrOfPinnedObject(),
                    (uint)frame.Length, Constants.k_nSteamNetworkingSend_Reliable, out long _);
            }
            finally
            {
                pinned.Free();
            }
            // A refused frame would leave a gap in the reliable stream: the connection ends. Poll still delivers the
            // frames already received, then Disconnected (also when Steam has just ended it, callback not yet run).
            if (result != EResult.k_EResultOK) c.LostReason = "send failed: " + result;
        }

        public void Close(NetConnectionId connection, string reason)
        {
            if (!byId.TryGetValue(connection, out Connection c)) return;
            Remove(c);
            SteamNetworkingSockets.CloseConnection(c.Handle, 0, reason, true);
        }

        public void Poll(List<TransportEvent> into)
        {
            if (into == null) throw new ArgumentNullException(nameof(into));
            if (disposed) return;
            if (pending.Count > 0)
            {
                into.AddRange(pending);
                pending.Clear();
            }
            List<Connection> lost = null;
            foreach (Connection c in byId.Values)
            {
                if (c.Reported) Receive(c, into);
                if (c.LostReason != null) (lost ??= new List<Connection>()).Add(c);
            }
            if (lost == null) return;
            foreach (Connection c in lost)
            {
                Remove(c);
                SteamNetworkingSockets.CloseConnection(c.Handle, 0, c.LostReason, false);
                // An incoming connection that never became Connected is unknown to the session: dropped silently.
                if (c.Reported || c.Outgoing)
                    into.Add(new TransportEvent(TransportEventKind.Disconnected, c.Id, c.Peer, null, c.LostReason));
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                foreach (Connection c in byId.Values)
                    SteamNetworkingSockets.CloseConnection(c.Handle, 0, "disposed", true);
                if (IsListening) SteamNetworkingSockets.CloseListenSocket(listenSocket);
            }
            catch (InvalidOperationException) { } // Steam already shut down (application quit): its sockets are gone
            byId.Clear();
            byHandle.Clear();
            pending.Clear();
            listenSocket = HSteamListenSocket.Invalid;
            statusChanged?.Dispose();
            statusChanged = null;
        }

        private void OnStatusChanged(SteamNetConnectionStatusChangedCallback_t status)
        {
            if (disposed) return;
            SteamNetConnectionInfo_t info = status.m_info;
            byHandle.TryGetValue(status.m_hConn.m_HSteamNetConnection, out Connection c);
            switch (info.m_eState)
            {
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting:
                    // Only an incoming connection on this transport's listen socket; the callback is process-wide.
                    if (c != null || !IsListening || info.m_hListenSocket != listenSocket) return;
                    if (SteamNetworkingSockets.AcceptConnection(status.m_hConn) == EResult.k_EResultOK)
                        Add(new Connection { Id = NewId(), Handle = status.m_hConn });
                    else
                        SteamNetworkingSockets.CloseConnection(status.m_hConn, 0, "accept failed", false);
                    return;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                    if (c == null || c.Reported || c.LostReason != null) return;
                    c.Peer = new NetPeerId(info.m_identityRemote.GetSteamID64());
                    c.Reported = true;
                    pending.Add(new TransportEvent(TransportEventKind.Connected, c.Id, c.Peer, null, null));
                    return;
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
                case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                    if (c == null || c.LostReason != null) return;
                    string text = info.m_szEndDebug;
                    c.LostReason = string.IsNullOrEmpty(text)
                        ? (c.Reported ? "closed" : "unreachable")
                        : (c.Reported ? text : "unreachable: " + text);
                    return;
            }
        }

        private void Receive(Connection c, List<TransportEvent> into)
        {
            int count;
            while ((count = SteamNetworkingSockets.ReceiveMessagesOnConnection(c.Handle, received, ReceiveBatch)) > 0)
            {
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        var message = Marshal.PtrToStructure<SteamNetworkingMessage_t>(received[i]);
                        var data = new byte[message.m_cbSize];
                        Marshal.Copy(message.m_pData, data, 0, message.m_cbSize);
                        into.Add(new TransportEvent(TransportEventKind.Data, c.Id, c.Peer, data, null));
                    }
                    finally
                    {
                        SteamNetworkingMessage_t.Release(received[i]);
                        received[i] = IntPtr.Zero;
                    }
                }
            }
        }

        private static SteamNetworkingConfigValue_t[] Options() => new[]
        {
            new SteamNetworkingConfigValue_t
            {
                m_eValue = ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendBufferSize,
                m_eDataType = ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32,
                m_val = new SteamNetworkingConfigValue_t.OptionValue { m_int32 = SendBufferBytes },
            },
        };

        private void Add(Connection c)
        {
            byId.Add(c.Id, c);
            byHandle.Add(c.Handle.m_HSteamNetConnection, c);
        }

        private void Remove(Connection c)
        {
            byId.Remove(c.Id);
            byHandle.Remove(c.Handle.m_HSteamNetConnection);
        }

        private NetConnectionId NewId() => new NetConnectionId(++nextId);

        private void ThrowIfDisposed()
        {
            if (disposed) throw new ObjectDisposedException(nameof(SteamSocketsTransport));
        }
    }
}
#endif
