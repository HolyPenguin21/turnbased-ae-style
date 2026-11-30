#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class SessionRelayTests
    {
        // A test-only message on a number no protocol range uses, so later catalogue entries never collide with it.
        private sealed class Blob : INetMessage
        {
            public const NetMessageType Kind = (NetMessageType)60000;
            public NetMessageType Type => Kind;
            public byte[] Data;
            public void Write(NetWriter w) => w.WriteBytes(Data);
            public static Blob Read(NetReader r) => new Blob { Data = r.ReadBytes() };
        }

        private static NetMessageCodec Codec()
        {
            NetMessageCodec codec = SessionTestKit.Codec();
            codec.Register(Blob.Kind, Blob.Read);
            return codec;
        }

        private static byte[] Random(int length, int seed)
        {
            var data = new byte[length];
            new System.Random(seed).NextBytes(data);
            return data;
        }

        [Test]
        public void LargeFrameArrives()
        {
            var kit = new SessionTestKit(codec: Codec);
            ClientSession a = kit.Join(2), b = kit.Join(3);
            kit.Host.Subscribe<Blob>((m, from) => kit.Host.Broadcast(m, from));
            var atB = new List<(byte[] Data, NetPeerId From)>();
            int atA = 0;
            b.Subscribe<Blob>((m, from) => atB.Add((m.Data, from)));
            a.Subscribe<Blob>((m, from) => atA++);
            byte[] payload = Random(1024 * 1024, 11);

            a.Send(new Blob { Data = payload });
            kit.Pump();

            Assert.That(atB, Has.Count.EqualTo(1));
            Assert.That(atB[0].Data, Is.EqualTo(payload));
            Assert.That(atB[0].From, Is.EqualTo(SessionTestKit.HostPeer));
            Assert.That(atA, Is.Zero, "the relay skips the sender");
        }

        [Test]
        public void ParallelSameTransferIdSeparate()
        {
            var kit = new SessionTestKit(codec: Codec);
            ClientSession a = kit.Join(2), b = kit.Join(3);
            var received = new Dictionary<NetPeerId, byte[]>();
            kit.Host.Subscribe<Blob>((m, from) => received.Add(from, m.Data));
            byte[] dataA = Random(600 * 1024, 21), dataB = Random(600 * 1024, 22);
            NetMessageCodec codec = Codec();
            var chunksA = new List<byte[]>(NetChunker.Split(codec.Encode(new Blob { Data = dataA }), 7));
            var chunksB = new List<byte[]>(NetChunker.Split(codec.Encode(new Blob { Data = dataB }), 7));
            Assert.That(chunksA.Count, Is.EqualTo(chunksB.Count).And.GreaterThan(1));
            LoopbackTransport ta = kit.Transports[a], tb = kit.Transports[b];

            // Both senders use TransferId 7 and the host receives their pieces interleaved.
            for (int i = 0; i < chunksA.Count; i++)
            {
                ta.Send(ta.OpenConnections[0], chunksA[i]);
                tb.Send(tb.OpenConnections[0], chunksB[i]);
            }
            kit.Pump();

            Assert.That(received.Count, Is.EqualTo(2));
            Assert.That(received[new NetPeerId(2)], Is.EqualTo(dataA));
            Assert.That(received[new NetPeerId(3)], Is.EqualTo(dataB));
            Assert.That(a.State, Is.EqualTo(ClientState.Connected));
            Assert.That(b.State, Is.EqualTo(ClientState.Connected));
        }
    }
}
#endif
