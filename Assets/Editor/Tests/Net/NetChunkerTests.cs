#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using System.Linq;
using Game.Net;
using NUnit.Framework;

namespace Game.EditorTests
{
    public sealed class NetChunkerTests
    {
        private static byte[] RandomFrame(int length, int seed)
        {
            var data = new byte[length];
            new System.Random(seed).NextBytes(data);
            return data;
        }

        // Split output is a list of Chunk frames; the session decodes them with the codec before the assembler.
        private static List<Chunk> SplitToChunks(byte[] frame, uint transferId)
        {
            var codec = new NetMessageCodec();
            codec.Register(NetMessageType.Chunk, Chunk.Read);
            var chunks = new List<Chunk>();
            foreach (byte[] chunkFrame in NetChunker.Split(frame, transferId))
            {
                Assert.That(codec.TryDecode(chunkFrame, out INetMessage message, out string error), Is.True, error);
                chunks.Add((Chunk)message);
            }
            return chunks;
        }

        [Test]
        public void SplitAndAssembleAnyOrder()
        {
            byte[] frame = RandomFrame(1024 * 1024 + 17, 1);
            Assert.That(NetChunker.NeedsChunking(frame), Is.True);
            List<Chunk> chunks = SplitToChunks(frame, 5);
            Assert.That(chunks.Count, Is.EqualTo(5));
            Assert.That(chunks.Count(c => c.Sha256 != null), Is.EqualTo(1));

            var shuffled = chunks.OrderBy(c => (c.Index * 7 + 3) % chunks.Count).ToList();
            var assembler = new NetChunkAssembler();
            byte[] assembled = null;
            for (int i = 0; i < shuffled.Count; i++)
            {
                bool done = assembler.TryAdd(shuffled[i], 1000, out byte[] result);
                Assert.That(done, Is.EqualTo(i == shuffled.Count - 1));
                if (done) assembled = result;
            }

            Assert.That(assembled, Is.EqualTo(frame));
            Assert.That(assembler.PendingTransfers, Is.Zero);
        }

        [Test]
        public void LargeMessageSurvivesEncodeSplitAssembleDecode()
        {
            // Random data does not compress, so the encoded frame stays over ChunkSize.
            var original = new Chunk { TransferId = 77, Index = 0, Count = 1, TotalLength = 1, Data = RandomFrame(300 * 1024, 5) };
            var codec = new NetMessageCodec();
            codec.Register(NetMessageType.Chunk, Chunk.Read);
            byte[] frame = codec.Encode(original);
            Assert.That(NetChunker.NeedsChunking(frame), Is.True);

            var assembler = new NetChunkAssembler();
            byte[] assembled = null;
            foreach (Chunk chunk in SplitToChunks(frame, 1))
                if (assembler.TryAdd(chunk, 0, out byte[] result)) assembled = result;

            Assert.That(codec.TryDecode(assembled, out INetMessage message, out string error), Is.True, error);
            var decoded = (Chunk)message;
            Assert.That(decoded.TransferId, Is.EqualTo(77));
            Assert.That(decoded.Data, Is.EqualTo(original.Data));
        }

        [Test]
        public void PayloadOverloadAssembles()
        {
            byte[] frame = RandomFrame(NetProtocol.ChunkSize + 1, 4);
            var assembler = new NetChunkAssembler();
            byte[] assembled = null;
            foreach (Chunk chunk in SplitToChunks(frame, 9))
            {
                var w = new NetWriter();
                chunk.Write(w);
                if (assembler.TryAdd(w.ToArray(), 0, out byte[] result)) assembled = result;
            }
            Assert.That(assembled, Is.EqualTo(frame));
        }

        [Test]
        public void CorruptedChunkRejected()
        {
            byte[] frame = RandomFrame(600 * 1024, 2);
            List<Chunk> chunks = SplitToChunks(frame, 7);
            chunks[1].Data[10] ^= 0xFF;

            var assembler = new NetChunkAssembler();
            bool done = false;
            string error = null;
            foreach (Chunk chunk in chunks)
            {
                Assert.That(error, Is.Null, "only the last piece shows the damage");
                done = assembler.TryAdd(chunk, 0, out _, out error);
            }

            Assert.That(done, Is.False);
            Assert.That(error, Does.Contain("hash"), "a broken transfer is a protocol error, not a quiet drop");
            Assert.That(assembler.PendingTransfers, Is.Zero);
        }

        [Test]
        public void RepeatedOrDisagreeingPieceIsAProtocolError()
        {
            List<Chunk> chunks = SplitToChunks(RandomFrame(3 * NetProtocol.ChunkSize, 6), 13);
            var assembler = new NetChunkAssembler();
            Assert.That(assembler.TryAdd(chunks[0], 0, out _, out string error), Is.False);
            Assert.That(error, Is.Null, "waiting for the rest");
            Assert.That(assembler.TryAdd(chunks[0], 0, out _, out error), Is.False);
            Assert.That(error, Does.Contain("Repeated"));
            Assert.That(assembler.PendingTransfers, Is.Zero);

            Assert.That(assembler.TryAdd(chunks[0], 0, out _, out error), Is.False);
            chunks[1].Count = 4;
            chunks[1].TotalLength = 4 * NetProtocol.ChunkSize;
            Assert.That(assembler.TryAdd(chunks[1], 0, out _, out error), Is.False);
            Assert.That(error, Does.Contain("disagree"));
            Assert.That(assembler.PendingTransfers, Is.Zero);
        }

        [Test]
        public void ExpiredTransferDropped()
        {
            byte[] frame = RandomFrame(4 * NetProtocol.ChunkSize, 3);
            List<Chunk> chunks = SplitToChunks(frame, 11);
            var assembler = new NetChunkAssembler();
            for (int i = 0; i < chunks.Count / 2; i++)
                Assert.That(assembler.TryAdd(chunks[i], 0, out _), Is.False);
            Assert.That(assembler.PendingTransfers, Is.EqualTo(1));

            assembler.DropExpired(31_000);

            Assert.That(assembler.PendingTransfers, Is.Zero);
            bool done = false;
            for (int i = chunks.Count / 2; i < chunks.Count; i++)
                done = assembler.TryAdd(chunks[i], 31_000, out _);
            Assert.That(done, Is.False);
        }
    }
}
#endif
