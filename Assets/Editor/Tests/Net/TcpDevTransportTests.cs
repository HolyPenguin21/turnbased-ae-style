#if UNITY_INCLUDE_TESTS
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Game.Net;
using Game.Net.Dev;
using NUnit.Framework;

namespace Game.EditorTests
{
    // Real loopback sockets: the host listens on port 0 and the client connects to BoundPort.
    public sealed class TcpDevTransportTests
    {
        private const int TimeoutMs = 10_000;
        private static readonly NetPeerId HostPeer = new NetPeerId(0x0102030405060708UL), ClientPeer = new NetPeerId(2);

        private TcpDevTransport host, client;
        private readonly List<TransportEvent> atHost = new List<TransportEvent>(), atClient = new List<TransportEvent>();

        [SetUp]
        public void SetUp()
        {
            host = new TcpDevTransport(HostPeer, 0);
            host.Listen();
            client = new TcpDevTransport(ClientPeer, 0);
            atHost.Clear();
            atClient.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            client?.Dispose();
            host?.Dispose();
        }

        private string HostAddress => "127.0.0.1:" + host.BoundPort;

        // Polls both sides until the condition holds; fails after TimeoutMs.
        private void PumpUntil(Func<bool> done, string what)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                host?.Poll(atHost);
                client?.Poll(atClient);
                if (done()) return;
                if (clock.ElapsedMilliseconds > TimeoutMs) Assert.Fail("Timed out waiting for " + what);
                Thread.Sleep(1);
            }
        }

        private static int Count(List<TransportEvent> events, TransportEventKind kind) =>
            events.FindAll(e => e.Kind == kind).Count;

        private (NetConnectionId AtClient, NetConnectionId AtHost) ConnectPair()
        {
            NetConnectionId id = client.Connect(HostAddress);
            PumpUntil(() => Count(atHost, TransportEventKind.Connected) == 1 && Count(atClient, TransportEventKind.Connected) == 1,
                "Connected on both sides");
            NetConnectionId atHostId = atHost.Find(e => e.Kind == TransportEventKind.Connected).Connection;
            atHost.Clear();
            atClient.Clear();
            return (id, atHostId);
        }

        [Test]
        public void ConnectsWithPreamblePeers()
        {
            Assert.That(host.IsListening, Is.True);
            Assert.That(host.BoundPort, Is.GreaterThan(0));

            NetConnectionId id = client.Connect(HostAddress);
            PumpUntil(() => Count(atHost, TransportEventKind.Connected) == 1 && Count(atClient, TransportEventKind.Connected) == 1,
                "Connected on both sides");

            TransportEvent hostSide = atHost.Find(e => e.Kind == TransportEventKind.Connected);
            TransportEvent clientSide = atClient.Find(e => e.Kind == TransportEventKind.Connected);
            Assert.That(hostSide.RemotePeer, Is.EqualTo(ClientPeer));
            Assert.That(hostSide.Connection.IsValid, Is.True);
            Assert.That(clientSide.RemotePeer, Is.EqualTo(HostPeer), "all 8 preamble bytes, little-endian");
            Assert.That(clientSide.Connection, Is.EqualTo(id));
        }

        [Test]
        public void OrderedThousandMessages()
        {
            // Sent right after Connect, before the TCP connect completes: the frames wait for it.
            NetConnectionId id = client.Connect(HostAddress);
            for (int i = 0; i < 1000; i++) client.Send(id, BitConverter.GetBytes(i));

            PumpUntil(() => Count(atHost, TransportEventKind.Data) == 1000, "1000 frames");
            List<TransportEvent> data = atHost.FindAll(e => e.Kind == TransportEventKind.Data);
            for (int i = 0; i < 1000; i++)
            {
                Assert.That(BitConverter.ToInt32(data[i].Data, 0), Is.EqualTo(i), "frame " + i);
                Assert.That(data[i].RemotePeer, Is.EqualTo(ClientPeer));
            }
            Assert.That(atHost[0].Kind, Is.EqualTo(TransportEventKind.Connected), "Connected comes before the data");
        }

        [Test]
        public void LargeFrame()
        {
            var (atClientId, atHostId) = ConnectPair();
            var frame = new byte[2 * 1024 * 1024];
            new Random(7).NextBytes(frame);
            host.Send(atHostId, frame);
            client.Send(atClientId, new byte[0]);

            PumpUntil(() => Count(atClient, TransportEventKind.Data) == 1 && Count(atHost, TransportEventKind.Data) == 1,
                "the 2 MB frame and the empty frame");
            Assert.That(atClient[0].Data, Is.EqualTo(frame));
            Assert.That(atHost[0].Data, Is.Empty);
        }

        [Test]
        public void CloseRaisesDisconnected()
        {
            var (atClientId, _) = ConnectPair();
            for (int i = 0; i < 3; i++) client.Send(atClientId, new[] { (byte)i });
            client.Close(atClientId, "bye");
            client.Send(atClientId, new byte[] { 99 }); // closed: lost

            PumpUntil(() => Count(atHost, TransportEventKind.Disconnected) == 1, "Disconnected at the host");
            Assert.That(atHost.ConvertAll(e => e.Kind), Is.EqualTo(new[]
            {
                TransportEventKind.Data, TransportEventKind.Data, TransportEventKind.Data, TransportEventKind.Disconnected,
            }), "every frame sent before the close arrives first");
            Assert.That(atHost[2].Data, Is.EqualTo(new byte[] { 2 }));
            Assert.That(atHost[3].RemotePeer, Is.EqualTo(ClientPeer));

            client.Poll(atClient);
            Assert.That(atClient, Is.Empty, "a local close raises no event on the closing side");
        }

        // As with LoopbackTransport: Connect, Send, Close in one go still delivers the frames, then the close.
        [Test]
        public void CloseWhileConnectingDeliversQueuedFrames()
        {
            NetConnectionId id = client.Connect(HostAddress);
            client.Send(id, new byte[] { 5 });
            client.Send(id, new byte[] { 6 });
            client.Close(id, "bye");

            PumpUntil(() => Count(atHost, TransportEventKind.Disconnected) == 1, "Disconnected at the host");
            Assert.That(atHost.ConvertAll(e => e.Kind), Is.EqualTo(new[]
            {
                TransportEventKind.Connected, TransportEventKind.Data, TransportEventKind.Data, TransportEventKind.Disconnected,
            }));
            Assert.That(atHost[2].Data, Is.EqualTo(new byte[] { 6 }));
            client.Poll(atClient);
            Assert.That(atClient, Is.Empty);
        }

        // Data still flowing towards the closing side: the frames sent before the close arrive and the remote side
        // sees an orderly end of stream. (Whether a hard close would reset here depends on timing, so this is a
        // delivery check, not a proof that Close drains.)
        [Test]
        public void CloseWhileReceivingIsOrderly()
        {
            var (atClientId, atHostId) = ConnectPair();
            var bulk = new byte[2 * 1024 * 1024];
            for (int i = 0; i < 4; i++) host.Send(atHostId, bulk);
            for (int i = 0; i < 3; i++) client.Send(atClientId, new[] { (byte)i });
            client.Close(atClientId, "bye");

            PumpUntil(() => Count(atHost, TransportEventKind.Disconnected) == 1, "Disconnected at the host");
            Assert.That(Count(atHost, TransportEventKind.Data), Is.EqualTo(3));
            Assert.That(atHost[3].Reason, Is.EqualTo("closed"), "an end of stream, not a reset");
        }

        [Test]
        public void HostCloseAfterSendDeliversFramesFirst()
        {
            var (_, atHostId) = ConnectPair();
            host.Send(atHostId, new byte[] { 1 }); // e.g. Reject, then Close
            host.Close(atHostId, "rejected");

            PumpUntil(() => Count(atClient, TransportEventKind.Disconnected) == 1, "Disconnected at the client");
            Assert.That(atClient.ConvertAll(e => e.Kind),
                Is.EqualTo(new[] { TransportEventKind.Data, TransportEventKind.Disconnected }));
            Assert.That(atHost, Is.Empty);
        }

        [Test]
        public void FailedConnectReturnsIdAndReportsUnreachable()
        {
            var closed = new TcpDevTransport(new NetPeerId(9), 0);
            closed.Listen();
            int deadPort = closed.BoundPort;
            closed.Dispose();

            NetConnectionId id = client.Connect("127.0.0.1:" + deadPort);
            NetConnectionId bad = client.Connect("not an address");
            Assert.That(id.IsValid && bad.IsValid && id != bad, Is.True);

            PumpUntil(() => Count(atClient, TransportEventKind.Disconnected) == 2, "two Disconnected");
            Assert.That(Count(atClient, TransportEventKind.Connected), Is.Zero);
            foreach (TransportEvent e in atClient) Assert.That(e.Reason, Is.EqualTo("unreachable"));
            Assert.That(atClient.ConvertAll(e => e.Connection), Is.EquivalentTo(new[] { id, bad }));
        }

        [Test]
        public void DisposeDisconnectsRemoteWithoutHanging()
        {
            ConnectPair();
            var clock = Stopwatch.StartNew();
            host.Dispose();
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(3000), "Dispose joins its threads with a bound");
            Assert.That(host.IsListening, Is.False);
            Assert.Throws<ObjectDisposedException>(() => host.Connect(HostAddress));
            host = null;

            PumpUntil(() => Count(atClient, TransportEventKind.Disconnected) == 1, "Disconnected at the client");
        }

        [Test]
        public void TwoClientsGetSeparateConnections()
        {
            var second = new TcpDevTransport(new NetPeerId(3), 0);
            var atSecond = new List<TransportEvent>();
            try
            {
                NetConnectionId a = client.Connect(HostAddress), b = second.Connect(HostAddress);
                client.Send(a, new byte[] { 2 });
                second.Send(b, new byte[] { 3 });
                PumpUntil(() => { second.Poll(atSecond); return Count(atHost, TransportEventKind.Data) == 2; }, "two frames");

                foreach (TransportEvent e in atHost.FindAll(x => x.Kind == TransportEventKind.Data))
                {
                    TransportEvent connected = atHost.Find(x => x.Kind == TransportEventKind.Connected && x.Connection == e.Connection);
                    Assert.That(connected.RemotePeer, Is.EqualTo(e.RemotePeer));
                    Assert.That(e.RemotePeer.Value, Is.EqualTo((ulong)e.Data[0]), "each connection carries its own peer");
                }
            }
            finally { second.Dispose(); }
        }

        // The S02 sessions over real sockets: handshake, then a client leaving is seen by the host.
        [Test]
        public void SessionsHandshakeOverTcp()
        {
            var codec = new NetMessageCodec();
            NetMessages.RegisterAll(codec);
            var hostSession = new HostSession(host, codec, HostPeer, "H");
            hostSession.Start(null, 4, "b");
            var clientSession = new ClientSession(client, codec, "b");
            var joined = new List<NetPeerId>();
            hostSession.MemberJoined += joined.Add;
            long now = 0;

            clientSession.Connect(HostAddress, "Bob", null, null, default);
            var clock = Stopwatch.StartNew();
            while (clientSession.State != ClientState.Connected || joined.Count == 0)
            {
                hostSession.Tick(now);
                clientSession.Tick(now);
                if (clock.ElapsedMilliseconds > TimeoutMs) Assert.Fail("Timed out: client is " + clientSession.State);
                Thread.Sleep(1);
            }
            Assert.That(joined, Is.EqualTo(new[] { ClientPeer }), "the host knows the client by the preamble peer");
            Assert.That(clientSession.LocalPeer, Is.EqualTo(ClientPeer));
        }
    }
}
#endif
