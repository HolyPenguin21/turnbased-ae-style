using System;
using System.Collections.Generic;

namespace Game.Net
{
    // Frame (Docs/Multiplayer/Protocol.md §1): ushort version, ushort type, byte flags, int payloadLength, payload.
    // flags bit0 = gzip payload, bit1 = chunk frame. Decoding never throws: a bad frame is (false, error).
    public sealed class NetMessageCodec
    {
        public const byte FlagGzip = 1, FlagChunk = 2;
        private const byte KnownFlags = FlagGzip | FlagChunk;

        private readonly Dictionary<NetMessageType, Func<NetReader, INetMessage>> readers =
            new Dictionary<NetMessageType, Func<NetReader, INetMessage>>();

        public void Register<T>(NetMessageType type, Func<NetReader, T> read) where T : INetMessage
        {
            if (read == null) throw new ArgumentNullException(nameof(read));
            if (readers.ContainsKey(type)) throw new InvalidOperationException("Message type already registered: " + type);
            readers.Add(type, r => read(r));
        }

        public bool IsRegistered(NetMessageType type) => readers.ContainsKey(type);

        public byte[] Encode(INetMessage message) => EncodeFrame(message, true);

        // Chunk frames carry an already compressed frame, so they are written without a second gzip pass.
        internal static byte[] EncodeFrame(INetMessage message, bool allowCompression)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            var body = new NetWriter();
            message.Write(body);
            byte[] payload = body.ToArray();
            byte flags = message.Type == NetMessageType.Chunk ? FlagChunk : (byte)0;
            if (allowCompression && payload.Length > NetProtocol.CompressThreshold)
            {
                payload = NetCompression.Compress(payload);
                flags |= FlagGzip;
            }
            var frame = new NetWriter(payload.Length + 16);
            frame.WriteUShort(NetProtocol.Version);
            frame.WriteUShort((ushort)message.Type);
            frame.WriteByte(flags);
            frame.WriteBytes(payload);
            return frame.ToArray();
        }

        public bool TryDecode(byte[] frame, out INetMessage message, out string error)
        {
            message = null;
            error = null;
            try
            {
                var header = new NetReader(frame);
                ushort version = header.ReadUShort();
                if (version != NetProtocol.Version) { error = "version"; return false; }
                var type = (NetMessageType)header.ReadUShort();
                byte flags = header.ReadByte();
                if ((flags & ~KnownFlags) != 0) { error = "Unknown frame flags: " + flags; return false; }
                if (!readers.TryGetValue(type, out Func<NetReader, INetMessage> read))
                {
                    error = "Unknown message type: " + (ushort)type;
                    return false;
                }
                byte[] payload = header.ReadBytes();
                if (payload == null) { error = "Missing payload"; return false; }
                if (header.Remaining != 0) { error = "Trailing bytes after payload"; return false; }
                if ((flags & FlagGzip) != 0) payload = NetCompression.Decompress(payload, NetProtocol.MaxBytes);

                var body = new NetReader(payload);
                INetMessage decoded = read(body);
                if (decoded == null || decoded.Type != type) { error = "Reader returned a wrong message for " + type; return false; }
                if (body.Remaining != 0) { error = "Trailing bytes in " + type; return false; }
                message = decoded;
                return true;
            }
            catch (Exception e)
            {
                // NetProtocolException, InvalidDataException, or a message Read rejecting its own fields.
                error = e.Message;
                return false;
            }
        }
    }
}
