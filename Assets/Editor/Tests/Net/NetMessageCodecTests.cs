#if UNITY_INCLUDE_TESTS
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class NetMessageCodecTests
    {
        // Test-only message; uses the Ping number so it needs no wire type of its own.
        private sealed class TestMessage : INetMessage
        {
            public NetMessageType Type => NetMessageType.Ping;
            public int Number;
            public string Text;
            public byte[] Blob;

            public void Write(NetWriter w) { w.WriteInt(Number); w.WriteString(Text); w.WriteBytes(Blob); }

            public static TestMessage Read(NetReader r) => new TestMessage { Number = r.ReadInt(), Text = r.ReadString(), Blob = r.ReadBytes() };
        }

        private static NetMessageCodec Codec()
        {
            var codec = new NetMessageCodec();
            codec.Register(NetMessageType.Ping, TestMessage.Read);
            return codec;
        }

        private static TestMessage Sample() => new TestMessage { Number = -7, Text = "Привет", Blob = new byte[] { 9, 8, 7 } };

        [Test]
        public void RoundTrip()
        {
            NetMessageCodec codec = Codec();
            byte[] frame = codec.Encode(Sample());

            Assert.That(codec.TryDecode(frame, out INetMessage message, out string error), Is.True, error);
            var decoded = (TestMessage)message;
            Assert.That(decoded.Number, Is.EqualTo(-7));
            Assert.That(decoded.Text, Is.EqualTo("Привет"));
            Assert.That(decoded.Blob, Is.EqualTo(new byte[] { 9, 8, 7 }));
            Assert.That(codec.IsRegistered(NetMessageType.Ping), Is.True);
            Assert.That(codec.IsRegistered(NetMessageType.Pong), Is.False);
        }

        [Test]
        public void WrongVersionRejected()
        {
            NetMessageCodec codec = Codec();
            byte[] frame = codec.Encode(Sample());
            frame[0] ^= 0xFF;

            Assert.That(codec.TryDecode(frame, out _, out string error), Is.False);
            Assert.That(error, Is.EqualTo("version"));
        }

        [Test]
        public void UnknownTypeRejected()
        {
            byte[] frame = Codec().Encode(Sample());
            Assert.That(new NetMessageCodec().TryDecode(frame, out INetMessage message, out _), Is.False);
            Assert.That(message, Is.Null);
        }

        [Test]
        public void TruncatedRejected()
        {
            NetMessageCodec codec = Codec();
            byte[] frame = codec.Encode(Sample());
            var truncated = new byte[frame.Length - 2];
            System.Array.Copy(frame, truncated, truncated.Length);

            Assert.That(codec.TryDecode(truncated, out _, out _), Is.False);
            Assert.That(codec.TryDecode(new byte[0], out _, out _), Is.False);
            Assert.That(codec.TryDecode(null, out _, out _), Is.False);
        }

        [Test]
        public void TrailingBytesRejected()
        {
            NetMessageCodec codec = Codec();
            // Payload holds the message plus one extra byte, with a correct payload length.
            var body = new NetWriter();
            Sample().Write(body);
            body.WriteByte(0);
            var frame = new NetWriter();
            frame.WriteUShort(NetProtocol.Version);
            frame.WriteUShort((ushort)NetMessageType.Ping);
            frame.WriteByte(0);
            frame.WriteBytes(body.ToArray());

            Assert.That(codec.TryDecode(frame.ToArray(), out _, out _), Is.False);
            // An extra byte after the payload itself is rejected too.
            byte[] valid = codec.Encode(Sample());
            var padded = new byte[valid.Length + 1];
            System.Array.Copy(valid, padded, valid.Length);
            Assert.That(codec.TryDecode(padded, out _, out _), Is.False);
        }

        [Test]
        public void LargePayloadIsCompressed()
        {
            NetMessageCodec codec = Codec();
            var blob = new byte[100 * 1024];
            for (int i = 0; i < blob.Length; i++) blob[i] = (byte)(i % 7);
            var message = new TestMessage { Number = 1, Text = "big", Blob = blob };

            byte[] frame = codec.Encode(message);

            Assert.That(frame[4] & NetMessageCodec.FlagGzip, Is.Not.Zero);
            Assert.That(frame.Length, Is.LessThan(blob.Length));
            Assert.That(codec.TryDecode(frame, out INetMessage decoded, out string error), Is.True, error);
            Assert.That(((TestMessage)decoded).Blob, Is.EqualTo(blob));
        }

        [Test]
        public void SmallPayloadIsNotCompressed()
        {
            byte[] frame = Codec().Encode(Sample());
            Assert.That(frame[4], Is.Zero);
        }
    }
}
#endif
