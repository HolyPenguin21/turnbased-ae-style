using System.Collections.Generic;

namespace Game.Net
{
    // One participant of the host's session. The host itself is slot 0 with no connection.
    public sealed class SessionMember
    {
        public NetPeerId Peer;
        public NetConnectionId Connection;   // invalid while Lost and for the host
        public string Name;
        public int SlotIndex;
        public int PingMs;
        public MemberState State;
        public string ReconnectToken;        // null for the host; removed with the member (Kick revokes it)
        public long LastHeardMs;

        public RosterEntry ToEntry() => new RosterEntry
        {
            Peer = Peer, Name = Name, SlotIndex = SlotIndex, PingMs = PingMs, State = State,
        };
    }

    public sealed class SessionRoster
    {
        private readonly List<SessionMember> members = new List<SessionMember>();

        public IReadOnlyList<SessionMember> Members => members;
        public int Count => members.Count;

        public SessionMember Find(NetPeerId peer)
        {
            foreach (SessionMember m in members)
                if (m.Peer == peer) return m;
            return null;
        }

        public SessionMember FindByToken(string token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            foreach (SessionMember m in members)
                if (m.ReconnectToken == token) return m;
            return null;
        }

        internal SessionMember FindByConnection(NetConnectionId connection)
        {
            if (!connection.IsValid) return null;
            foreach (SessionMember m in members)
                if (m.Connection == connection) return m;
            return null;
        }

        internal void Add(SessionMember member) => members.Add(member);
        internal bool Remove(SessionMember member) => members.Remove(member);

        // The lowest slot no member holds; slot 0 is the host's.
        internal int FreeSlot()
        {
            for (int slot = 1; ; slot++)
            {
                bool taken = false;
                foreach (SessionMember m in members)
                    if (m.SlotIndex == slot) { taken = true; break; }
                if (!taken) return slot;
            }
        }

        public RosterEntry[] ToEntries()
        {
            var entries = new RosterEntry[members.Count];
            for (int i = 0; i < members.Count; i++) entries[i] = members[i].ToEntry();
            return entries;
        }
    }
}
