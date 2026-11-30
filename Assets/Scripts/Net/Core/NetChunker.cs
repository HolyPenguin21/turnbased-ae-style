using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace Game.Net
{
    // Splits a frame larger than NetProtocol.ChunkSize into Chunk frames. A Chunk frame itself is slightly larger than
    // ChunkSize (its own header): the sender must not chunk it again.
    public static class NetChunker
    {
        public static bool NeedsChunking(byte[] frame) => frame.Length > NetProtocol.ChunkSize;

        public static IEnumerable<byte[]> Split(byte[] frame, uint transferId)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Length == 0) throw new ArgumentException("Empty frame", nameof(frame));
            int count = (frame.Length + NetProtocol.ChunkSize - 1) / NetProtocol.ChunkSize;
            if (count > ushort.MaxValue) throw new NetProtocolException("Frame too large to chunk: " + frame.Length);

            byte[] hash;
            using (var sha = SHA256.Create()) hash = sha.ComputeHash(frame);

            var frames = new byte[count][];
            for (int i = 0; i < count; i++)
            {
                int offset = i * NetProtocol.ChunkSize;
                int size = Math.Min(NetProtocol.ChunkSize, frame.Length - offset);
                var data = new byte[size];
                Buffer.BlockCopy(frame, offset, data, 0, size);
                frames[i] = NetMessageCodec.EncodeFrame(new Chunk
                {
                    TransferId = transferId,
                    Index = (ushort)i,
                    Count = (ushort)count,
                    TotalLength = frame.Length,
                    Sha256 = i == 0 ? hash : null,
                    Data = data,
                }, false);
            }
            return frames;
        }
    }
}
