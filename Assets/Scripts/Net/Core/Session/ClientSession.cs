using System;

namespace Game.Net
{
    public enum ClientState { Idle, Connecting, Connected, Rejected, Lost }

    // The client end of the star. HostLeft (the host said it is leaving: Disconnect or, in a match, MatchAborted with
    // HostLeft) and ConnectionLost (transport cut or 10 s of silence) are distinct: on ConnectionLost the session clears
    // nothing above it, so the caller can Reconnect.
    public sealed class ClientSession : NetSession
    {
        private readonly string buildHash;
        private string address;
        private string displayName;
        private string passwordHash;
        private ResumeInfo resume;
        private NetConnectionId connection;
        private NetPeerId hostPeer;
        private long lastHeardMs;
        private bool silenceClockFromTick;

        public ClientSession(ITransport t, NetMessageCodec codec, string buildHash) : base(t, codec)
        {
            this.buildHash = buildHash;
        }

        public ClientState State { get; private set; }
        public RejectReason? RejectedReason { get; private set; }
        public NetPeerId LocalPeer { get; private set; }            // from Welcome
        public string ReconnectToken { get; private set; }

        public event Action Connected;
        public event Action HostLeft;         // the host left on purpose
        public event Action ConnectionLost;   // transport cut or SilenceTimeoutMs without a frame

        public void Connect(string address, string name, string passwordHash, string reconnectToken, ResumeInfo resume)
        {
            if (address == null) throw new ArgumentNullException(nameof(address));
            if (State == ClientState.Connecting || State == ClientState.Connected)
                throw new InvalidOperationException("Client session is already " + State);
            this.address = address;
            displayName = name;
            this.passwordHash = passwordHash;
            ReconnectToken = reconnectToken;
            Open(resume);
        }

        // A new connection to the same address with the same token and a fresh resume.
        public void Reconnect(ResumeInfo resume)
        {
            if (address == null || ReconnectToken == null)
                throw new InvalidOperationException("Nothing to reconnect to: no accepted session");
            if (connection.IsValid) CloseOwnConnection("reconnect");
            Open(resume);
        }

        public void Send(INetMessage m)
        {
            if (State != ClientState.Connected || !connection.IsValid)
            {
                Log?.Invoke("Send dropped " + m.Type + ": client is " + State);
                return;
            }
            SendRaw(connection, m);
        }

        protected override void OnConnected(NetConnectionId c, NetPeerId remotePeer)
        {
            if (c != connection) { CloseConnection(c, "unexpected"); return; }
            hostPeer = remotePeer;
            lastHeardMs = NowMs;
            SendRaw(c, new Hello
            {
                BuildHash = buildHash,
                DisplayName = displayName,
                PasswordHash = passwordHash,
                ReconnectToken = ReconnectToken,
                Resume = resume,
            });
        }

        protected override void OnDisconnected(NetConnectionId c, string reason)
        {
            if (c != connection) return;
            connection = default;
            if (State == ClientState.Connecting || State == ClientState.Connected) MarkLost();
        }

        protected override void OnFrameReceived(NetConnectionId c)
        {
            if (c == connection) lastHeardMs = NowMs;
        }

        protected override void OnMessage(NetConnectionId c, INetMessage m)
        {
            if (c != connection) return;
            bool handled = true;
            switch (m)
            {
                case Welcome welcome:
                    LocalPeer = welcome.YourPeer;
                    ReconnectToken = welcome.ReconnectToken;
                    State = ClientState.Connected;
                    Connected?.Invoke();
                    break;
                case Reject reject:
                    Refused(reject.Reason, "rejected");
                    break;
                case Kick _:
                    Refused(RejectReason.Kicked, "kicked");
                    break;
                case Ping ping:
                    SendRaw(c, new Pong { SentAtMs = ping.SentAtMs });
                    break;
                case Disconnect disconnect:
                    // Other reasons are followed by the transport close, which reports ConnectionLost.
                    if (disconnect.Reason == DisconnectReason.HostLeft) LeftByHost();
                    break;
                case MatchAborted aborted when aborted.Reason == AbortReason.HostLeft:
                    // The host ends the match (S11c): the same as its Disconnect; subscribers still get the message.
                    LeftByHost();
                    break;
                default:
                    handled = false;
                    break;
            }
            DispatchOrLog(m, hostPeer, handled);
        }

        protected override void OnTick(long nowMs)
        {
            if (silenceClockFromTick) { silenceClockFromTick = false; lastHeardMs = nowMs; }
            if (!connection.IsValid || nowMs - lastHeardMs < SilenceTimeoutMs) return;
            if (State != ClientState.Connecting && State != ClientState.Connected) return;
            CloseOwnConnection("timeout");
            MarkLost();
        }

        private void Open(ResumeInfo resumeInfo)
        {
            resume = resumeInfo;
            RejectedReason = null;
            State = ClientState.Connecting;
            silenceClockFromTick = true; // called outside Tick: NowMs may be stale

            connection = Transport.Connect(address);
        }

        private void LeftByHost()
        {
            CloseOwnConnection("host left");
            State = ClientState.Idle;
            HostLeft?.Invoke();
        }

        private void Refused(RejectReason reason, string closeReason)
        {
            CloseOwnConnection(closeReason);
            State = ClientState.Rejected;
            RejectedReason = reason;
        }

        // Forgets the connection before closing it, so the close is not reported as a loss.
        private void CloseOwnConnection(string reason)
        {
            NetConnectionId old = connection;
            connection = default;
            CloseConnection(old, reason);
        }

        private void MarkLost()
        {
            State = ClientState.Lost;
            ConnectionLost?.Invoke();
        }
    }
}
