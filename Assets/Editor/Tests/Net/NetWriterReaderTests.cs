#if UNITY_INCLUDE_TESTS
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class NetWriterReaderTests
    {
        [Test]
        public void RoundTripsAllPrimitives()
        {
            var w = new NetWriter();
            w.WriteByte(byte.MaxValue); w.WriteBool(true); w.WriteBool(false);
            w.WriteUShort(ushort.MaxValue); w.WriteInt(int.MinValue); w.WriteInt(int.MaxValue); w.WriteUInt(uint.MaxValue);
            w.WriteLong(long.MinValue); w.WriteLong(long.MaxValue); w.WriteULong(ulong.MaxValue);
            w.WriteFloat(-1.5f); w.WriteFloat(float.MaxValue);
            w.WriteBytes(new byte[] { 0, 1, 255 }); w.WriteBytes(new byte[0]); w.WriteBytes(null);
            w.WritePeer(new NetPeerId(42)); w.WritePeer(NetPeerId.None);
            w.WriteStringArray(new[] { "a", null, "" }); w.WriteStringArray(null);

            var r = new NetReader(w.ToArray());
            Assert.That(r.ReadByte(), Is.EqualTo(byte.MaxValue));
            Assert.That(r.ReadBool(), Is.True);
            Assert.That(r.ReadBool(), Is.False);
            Assert.That(r.ReadUShort(), Is.EqualTo(ushort.MaxValue));
            Assert.That(r.ReadInt(), Is.EqualTo(int.MinValue));
            Assert.That(r.ReadInt(), Is.EqualTo(int.MaxValue));
            Assert.That(r.ReadUInt(), Is.EqualTo(uint.MaxValue));
            Assert.That(r.ReadLong(), Is.EqualTo(long.MinValue));
            Assert.That(r.ReadLong(), Is.EqualTo(long.MaxValue));
            Assert.That(r.ReadULong(), Is.EqualTo(ulong.MaxValue));
            Assert.That(r.ReadFloat(), Is.EqualTo(-1.5f));
            Assert.That(r.ReadFloat(), Is.EqualTo(float.MaxValue));
            Assert.That(r.ReadBytes(), Is.EqualTo(new byte[] { 0, 1, 255 }));
            Assert.That(r.ReadBytes(), Is.Empty);
            Assert.That(r.ReadBytes(), Is.Null);
            Assert.That(r.ReadPeer(), Is.EqualTo(new NetPeerId(42)));
            Assert.That(r.ReadPeer().IsValid, Is.False);
            Assert.That(r.ReadStringArray(), Is.EqualTo(new[] { "a", null, "" }));
            Assert.That(r.ReadStringArray(), Is.Null);
            Assert.That(r.Remaining, Is.Zero);
        }

        [Test]
        public void NullAndUnicodeStrings()
        {
            var w = new NetWriter();
            w.WriteString(null); w.WriteString(""); w.WriteString("Тест"); w.WriteString("🙂 ok");

            var r = new NetReader(w.ToArray());
            Assert.That(r.ReadString(), Is.Null);
            Assert.That(r.ReadString(), Is.EqualTo(""));
            Assert.That(r.ReadString(), Is.EqualTo("Тест"));
            Assert.That(r.ReadString(), Is.EqualTo("🙂 ok"));
            Assert.That(r.Remaining, Is.Zero);
        }

        [Test]
        public void ReadPastEndThrows()
        {
            var r = new NetReader(new byte[] { 1, 2, 3 });
            Assert.Throws<NetProtocolException>(() => r.ReadInt());
        }

        [Test]
        public void StringOverLimitThrows()
        {
            // Length prefix 5000 (over MaxStringBytes) followed by 5000 bytes: the limit is enforced before reading.
            var data = new byte[2 + 5000];
            data[0] = 5000 & 0xFF;
            data[1] = 5000 >> 8;
            var r = new NetReader(data);
            Assert.Throws<NetProtocolException>(() => r.ReadString());
            Assert.Throws<NetProtocolException>(() => new NetWriter().WriteString(new string('x', 5000)));
        }

        [Test]
        public void InvalidUtf8Throws()
        {
            var r = new NetReader(new byte[] { 2, 0, 0xC3, 0x28 });
            Assert.Throws<NetProtocolException>(() => r.ReadString());
        }
    }
}
#endif
