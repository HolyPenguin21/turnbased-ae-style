#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    // A host and clients on one LoopbackNetwork with a shared clock. Shared by the S02 session tests.
    internal sealed class SessionTestKit
    {
        public const string Build = "b";
        public static readonly NetPeerId HostPeer = new NetPeerId(1);

        public readonly LoopbackNetwork Net = new LoopbackNetwork();
        public readonly HostSession Host;
        public readonly Dictionary<ClientSession, LoopbackTransport> Transports = new Dictionary<ClientSession, LoopbackTransport>();
        private readonly Func<NetMessageCodec> codec;
        public long Now;

        public SessionTestKit(string passwordHash = null, int maxMembers = 4, Func<NetMessageCodec> codec = null)
        {
            this.codec = codec ?? Codec;
            Host = new HostSession(Net.Create("host", HostPeer), this.codec(), HostPeer, "H");
            Host.Start(passwordHash, maxMembers, Build);
        }

        public static NetMessageCodec Codec()
        {
            var c = new NetMessageCodec();
            NetMessages.RegisterAll(c);
            return c;
        }

        // A message through the codec and back (it must decode).
        public static T RoundTrip<T>(INetMessage message) where T : INetMessage
        {
            NetMessageCodec codec = Codec();
            Assert.IsTrue(codec.TryDecode(codec.Encode(message), out INetMessage decoded, out string error), error);
            return (T)decoded;
        }

        public ClientSession Client(ulong peer, string build = Build)
        {
            LoopbackTransport transport = Net.Create("c" + peer, new NetPeerId(peer));
            var client = new ClientSession(transport, codec(), build);
            Transports.Add(client, transport);
            return client;
        }

        public ClientSession Join(ulong peer, string name = null)
        {
            ClientSession client = Client(peer);
            client.Connect("host", name ?? "P" + peer, null, null, default);
            Pump();
            Assert.That(client.State, Is.EqualTo(ClientState.Connected));
            return client;
        }

        public void Pump(int rounds = 5)
        {
            for (int i = 0; i < rounds; i++)
            {
                Host.Tick(Now);
                foreach (ClientSession client in Transports.Keys) client.Tick(Now);
            }
        }
    }

    public sealed class HostClientHandshakeTests
    {
        [Test]
        public void TwoClientsJoin()
        {
            var kit = new SessionTestKit();
            var joined = new List<NetPeerId>();
            kit.Host.MemberJoined += p => joined.Add(p);
            ClientSession a = kit.Client(2), b = kit.Client(3);
            RosterEntry[] rosterA = null, rosterB = null;
            a.Subscribe<RosterUpdate>((m, from) => rosterA = m.Members);
            b.Subscribe<RosterUpdate>((m, from) => rosterB = m.Members);

            a.Connect("host", "A", null, null, default);
            b.Connect("host", "B", null, null, default);
            kit.Pump();

            Assert.That(a.State, Is.EqualTo(ClientState.Connected));
            Assert.That(b.State, Is.EqualTo(ClientState.Connected));
            // The peer comes from the transport: Hello carries none.
            Assert.That(a.LocalPeer, Is.EqualTo(new NetPeerId(2)));
            Assert.That(b.LocalPeer, Is.EqualTo(new NetPeerId(3)));
            Assert.That(joined, Is.EquivalentTo(new[] { new NetPeerId(2), new NetPeerId(3) }));
            Assert.That(kit.Host.Roster.Count, Is.EqualTo(3));
            Assert.That(kit.Host.Roster.Members.Select(m => m.SlotIndex), Is.EquivalentTo(new[] { 0, 1, 2 }));
            Assert.That(kit.Host.Roster.Find(new NetPeerId(2)).Name, Is.EqualTo("A"));
            Assert.That(rosterA, Has.Length.EqualTo(3));
            Assert.That(rosterB, Has.Length.EqualTo(3));
            Assert.That(rosterA.Select(e => e.Peer), Is.EquivalentTo(kit.Host.Roster.Members.Select(m => m.Peer)));
            Assert.That(a.ReconnectToken, Is.Not.Null.And.Not.EqualTo(b.ReconnectToken));
        }

        [Test]
        public void WrongPasswordRejected()
        {
            var kit = new SessionTestKit(passwordHash: "p1");
            ClientSession client = kit.Client(2);
            client.Connect("host", "C", "p2", null, default);
            kit.Pump();

            Assert.That(client.State, Is.EqualTo(ClientState.Rejected));
            Assert.That(client.RejectedReason, Is.EqualTo(RejectReason.WrongPassword));
            Assert.That(kit.Host.Roster.Count, Is.EqualTo(1));
        }

        [Test]
        public void VersionMismatchRejected()
        {
            var kit = new SessionTestKit();
            ClientSession client = kit.Client(2, build: "other");
            client.Connect("host", "C", null, null, default);
            kit.Pump();

            Assert.That(client.State, Is.EqualTo(ClientState.Rejected));
            Assert.That(client.RejectedReason, Is.EqualTo(RejectReason.VersionMismatch));
            Assert.That(kit.Host.Roster.Count, Is.EqualTo(1));
        }

        [Test]
        public void LobbyFullRejected()
        {
            var kit = new SessionTestKit(maxMembers: 2);
            kit.Join(2);
            ClientSession third = kit.Client(3);
            third.Connect("host", "C", null, null, default);
            kit.Pump();

            Assert.That(third.State, Is.EqualTo(ClientState.Rejected));
            Assert.That(third.RejectedReason, Is.EqualTo(RejectReason.LobbyFull));
            Assert.That(kit.Host.Roster.Count, Is.EqualTo(2));
        }
    }
}
#endif
