using System.Buffers.Binary;
using System.Text;

namespace ScreenBridge.SpotifyCheck;

internal static partial class Program
{
    // Minimal, bounded experimental codec, not a replacement for a protobuf
    // library. Field numbers were checked against spotcontrol's schemas at
    // ec66eae39fe5a7b0a51a59aeebb29d2658865446 (connect.proto/player.proto).
    private static class ConnectWire
    {
        internal const int MaximumBytes = 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new(false, true);
        internal readonly record struct Field(int Tag, int Wire, ulong Value, ReadOnlyMemory<byte> Bytes);

        internal sealed class Writer
        {
            private readonly MemoryStream _stream = new();
            internal Writer UInt(int tag, ulong value)
            {
                Varint(_stream, (ulong)tag << 3); Varint(_stream, value); return this;
            }
            internal Writer Text(int tag, string value) => Message(tag, Utf8.GetBytes(value));
            internal Writer Message(int tag, byte[] value)
            {
                Varint(_stream, ((ulong)tag << 3) | 2); Varint(_stream, (ulong)value.Length);
                _stream.Write(value); return this;
            }
            internal Writer Double(int tag, double value)
            {
                Varint(_stream, ((ulong)tag << 3) | 1);
                Span<byte> bytes = stackalloc byte[8]; BinaryPrimitives.WriteDoubleLittleEndian(bytes, value);
                _stream.Write(bytes); return this;
            }
            internal byte[] Build() => _stream.ToArray();
        }

        internal static byte[] ObserverRegistration(string deviceId, string clientId)
        {
            byte[] capabilities = new Writer().UInt(2, 0).UInt(5, 1).UInt(7, 1).UInt(12, 1)
                .UInt(15, 1).UInt(22, 1).UInt(23, 0).Build();
            byte[] info = new Writer().UInt(1, 0).Text(3, "ScreenBridge Connect capability probe")
                .Message(4, capabilities).Text(6, "ScreenBridge/0.8.1-probe").UInt(7, 102)
                .Text(9, "3.2.6").Text(10, deviceId).Text(13, clientId).Build();
            byte[] player = new Writer().Double(9, 1).UInt(12, 0).UInt(13, 0).UInt(14, 0)
                .Message(16, []).Message(18, []).Build();
            byte[] device = new Writer().Message(1, info).Message(2, player).Build();
            return new Writer().Message(2, device).UInt(3, 2).UInt(4, 0).UInt(5, 3)
                .UInt(12, (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Build();
        }

        internal static List<Field> Read(ReadOnlyMemory<byte> memory)
        {
            if (memory.Length > MaximumBytes) throw new InvalidDataException("Connect payload is too large.");
            var fields = new List<Field>();
            ReadOnlySpan<byte> span = memory.Span;
            int offset = 0;
            while (offset < span.Length)
            {
                if (fields.Count >= 8192) throw new InvalidDataException("Too many Connect fields.");
                ulong key = ReadVarint(span, ref offset);
                int wire = (int)(key & 7);
                if (key >> 3 is 0 or > 536870911) throw new InvalidDataException("Invalid Connect field tag.");
                int tag = (int)(key >> 3);
                if (wire == 0) { fields.Add(new(tag, wire, ReadVarint(span, ref offset), default)); continue; }
                ulong size = wire switch { 1 => 8, 2 => ReadVarint(span, ref offset), 5 => 4,
                    _ => throw new InvalidDataException("Unsupported Connect wire type.") };
                if (size > (ulong)(span.Length - offset)) throw new InvalidDataException("Truncated Connect field.");
                fields.Add(new(tag, wire, 0, memory.Slice(offset, (int)size)));
                offset += (int)size;
            }
            return fields;
        }

        internal static ReadOnlyMemory<byte> Bytes(List<Field> fields, int tag) =>
            fields.LastOrDefault(field => field.Tag == tag && field.Wire == 2).Bytes;
        internal static ulong Number(List<Field> fields, int tag) =>
            fields.LastOrDefault(field => field.Tag == tag && field.Wire == 0).Value;
        internal static string Text(List<Field> fields, int tag)
        {
            try { return Utf8.GetString(Bytes(fields, tag).Span); }
            catch (DecoderFallbackException) { throw new InvalidDataException("Invalid Connect UTF-8 field."); }
        }

        internal static ConnectStateSnapshot StateSnapshot(byte[] bytes, string localName)
        {
            List<Field> cluster = Read(bytes);
            string activeId = Text(cluster, 2);
            List<Field> device = [];
            foreach (var field in cluster.Where(field => field.Tag == 4 && field.Wire == 2))
            {
                var entry = Read(field.Bytes);
                if (Text(entry, 1) == activeId) { device = Read(Bytes(entry, 2)); break; }
            }
            var player = Read(Bytes(cluster, 3));
            var restrictions = Read(Bytes(player, 17));
            ConnectQueueEntry? current = Bytes(player, 7).IsEmpty ? null : Track(Bytes(player, 7), -1);
            var next = player.Where(field => field.Tag == 20 && field.Wire == 2)
                .Select((field, index) => Track(field.Bytes, index)).ToArray();
            string name = Text(device, 3), context = Text(player, 2);
            return new(activeId.Length > 0, name, (int)Number(device, 7),
                name.Equals(localName, StringComparison.OrdinalIgnoreCase), context.Length > 0, context,
                Text(player, 24).Length > 0, Number(player, 12) != 0, Number(player, 13) != 0,
                !restrictions.Any(field => field.Tag == 14), !restrictions.Any(field => field.Tag == 31),
                current, player.Count(field => field.Tag == 19 && field.Wire == 2), next.Length,
                next.Count(track => track.Uid.Length > 0), next);
        }

        private static ConnectQueueEntry Track(ReadOnlyMemory<byte> bytes, int index)
        {
            var track = Read(bytes);
            var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Field field in track.Where(field => field.Tag == 3 && field.Wire == 2))
            {
                var entry = Read(field.Bytes);
                metadata[Text(entry, 1)] = Text(entry, 2);
            }
            return new(index, Text(track, 1), Text(track, 2), Text(track, 6),
                metadata.GetValueOrDefault("title", ""), metadata.GetValueOrDefault("artist_name", ""),
                !track.Any(field => field.Tag == 9));
        }

        private static ulong ReadVarint(ReadOnlySpan<byte> bytes, ref int offset)
        {
            ulong value = 0;
            for (int shift = 0; shift < 70; shift += 7)
            {
                if (offset >= bytes.Length) throw new InvalidDataException("Truncated Connect varint.");
                byte item = bytes[offset++];
                if (shift == 63 && item > 1) throw new InvalidDataException("Connect varint overflow.");
                value |= (ulong)(item & 127) << shift;
                if ((item & 128) == 0) return value;
            }
            throw new InvalidDataException("Invalid Connect varint.");
        }

        private static void Varint(Stream stream, ulong value)
        {
            while (value >= 128) { stream.WriteByte((byte)((value & 127) | 128)); value >>= 7; }
            stream.WriteByte((byte)value);
        }
    }
}
