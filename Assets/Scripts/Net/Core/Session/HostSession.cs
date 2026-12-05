using System;
using System.Collections.Generic;

namespace Game.Net
{
    // The star centre: accepts clients by Hello, keeps the roster, pings, detects silence, relays for the bridge.
    // A member's peer always comes from the transport (TransportEvent.RemotePeer), never from a message.
    public sealed class HostSession : NetSession
    {
        private readonly struct PendingConnection
        {
            public readonly NetPeerId Peer;
            public readonly long SinceMs;
            public PendingConnection(NetPeerId peer, long sinceMs) { Peer = peer; SinceMs = sinceMs; }
        }

        private readonly NetPeerId hostPeer;
        private readonly SessionRoster roster = new SessionRoster();
        private readonly Dictionary<NetConnectionId, PendingConnection> pending =
            new Dictionary<NetConnectionId, PendingConnection>();
        private bool started;
        private string passwordHash;
        private string buildHash;
        private string sessionId;
        private long lastPingMs = long.MinValue / 2;   // first tick pings; halved so nowMs - lastPingMs cannot overflow
        private bool rosterDirty;

        public HostSession(ITransport t, NetMessageCodec codec, NetPeerId hostPeer, string hostName) : base(t, codec)
        {
            this.hostPeer = hostPeer;
            roster.Add(new SessionMember { Peer = hostPeer, Name = hostName, SlotIndex = 0, State = MemberState.Connected });
        }

        public SessionRoster Roster => roster;
        // The host's own peer: the roster's seat 0, always connected, never sent to.
        public NetPeerId HostPeer => hostPeer;

        // How many members a new Hello may fill (the host counts); the lobby room keeps it at people + open slots (S08).
        // Members already in are never removed by lowering it.
        public int MaxMembers { get; set; }

        public event Action<NetPeerId> MemberJoined;
        public event Action<NetPeerId> MemberLost;
        public event Action<NetPeerId, ResumeInfo> MemberReturned;   // branches A/B/C are the bridge's (S18b)
        public event Action<NetPeerId> MemberLeft;

        // passwordHash null = no password; maxMembers counts the host.
        public void Start(string passwordHash, int maxMembers, string buildHash)
        {
            if (started) throw new InvalidOperationException("Host session already started");
            this.passwordHash = passwordHash;
            MaxMembers = maxMembers;
            this.buildHash = buildHash;
            sessionId = Guid.NewGuid().ToString("N");
            started = true;
            Transport.Listen();
        }

        // The password for the next Hello (null = none); members already in keep their seats (S08 settings).
        public void SetPassword(string passwordHash) => this.passwordHash = passwordHash;

        // The host itself, or a member whose connection is up (not Lost).
        public bool IsConnected(NetPeerId peer)
        {
            if (peer == hostPeer) return true;
            SessionMember member = roster.Find(peer);
            return member != null && member.State == MemberState.Connected && member.Connection.IsValid;
        }

        public void SendTo(NetPeerId peer, INetMessage m)
        {
            SessionMember member = roster.Find(peer);
            if (member == null || !member.Connection.IsValid)
            {
                Log?.Invoke("SendTo " + peer + " dropped " + m.Type + ": not connected");
                return;
            }
            SendRaw(member.Connection, m);
        }

        public void Broadcast(INetMessage m, NetPeerId except = default)
        {
            byte[] frame = null;
            foreach (SessionMember member in roster.Members)
            {
                if (!member.Connection.IsValid || member.Peer == except) continue;
                if (frame == null) frame = Encode(m);
                SendEncoded(member.Connection, frame);
            }
        }

        // Removes the member (its reconnect token dies with it) and closes its connection.
        public void Kick(NetPeerId peer, string reason)
        {
            SessionMember member = roster.Find(peer);
            if (member == null || peer == hostPeer) return;
            roster.Remove(member);
            if (member.Connection.IsValid)
            {
                SendRaw(member.Connection, new Kick { Reason = reason });
                CloseConnection(member.Connection, "kicked");
            }
            MemberLeft?.Invoke(peer);
            BroadcastRoster();
        }

        protected override void OnConnected(NetConnectionId c, NetPeerId remotePeer)
        {
            if (!started) { CloseConnection(c, "not listening"); return; }
            pending[c] = new PendingConnection(remotePeer, NowMs);
        }

        protected override void OnDisconnected(NetConnectionId c, string reason)
        {
            if (pending.Remove(c)) return;
            SessionMember member = roster.FindByConnection(c);
            if (member != null) MarkLost(member);
        }

        protected override void OnFrameReceived(NetConnectionId c)
        {
            SessionMember member = roster.FindByConnection(c);
            if (member != null) member.LastHeardMs = NowMs;
        }

        protected override void OnMessage(NetConnectionId c, INetMessage m)
        {
            if (pending.TryGetValue(c, out PendingConnection p))
            {
                if (m is Hello hello) HandleHello(c, p.Peer, hello);
                else ProtocolError(c, "Expected Hello, got " + m.Type);
                return;
            }
            SessionMember member = roster.FindByConnection(c);
            if (member == null) return; // closed or replaced connection

            bool handled = false;
            switch (m)
            {
                case Pong pong:
                    int ping = (int)Math.Max(0, Math.Min(int.MaxValue, NowMs - pong.SentAtMs));
                    if (ping != member.PingMs) { member.PingMs = ping; rosterDirty = true; }
                    handled = true;
                    break;
                case Disconnect _:
                    Leave(member);
                    handled = true;
                    break;
                case Hello _:
                    handled = true; // already accepted on this connection
                    break;
            }
            DispatchOrLog(m, member.Peer, handled);
        }

        protected override void OnTick(long nowMs)
        {
            List<NetConnectionId> expired = null;
            foreach (KeyValuePair<NetConnectionId, PendingConnection> pair in pending)
                if (nowMs - pair.Value.SinceMs >= HelloTimeoutMs)
                    { if (expired == null) expired = new List<NetConnectionId>(); expired.Add(pair.Key); }
            if (expired != null)
                foreach (NetConnectionId c in expired) CloseConnection(c, "no hello");

            foreach (SessionMember member in new List<SessionMember>(roster.Members))
            {
                if (!member.Connection.IsValid || nowMs - member.LastHeardMs < SilenceTimeoutMs) continue;
                SendRaw(member.Connection, new Disconnect { Reason = DisconnectReason.Timeout, Text = "No data" });
                CloseConnection(member.Connection, "timeout");
            }

            if (nowMs - lastPingMs < PingIntervalMs) return;
            lastPingMs = nowMs;
            if (rosterDirty) BroadcastRoster();
            Broadcast(new Ping { SentAtMs = nowMs });
        }

        private void HandleHello(NetConnectionId c, NetPeerId peer, Hello hello)
        {
            pending.Remove(c);
            if (hello.BuildHash != buildHash) { Refuse(c, RejectReason.VersionMismatch, "Different game version"); return; }
            if (passwordHash != null && hello.PasswordHash != passwordHash)
                { Refuse(c, RejectReason.WrongPassword, "Wrong password"); return; }

            SessionMember member;
            if (hello.ReconnectToken != null)
            {
                member = roster.FindByToken(hello.ReconnectToken);
                if (member == null) { Refuse(c, RejectReason.Kicked, "Unknown or revoked token"); return; }
                if (member.Peer != peer) { Refuse(c, RejectReason.TokenPeerMismatch, "Token belongs to another player"); return; }
                if (member.Connection.IsValid && member.Connection != c)
                {
                    // The old connection is still open on this side: the new one replaces it without a Lost.
                    NetConnectionId old = member.Connection;
                    member.Connection = default;
                    CloseConnection(old, "replaced");
                }
                member.Connection = c;
                member.State = MemberState.Connected;
                member.LastHeardMs = NowMs;
                SendRaw(c, WelcomeFor(member));
                MemberReturned?.Invoke(peer, hello.Resume);
            }
            else
            {
                // A second seat for the same transport identity would make Find(peer) ambiguous.
                if (roster.Find(peer) != null)
                    { Refuse(c, RejectReason.TokenPeerMismatch, "Already in the session: reconnect with its token"); return; }
                if (roster.Count >= MaxMembers) { Refuse(c, RejectReason.LobbyFull, "Lobby is full"); return; }
                member = new SessionMember
                {
                    Peer = peer,
                    Connection = c,
                    Name = hello.DisplayName,
                    SlotIndex = roster.FreeSlot(),
                    State = MemberState.Connected,
                    ReconnectToken = Guid.NewGuid().ToString("N"),
                    LastHeardMs = NowMs,
                };
                roster.Add(member);
                SendRaw(c, WelcomeFor(member));
                MemberJoined?.Invoke(peer);
            }
            BroadcastRoster();
        }

        private Welcome WelcomeFor(SessionMember member) => new Welcome
        {
            YourPeer = member.Peer,
            SessionId = sessionId,
            ReconnectToken = member.ReconnectToken,
            Roster = roster.ToEntries(),
        };

        private void Refuse(NetConnectionId c, RejectReason reason, string text)
        {
            SendRaw(c, new Reject { Reason = reason, Text = text });
            CloseConnection(c, "rejected");
        }

        private void MarkLost(SessionMember member)
        {
            member.Connection = default;
            member.State = MemberState.Lost;
            MemberLost?.Invoke(member.Peer);
            BroadcastRoster();
        }

        // The client said goodbye (Disconnect): its seat and token are released.
        private void Leave(SessionMember member)
        {
            roster.Remove(member);
            CloseConnection(member.Connection, "left");
            MemberLeft?.Invoke(member.Peer);
            BroadcastRoster();
        }

        private void BroadcastRoster()
        {
            rosterDirty = false;
            Broadcast(new RosterUpdate { Members = roster.ToEntries() });
        }
    }
}
