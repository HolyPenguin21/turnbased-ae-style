using System.IO;
using System.IO.Compression;

namespace Game.Net
{
    // gzip for payloads over NetProtocol.CompressThreshold.
    public static class NetCompression
    {
        public static byte[] Compress(byte[] data)
        {
            using (var output = new MemoryStream())
            {
                using (var gzip = new GZipStream(output, CompressionMode.Compress, true))
                    gzip.Write(data, 0, data.Length);
                return output.ToArray();
            }
        }

        // More than maxBytes after decompression → NetProtocolException (a small frame must not inflate without bound).
        public static byte[] Decompress(byte[] data, int maxBytes)
        {
            if (data == null) throw new NetProtocolException("No compressed data");
            try
            {
                using (var input = new MemoryStream(data, false))
                using (var gzip = new GZipStream(input, CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    var buffer = new byte[16 * 1024];
                    int read;
                    while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (output.Length + read > maxBytes) throw new NetProtocolException("Decompressed data too large");
                        output.Write(buffer, 0, read);
                    }
                    return output.ToArray();
                }
            }
            catch (InvalidDataException e) { throw new NetProtocolException("Bad gzip: " + e.Message); }
        }
    }
}
