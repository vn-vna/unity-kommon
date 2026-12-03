using System.IO;
using System.IO.Compression;
using System;
using Newtonsoft.Json.Bson;
using Newtonsoft.Json.Linq;

namespace Com.Scheherazade.Common.ItemDatabase.Editor
{
    // Same gzip BSON wrapper as DataSync; no adapter initialization or storage access.
    internal static class SavedItemDebugBson
    {
        private static readonly uint[] CrcTable = MakeCrcTable();

        private static uint[] MakeCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                uint value = i;
                for (int bit = 0; bit < 8; bit++)
                    value = (value >> 1) ^ ((value & 1) == 0 ? 0u : 0xedb88320u);
                table[i] = value;
            }
            return table;
        }

        private static uint ReadUInt32(byte[] bytes, int at)
            => (uint)(bytes[at] | (bytes[at + 1] << 8) | (bytes[at + 2] << 16) | (bytes[at + 3] << 24));

        // Inflater input must not read ahead into junk or a second member, and running out
        // of input is an error, not successful completion. The bounded body allows this
        // strict framing without interpreting DEFLATE blocks or using native APIs.
        private sealed class StrictDeflateBody : MemoryStream
        {
            internal StrictDeflateBody(byte[] bytes, int offset, int count)
                : base(bytes, offset, count, writable: false) { }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (count == 0) return 0;
                buffer[offset] = (byte)ReadByte();
                return 1;
            }

            public override int Read(Span<byte> buffer)
            {
                if (buffer.Length == 0) return 0;
                buffer[0] = (byte)ReadByte();
                return 1;
            }

            public override int ReadByte()
            {
                int value = base.ReadByte();
                if (value < 0) throw new InvalidDataException("Gzip DEFLATE body is truncated.");
                return value;
            }
        }

        private static void InflateSingleMember(byte[] bytes, Stream output)
        {
            const int headerLength = 10;
            const int trailerLength = 8;
            // The translator emits an ordinary DEFLATE member without optional header fields.
            // Fail closed for variants rather than accidentally treating a header field as data.
            if (bytes.Length <= headerLength + trailerLength || bytes.Length > SavedItemDebugFiles.MaxBytes
                || bytes[0] != 0x1f || bytes[1] != 0x8b || bytes[2] != 8 || bytes[3] != 0)
                throw new InvalidDataException("Unsupported or truncated gzip header.");
            int trailer = bytes.Length - trailerLength;
            using var body = new StrictDeflateBody(bytes, headerLength, trailer - headerLength);
            using var deflate = new DeflateStream(body, CompressionMode.Decompress, leaveOpen: true);
            var buffer = new byte[8192];
            uint crc = uint.MaxValue;
            int read;
            while ((read = deflate.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (output.Length + read > SavedItemDebugFiles.MaxBytes)
                    throw new IOException("Decoded snapshot exceeds the debugger limit.");
                for (int i = 0; i < read; i++)
                    crc = (crc >> 8) ^ CrcTable[(crc ^ buffer[i]) & 0xff];
                output.Write(buffer, 0, read);
            }
            if (body.Position != body.Length || ~crc != ReadUInt32(bytes, trailer)
                || (uint)output.Length != ReadUInt32(bytes, trailer + 4))
                throw new InvalidDataException("Invalid gzip trailer, trailing data, or multiple gzip members.");
        }

        internal static void RequireExactFixture(JObject wrapper, Func<string> canonicalPayload)
        {
            // Exact known outer fields plus exact framework serialization of the entire inner
            // document. Unknown/duplicate/coerced fields and alternate encodings are read-only.
            if (wrapper.Count != 4 || !string.Equals((string)wrapper["payload"],
                    canonicalPayload(), StringComparison.Ordinal))
                throw new IOException("Fixture contains unsupported or noncanonical fields. No writes allowed.");
        }

#pragma warning disable 618
        internal static JObject Decode(byte[] bytes)
        {
            using var bounded = new MemoryStream();
            InflateSingleMember(bytes, bounded);
            bounded.Position = 0;
            using (var lengthReader = new BinaryReader(bounded, System.Text.Encoding.UTF8, true))
                if (bounded.Length < 5 || lengthReader.ReadInt32() != bounded.Length)
                    throw new IOException("Unexpected BSON document length.");
            bounded.Position = 0;
            using var reader = new BsonReader(bounded) { MaxDepth = 8 };
            var wrapper = JObject.Load(reader, new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
            if (reader.Read()) throw new IOException("Unexpected trailing snapshot data.");
            if (wrapper["_version"]?.Type != JTokenType.String || (string)wrapper["_version"] != "0.0.0"
                || wrapper["format"]?.Type != JTokenType.Integer
                || wrapper["payload"]?.Type != JTokenType.String
                || wrapper["checksum"]?.Type != JTokenType.String)
                throw new IOException("Unsupported commit envelope or outer data version.");
            return wrapper;
        }

        internal static byte[] Encode(JObject wrapper)
        {
            using var stream = new MemoryStream();
            using (var gzip = new GZipStream(stream, CompressionMode.Compress, true))
            using (var writer = new BsonWriter(gzip))
            {
                wrapper["_version"] = "0.0.0";
                wrapper.WriteTo(writer);
            }
            return stream.ToArray();
        }
#pragma warning restore 618
    }
}
