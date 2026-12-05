using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace Game.Net
{
    // Reassembles chunked frames of ONE connection: TransferId is unique only per sender, so the session keeps one
    // assembler per connection. Chunks may arrive in any order; a transfer idle for ChunkTimeoutMs is dropped.
    public sealed class NetChunkAssembler
    {
        // Frames are at most MaxBytes of payload plus the frame header; buffered data of all open transfers is capped.
        private const long MaxFrameLength = NetProtocol.MaxBytes + 64L;
        private const long MaxBufferedBytes = 2 * MaxFrameLength;

        private sealed class Transfer
        {
            public ushort Count;
            public int TotalLength;
            public byte[] Sha256;
            public byte[][] Parts;
            public int Received;
            public long LastActivityMs;
        }

        private readonly Dictionary<uint, Transfer> transfers = new Dictionary<uint, Transfer>();
        private long bufferedBytes;

        public int PendingTransfers => transfers.Count;

        // chunkPayload = the payload of a Chunk frame (the serialized Chunk message).
        public bool TryAdd(byte[] chunkPayload, long nowMs, out byte[] frame)
        {
            frame = null;
            Chunk chunk;
            try
            {
                var reader = new NetReader(chunkPayload);
                chunk = Chunk.Read(reader);
                if (reader.Remaining != 0) return false;
            }
            catch (NetProtocolException) { return false; }
            return TryAdd(chunk, nowMs, out frame);
        }

        // True when the transfer is complete, its length matches and its sha256 matches; the transfer is then removed.
        public bool TryAdd(Chunk chunk, long nowMs, out byte[] frame) => TryAdd(chunk, nowMs, out frame, out _);

        // As above; error is set when the piece or the whole transfer is corrupt (malformed or repeated piece, pieces
        // that disagree, too much buffered data, wrong length or hash): the sender broke the protocol (Protocol.md §1).
        // False with no error = the transfer still waits for pieces.
        public bool TryAdd(Chunk chunk, long nowMs, out byte[] frame, out string error)
        {
            frame = null;
            error = null;
            if (!IsWellFormed(chunk)) { error = "Malformed chunk"; return false; }

            if (!transfers.TryGetValue(chunk.TransferId, out Transfer t))
            {
                t = new Transfer { Count = chunk.Count, TotalLength = chunk.TotalLength, Parts = new byte[chunk.Count][] };
                transfers.Add(chunk.TransferId, t);
            }
            else if (t.Count != chunk.Count || t.TotalLength != chunk.TotalLength)
            {
                Remove(chunk.TransferId, t);
                error = "Chunks of transfer " + chunk.TransferId + " disagree";
                return false;
            }
            t.LastActivityMs = nowMs;
            if (t.Parts[chunk.Index] != null)
            {
                Remove(chunk.TransferId, t);
                error = "Repeated chunk " + chunk.Index + " of transfer " + chunk.TransferId;
                return false;
            }
            if (bufferedBytes + chunk.Data.Length > MaxBufferedBytes)
            {
                Remove(chunk.TransferId, t);
                error = "Too much chunked data buffered";
                return false;
            }
            t.Parts[chunk.Index] = chunk.Data;
            bufferedBytes += chunk.Data.Length;
            t.Received++;
            if (chunk.Index == 0) t.Sha256 = chunk.Sha256;
            if (t.Received < t.Count) return false;

            Remove(chunk.TransferId, t);
            long total = 0;
            foreach (byte[] part in t.Parts) total += part.Length;
            if (total != t.TotalLength) { error = "Chunked frame length mismatch"; return false; }
            var assembled = new byte[total];
            int offset = 0;
            foreach (byte[] part in t.Parts)
            {
                Buffer.BlockCopy(part, 0, assembled, offset, part.Length);
                offset += part.Length;
            }
            byte[] hash;
            using (var sha = SHA256.Create()) hash = sha.ComputeHash(assembled);
            if (!SameBytes(hash, t.Sha256)) { error = "Chunked frame hash mismatch"; return false; }
            frame = assembled;
            return true;
        }

        // Drops transfers with no new piece for ChunkTimeoutMs.
        public void DropExpired(long nowMs)
        {
            List<uint> expired = null;
            foreach (KeyValuePair<uint, Transfer> pair in transfers)
            {
                if (nowMs - pair.Value.LastActivityMs > NetProtocol.ChunkTimeoutMs)
                    { if (expired == null) expired = new List<uint>(); expired.Add(pair.Key); }
            }
            if (expired == null) return;
            foreach (uint id in expired) Remove(id, transfers[id]);
        }

        private static bool IsWellFormed(Chunk c)
        {
            if (c == null || c.Data == null || c.Data.Length == 0 || c.Data.Length > NetProtocol.ChunkSize) return false;
            if (c.Count == 0 || c.Index >= c.Count) return false;
            if (c.TotalLength <= 0 || c.TotalLength > MaxFrameLength) return false;
            if ((c.TotalLength + (long)NetProtocol.ChunkSize - 1) / NetProtocol.ChunkSize != c.Count) return false;
            return c.Index == 0 ? c.Sha256 != null && c.Sha256.Length == 32 : c.Sha256 == null;
        }

        private void Remove(uint id, Transfer t)
        {
            foreach (byte[] part in t.Parts)
                if (part != null) bufferedBytes -= part.Length;
            transfers.Remove(id);
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }
}
