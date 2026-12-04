using System;

namespace Game.Net
{
    // Bounds-checked little-endian reader. Any read past the end or over a NetProtocol limit → NetProtocolException.
    public sealed class NetReader
    {
        private readonly byte[] data;
        private readonly int end;
        private int pos;

        public NetReader(byte[] data, int offset = 0, int count = -1)
        {
            if (data == null) throw new NetProtocolException("No data");
            if (offset < 0 || offset > data.Length) throw new NetProtocolException("Bad reader range");
            if (count < 0) count = data.Length - offset;
            if (count > data.Length - offset) throw new NetProtocolException("Bad reader range");
            this.data = data;
            pos = offset;
            end = offset + count;
        }

        public int Remaining => end - pos;

        public byte ReadByte() { Need(1); return data[pos++]; }

        public bool ReadBool()
        {
            byte b = ReadByte();
            if (b > 1) throw new NetProtocolException("Bad bool: " + b);
            return b == 1;
        }

        public ushort ReadUShort()
        {
            Need(2);
            ushort v = (ushort)(data[pos] | data[pos + 1] << 8);
            pos += 2;
            return v;
        }

        public int ReadInt()
        {
            Need(4);
            int v = data[pos] | data[pos + 1] << 8 | data[pos + 2] << 16 | data[pos + 3] << 24;
            pos += 4;
            return v;
        }

        public uint ReadUInt() => unchecked((uint)ReadInt());

        public long ReadLong() => unchecked((long)ReadULong());

        public ulong ReadULong()
        {
            Need(8);
            ulong v = 0;
            for (int i = 0; i < 8; i++) v |= (ulong)data[pos + i] << (8 * i);
            pos += 8;
            return v;
        }

        public float ReadFloat()
        {
            Need(4);
            var b = new byte[4];
            Buffer.BlockCopy(data, pos, b, 0, 4);
            pos += 4;
            if (!BitConverter.IsLittleEndian) Array.Reverse(b);
            return BitConverter.ToSingle(b, 0);
        }

        public string ReadString()
        {
            ushort length = ReadUShort();
            if (length == 0xFFFF) return null;
            if (length > NetProtocol.MaxStringBytes) throw new NetProtocolException("String too long: " + length);
            Need(length);
            string s;
            try { s = NetWriter.Utf8.GetString(data, pos, length); }
            catch (ArgumentException e) { throw new NetProtocolException("Invalid UTF-8: " + e.Message); }
            pos += length;
            return s;
        }

        public byte[] ReadBytes()
        {
            int length = ReadInt();
            if (length == -1) return null;
            if (length < 0 || length > NetProtocol.MaxBytes) throw new NetProtocolException("Bad byte array length: " + length);
            Need(length);
            var result = new byte[length];
            Buffer.BlockCopy(data, pos, result, 0, length);
            pos += length;
            return result;
        }

        public NetPeerId ReadPeer() => new NetPeerId(ReadULong());

        // Every string takes at least its 2-byte length.
        public string[] ReadStringArray() => ReadArray(r => r.ReadString(), 2, "string array");

        // An array written by NetWriter.WriteArray (null for -1). Every element takes at least minElementBytes, so a count
        // the rest of the data cannot hold (or above max) is malformed: "Bad <what> length".
        public T[] ReadArray<T>(Func<NetReader, T> read, int minElementBytes, string what, int max = int.MaxValue)
        {
            int n = ReadInt();
            if (n == -1) return null;
            if (n < 0 || n > max || n > Remaining / minElementBytes) throw new NetProtocolException("Bad " + what + " length: " + n);
            var result = new T[n];
            for (int i = 0; i < n; i++) result[i] = read(this);
            return result;
        }

        private void Need(int n)
        {
            if (n < 0 || n > end - pos) throw new NetProtocolException("Read past end");
        }
    }
}
