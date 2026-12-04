using System;
using System.Text;

namespace Game.Net
{
    // Little-endian binary writer. Shifts by hand (no BinaryPrimitives): ai-verify builds the tests as net472.
    public sealed class NetWriter
    {
        // Typed by its contract: a strict UTF-8 encoder is stateless (invalid input throws instead of being replaced).
        internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        private byte[] buf;
        private int len;

        public NetWriter(int capacity = 64) { buf = new byte[Math.Max(16, capacity)]; }

        public int Length => len;

        public void WriteByte(byte v) { Ensure(1); buf[len++] = v; }
        public void WriteBool(bool v) => WriteByte(v ? (byte)1 : (byte)0);

        public void WriteUShort(ushort v) { Ensure(2); buf[len++] = (byte)v; buf[len++] = (byte)(v >> 8); }

        public void WriteInt(int v)
        {
            Ensure(4);
            buf[len++] = (byte)v; buf[len++] = (byte)(v >> 8); buf[len++] = (byte)(v >> 16); buf[len++] = (byte)(v >> 24);
        }

        public void WriteUInt(uint v) => WriteInt(unchecked((int)v));

        public void WriteLong(long v) => WriteULong(unchecked((ulong)v));

        public void WriteULong(ulong v)
        {
            Ensure(8);
            for (int i = 0; i < 8; i++) buf[len++] = (byte)(v >> (8 * i));
        }

        public void WriteFloat(float v)
        {
            byte[] b = BitConverter.GetBytes(v);
            if (!BitConverter.IsLittleEndian) Array.Reverse(b);
            WriteRaw(b, 0, b.Length);
        }

        // null → ushort 0xFFFF; otherwise ushort UTF-8 length + bytes.
        public void WriteString(string v)
        {
            if (v == null) { WriteUShort(0xFFFF); return; }
            byte[] bytes;
            try { bytes = Utf8.GetBytes(v); }
            catch (ArgumentException e) { throw new NetProtocolException("Invalid string: " + e.Message); }
            if (bytes.Length > NetProtocol.MaxStringBytes) throw new NetProtocolException("String too long: " + bytes.Length);
            WriteUShort((ushort)bytes.Length);
            WriteRaw(bytes, 0, bytes.Length);
        }

        // null → int -1; otherwise int length + bytes.
        public void WriteBytes(byte[] v)
        {
            if (v == null) { WriteInt(-1); return; }
            if (v.Length > NetProtocol.MaxBytes) throw new NetProtocolException("Byte array too long: " + v.Length);
            WriteInt(v.Length);
            WriteRaw(v, 0, v.Length);
        }

        public void WritePeer(NetPeerId v) => WriteULong(v.Value);

        // null → int -1; otherwise int n + n strings.
        public void WriteStringArray(string[] v) => WriteArray(v, (w, s) => w.WriteString(s));

        // Every array of the protocol: its length (null → -1, Messages.md §1), then each element by `write`.
        public void WriteArray<T>(T[] items, Action<NetWriter, T> write)
        {
            if (items == null) { WriteInt(-1); return; }
            WriteInt(items.Length);
            for (int i = 0; i < items.Length; i++) write(this, items[i]);
        }

        public byte[] ToArray()
        {
            var result = new byte[len];
            Buffer.BlockCopy(buf, 0, result, 0, len);
            return result;
        }

        internal void WriteRaw(byte[] src, int offset, int count)
        {
            Ensure(count);
            Buffer.BlockCopy(src, offset, buf, len, count);
            len += count;
        }

        // A frame is a payload of at most MaxBytes plus a small header; anything bigger is a caller bug.
        private void Ensure(int n)
        {
            long need = (long)len + n;
            if (need > NetProtocol.MaxBytes + 64L) throw new NetProtocolException("Message too large");
            if (need <= buf.Length) return;
            long size = buf.Length;
            while (size < need) size *= 2;
            Array.Resize(ref buf, (int)Math.Min(size, int.MaxValue));
        }
    }
}
