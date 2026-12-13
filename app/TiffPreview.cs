using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;

namespace PhotoDesk;

// Locates the camera-embedded JPEG in TIFF-based RAW containers (NEF/NRW,
// ARW, CR2, DNG, PEF, ORF, RW2). Only directories and a bounded JPEG header
// are read, so the raw sensor data is never copied or scanned.
internal static class TiffPreview
{
    // A single network request should fetch a whole directory block. Values
    // and preview headers are served from this cache rather than per field.
    const int BlockSize = 64 * 1024;
    const int ProbeBytes = 64 * 1024;
    const int MaxIfds = 64;
    const int MaxDepth = 4;
    const int MaxIfdEntries = 4096;
    const int MaxSubIfds = 32;
    const int MaxCandidates = 128;
    const int MaxTextBytes = 512;
    const int MaxPreviewBytes = 64 * 1024 * 1024;
    const long MaxPixels = 150_000_000;

    const ushort TagImageWidth = 0x0100;
    const ushort TagImageLength = 0x0101;
    const ushort TagCompression = 0x0103;
    const ushort TagMake = 0x010F;
    const ushort TagModel = 0x0110;
    const ushort TagOrientation = 0x0112;
    const ushort TagStripOffsets = 0x0111;
    const ushort TagStripByteCounts = 0x0117;
    const ushort TagDateTime = 0x0132;
    const ushort TagSubIfds = 0x014A;
    const ushort TagJpegFromRaw = 0x002E;   // Panasonic RW2
    const ushort TagJpegFromRaw2 = 0x0127;  // Panasonic RW2
    const ushort TagJpegOffset = 0x0201;
    const ushort TagJpegLength = 0x0202;
    const ushort TagExifIfd = 0x8769;
    const ushort TagDateTimeOriginal = 0x9003;
    const ushort TagDateTimeDigitized = 0x9004;
    const ushort TagLensModel = 0xA434;

    public static RawJpeg? Find(Stream input)
    {
        if (input is null || !input.CanRead || !input.CanSeek) return null;

        long origin;
        try { origin = input.Position; }
        catch (Exception ex) when (IsStreamFailure(ex)) { return null; }

        try
        {
            long length = input.Length;
            if (length < 8) return null;
            return new Parser(input, length).Read();
        }
        catch (Exception ex) when (IsStreamFailure(ex))
        {
            return null;
        }
        finally
        {
            // Finding a preview must not disturb the caller's cursor or close
            // the stream; upstream needs it to read the returned slice.
            try { input.Position = origin; }
            catch (Exception ex) when (IsStreamFailure(ex)) { }
        }
    }

    static bool IsStreamFailure(Exception ex) =>
        ex is IOException or NotSupportedException or ObjectDisposedException or ArgumentException;

    // Aligned block cache. Each Fill is at most one block and never requests
    // bytes past the reported stream length, so constrained SMB readers only
    // see a handful of larger requests.
    sealed class BlockReader(Stream input, long length)
    {
        readonly byte[] buffer = new byte[BlockSize];
        long start = -1;
        int available;

        public bool Read(long offset, Span<byte> target)
        {
            if (offset < 0 || offset > length || target.Length > length - offset) return false;
            int written = 0;
            while (written < target.Length)
            {
                long at = offset + written;
                long aligned = at - at % BlockSize;
                if (aligned != start && !Fill(aligned)) return false;
                int within = checked((int)(at - aligned));
                int take = Math.Min(available - within, target.Length - written);
                if (take <= 0) return false;
                buffer.AsSpan(within, take).CopyTo(target[written..]);
                written += take;
            }
            return true;
        }

        bool Fill(long aligned)
        {
            long remaining = length - aligned;
            if (remaining <= 0) return false;
            int want = (int)Math.Min(buffer.Length, remaining);
            int total = 0;
            input.Position = aligned;
            while (total < want)
            {
                int count = input.Read(buffer.AsSpan(total, want - total));
                if (count <= 0) break;
                total += count;
            }
            start = aligned;
            available = total;
            return total > 0;
        }
    }

    readonly record struct IfdRef(long Offset, int Depth, bool Exif);

    // DeclaredArea is the directory's ImageWidth x ImageLength hint. It only
    // breaks ties between equally large payloads, keeping the real JPEG SOF
    // dimensions authoritative.
    readonly record struct Candidate(long Offset, int Length, long DeclaredArea, int Orientation);

    readonly struct Entry(ushort tag, ushort type, uint count, uint value, uint raw)
    {
        public readonly ushort Tag = tag;
        public readonly ushort Type = type;
        public readonly uint Count = count;
        public readonly uint Value = value; // decoded in the file's byte order
        public readonly uint Raw = raw;     // file-order bytes, byte 0 in the low bits
    }

    sealed class Metadata
    {
        public int Ifd0Orientation;
        public int FirstOrientation;
        public string? Make;
        public string? Model;
        public string? Lens;
        public string? DateOriginal;
        public string? DateDigitized;
        public string? DateGeneric;
    }

    sealed class Parser
    {
        readonly BlockReader reader;
        readonly long length;
        readonly Metadata meta = new();
        readonly Queue<IfdRef> pending = new();
        readonly HashSet<long> visited = [];
        readonly HashSet<(long Offset, long Length)> seenCandidates = [];
        readonly List<Candidate> candidates = [];
        bool little;
        long ifd0;

        public Parser(Stream input, long length)
        {
            this.length = length;
            reader = new BlockReader(input, length);
        }

        public RawJpeg? Read()
        {
            Span<byte> header = stackalloc byte[8];
            if (!reader.Read(0, header)) return null;
            if (header[0] == (byte)'I' && header[1] == (byte)'I') little = true;
            else if (header[0] == (byte)'M' && header[1] == (byte)'M') little = false;
            else return null;

            // 42 is classic TIFF; 0x4F52/0x5352 are Olympus ORF ("OR"/"SR"),
            // and 0x0055 is Panasonic RW2 ("IIU\0"). All keep TIFF directory
            // offsets relative to the start of the file.
            ushort magic = ReadU16(header, 2, little);
            if (magic is not (42 or 0x4F52 or 0x5352 or 0x0055)) return null;

            long first = ReadU32(header, 4, little);
            if (first < 8 || first > length - 6) return null;
            ifd0 = first;

            pending.Enqueue(new(first, 0, false));
            while (pending.Count > 0 && visited.Count < MaxIfds)
            {
                var item = pending.Dequeue();
                if (!visited.Add(item.Offset)) continue;
                if (!TryReadIfd(item.Offset, out var entries, out long next)) continue;
                Process(item, entries, next);
            }
            return Select();
        }

        bool TryReadIfd(long offset, out List<Entry> entries, out long next)
        {
            entries = [];
            next = 0;
            if (offset < 8 || offset > length - 6) return false;

            Span<byte> prefix = stackalloc byte[2];
            if (!reader.Read(offset, prefix)) return false;
            int count = ReadU16(prefix, 0, little);
            if (count > MaxIfdEntries) return false;

            int size = checked(2 + 12 * count + 4);
            if (size > length - offset) return false;
            var buffer = new byte[size];
            if (!reader.Read(offset, buffer)) return false;

            entries.Capacity = count;
            for (int i = 0; i < count; i++)
            {
                int at = 2 + i * 12;
                entries.Add(new Entry(
                    ReadU16(buffer, at, little),
                    ReadU16(buffer, at + 2, little),
                    ReadU32(buffer, at + 4, little),
                    ReadU32(buffer, at + 8, little),
                    BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at + 8, 4))));
            }
            next = ReadU32(buffer, 2 + 12 * count, little);
            return true;
        }

        void Process(IfdRef item, List<Entry> list, long next)
        {
            var map = new Dictionary<ushort, Entry>(list.Count);
            foreach (var entry in list) map.TryAdd(entry.Tag, entry);

            int orientation = 0;
            if (map.TryGetValue(TagOrientation, out var orientationEntry) &&
                TryScalar(orientationEntry, out long orientationValue) && orientationValue is >= 1 and <= 8)
                orientation = (int)orientationValue;
            if (item.Offset == ifd0 && orientation != 0) meta.Ifd0Orientation = orientation;
            if (meta.FirstOrientation == 0 && orientation != 0) meta.FirstOrientation = orientation;

            meta.Make ??= ReadText(map, TagMake);
            meta.Model ??= ReadText(map, TagModel);
            meta.Lens ??= ReadText(map, TagLensModel);
            meta.DateOriginal ??= ReadText(map, TagDateTimeOriginal);
            meta.DateDigitized ??= ReadText(map, TagDateTimeDigitized);
            meta.DateGeneric ??= ReadText(map, TagDateTime);

            if (!item.Exif)
            {
                long declared = DeclaredArea(map);
                if (map.TryGetValue(TagJpegFromRaw, out var raw)) AddRawJpeg(raw, declared, orientation);
                if (map.TryGetValue(TagJpegFromRaw2, out var raw2)) AddRawJpeg(raw2, declared, orientation);

                if (map.TryGetValue(TagJpegOffset, out var jpegOffset) &&
                    map.TryGetValue(TagJpegLength, out var jpegLength) &&
                    TryScalar(jpegOffset, out long offset) &&
                    TryScalar(jpegLength, out long size))
                    AddCandidate(offset, size, declared, orientation);

                // Old-style (6) and new-style (7) JPEG strips. Only a single
                // strip is a complete JPEG; multi-strip data cannot be sliced.
                if (map.TryGetValue(TagCompression, out var compression) &&
                    TryScalar(compression, out long kind) && kind is 6 or 7 &&
                    map.TryGetValue(TagStripOffsets, out var strips) && strips.Count == 1 &&
                    map.TryGetValue(TagStripByteCounts, out var counts) && counts.Count == 1 &&
                    TryScalar(strips, out long stripOffset) &&
                    TryScalar(counts, out long stripLength))
                    AddCandidate(stripOffset, stripLength, declared, orientation);
            }

            if (!item.Exif && item.Depth < MaxDepth &&
                map.TryGetValue(TagExifIfd, out var exif) &&
                TryScalar(exif, out long exifOffset) && exifOffset > 0)
                pending.Enqueue(new(exifOffset, item.Depth + 1, true));

            if (!item.Exif && item.Depth < MaxDepth &&
                map.TryGetValue(TagSubIfds, out var subIfds) &&
                TryValues(subIfds, MaxSubIfds, out var offsets))
                foreach (long offset in offsets)
                    if (offset > 0) pending.Enqueue(new(offset, item.Depth + 1, false));

            if (next > 0) pending.Enqueue(new(next, item.Depth, item.Exif));
        }

        // Panasonic stores the JPEG byte length in Count and the file offset
        // in the four-byte value field. The placeholder strip tags in these
        // files are invalid, so this is their only standard location.
        void AddRawJpeg(Entry entry, long declared, int orientation)
        {
            if (entry.Type is not (1 or 2 or 7)) return;
            if (entry.Count <= 4 || entry.Count > MaxPreviewBytes) return;
            AddCandidate(entry.Value, entry.Count, declared, orientation);
        }

        void AddCandidate(long offset, long size, long declared, int orientation)
        {
            if (offset < 8 || size < 4 || size > MaxPreviewBytes) return;
            if (offset >= length || size > length - offset) return;
            if (candidates.Count >= MaxCandidates) return;
            if (!seenCandidates.Add((offset, size))) return;
            candidates.Add(new(offset, (int)size, declared, orientation));
        }

        RawJpeg? Select()
        {
            if (candidates.Count == 0) return null;

            byte[] probe = ArrayPool<byte>.Shared.Rent(ProbeBytes);
            try
            {
                Candidate? best = null;
                long bestArea = 0, bestDeclared = 0;
                int bestLength = 0;

                foreach (var candidate in candidates)
                {
                    int want = Math.Min(candidate.Length, ProbeBytes);
                    if (!reader.Read(candidate.Offset, probe.AsSpan(0, want))) continue;
                    if (!TryReadJpeg(probe.AsSpan(0, want), out int width, out int height)) continue;

                    long area = (long)width * height;
                    if (area <= 0 || area > MaxPixels) continue;
                    bool better = best is null ||
                                  area > bestArea ||
                                  (area == bestArea && candidate.DeclaredArea > bestDeclared) ||
                                  (area == bestArea && candidate.DeclaredArea == bestDeclared &&
                                   candidate.Length > bestLength);
                    if (!better) continue;

                    best = candidate;
                    bestArea = area;
                    bestDeclared = candidate.DeclaredArea;
                    bestLength = candidate.Length;
                }

                if (best is null) return null;
                var chosen = best.Value;
                int orientation = meta.Ifd0Orientation != 0 ? meta.Ifd0Orientation
                    : chosen.Orientation != 0 ? chosen.Orientation
                    : meta.FirstOrientation;
                string? date = FormatDate(meta.DateOriginal) ?? FormatDate(meta.DateDigitized) ??
                               FormatDate(meta.DateGeneric);
                return new RawJpeg(chosen.Offset, chosen.Length, orientation,
                                   meta.Model ?? meta.Make, meta.Lens, date);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(probe);
            }
        }

        long DeclaredArea(Dictionary<ushort, Entry> map)
        {
            if (!map.TryGetValue(TagImageWidth, out var widthEntry) ||
                !TryScalar(widthEntry, out long width) || width <= 0 || width > int.MaxValue) return 0;
            if (!map.TryGetValue(TagImageLength, out var heightEntry) ||
                !TryScalar(heightEntry, out long height) || height <= 0 || height > int.MaxValue) return 0;
            long area = width * height;
            return area > 0 && area <= MaxPixels ? area : 0;
        }

        bool TryScalar(Entry entry, out long value)
        {
            value = 0;
            int size = TypeSize(entry.Type);
            if (size is not (1 or 2 or 4) || entry.Count != 1) return false;
            value = size switch
            {
                // The four-byte field is left-justified in file order.
                1 => little ? (byte)(entry.Value & 0xFF) : (byte)(entry.Value >> 24),
                2 => little ? (ushort)(entry.Value & 0xFFFF) : (ushort)(entry.Value >> 16),
                _ => entry.Value
            };
            return true;
        }

        bool TryValues(Entry entry, int maxCount, out List<long> values)
        {
            values = [];
            int size = TypeSize(entry.Type);
            if (size is not (1 or 2 or 4) || entry.Count == 0 || entry.Count > maxCount) return false;

            int count = (int)entry.Count;
            int total = checked(size * count);
            byte[]? allocated = null;
            ReadOnlySpan<byte> source;
            if (total <= 4)
            {
                var inline = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(inline, entry.Raw);
                source = inline;
            }
            else
            {
                if (entry.Value >= length || total > length - entry.Value) return false;
                allocated = new byte[total];
                if (!reader.Read(entry.Value, allocated)) return false;
                source = allocated;
            }

            for (int i = 0; i < count; i++)
            {
                int at = i * size;
                values.Add(size switch
                {
                    1 => source[at],
                    2 => ReadU16(source, at, little),
                    _ => ReadU32(source, at, little)
                });
            }
            return true;
        }

        string? ReadText(Dictionary<ushort, Entry> map, ushort tag)
        {
            if (!map.TryGetValue(tag, out var entry)) return null;
            if (entry.Type is not (1 or 2 or 7)) return null;

            int count = (int)Math.Min((long)entry.Count, MaxTextBytes);
            if (count == 0) return null;

            ReadOnlySpan<byte> bytes;
            byte[]? allocated = null;
            if (entry.Count <= 4)
            {
                var inline = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(inline, entry.Raw);
                bytes = inline.AsSpan(0, count);
            }
            else
            {
                if (entry.Value >= length || entry.Count > length - entry.Value) return null;
                allocated = new byte[count];
                if (!reader.Read(entry.Value, allocated)) return null;
                bytes = allocated;
            }

            int end = bytes.IndexOf((byte)0);
            if (end < 0) end = bytes.Length;
            return Clean(Encoding.UTF8.GetString(bytes[..end]));
        }
    }

    static int TypeSize(ushort type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 or 13 => 4,
        5 or 10 or 12 => 8,
        _ => 0
    };

    static ushort ReadU16(ReadOnlySpan<byte> data, int offset, bool little) =>
        little ? BinaryPrimitives.ReadUInt16LittleEndian(data[offset..])
               : BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

    static uint ReadU32(ReadOnlySpan<byte> data, int offset, bool little) =>
        little ? BinaryPrimitives.ReadUInt32LittleEndian(data[offset..])
               : BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

    // Accepts only the JPEG coding processes that produce a normal preview.
    // SOF3/5/6/7/11/13/14/15 are lossless or differential (CR2/NEF sensor
    // data), so they must never be offered as a preview.
    static bool TryReadJpeg(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = height = 0;
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return false;

        int i = 2;
        while (i + 1 < data.Length)
        {
            if (data[i] != 0xFF) return false;
            while (i < data.Length && data[i] == 0xFF) i++;
            if (i >= data.Length) return false;
            byte marker = data[i++];
            if (marker == 0x00) return false;
            if (marker == 0xD8) continue;
            if (marker is 0xD9 or 0xDA) return false;
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7) continue;

            if (i + 2 > data.Length) return false;
            int segment = data[i] << 8 | data[i + 1];
            if (segment < 2 || segment > data.Length - i) return false;

            if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC9 or 0xCA)
            {
                if (segment < 8) return false;
                int precision = data[i + 2];
                int h = data[i + 3] << 8 | data[i + 4];
                int w = data[i + 5] << 8 | data[i + 6];
                int components = data[i + 7];
                if (precision != 8 || w <= 0 || h <= 0 || components is < 1 or > 4) return false;
                width = w;
                height = h;
                return true;
            }
            i += segment;
        }
        return false;
    }

    static string? Clean(string text)
    {
        var builder = new StringBuilder(Math.Min(text.Length, 128));
        foreach (char value in text)
        {
            if (value < 0x20 || value == 0x7F || value == '�') continue;
            if (builder.Length == 128) break;
            builder.Append(value);
        }
        string result = builder.ToString().Trim();
        return result.Length == 0 ? null : result;
    }

    static string? FormatDate(string? raw)
    {
        if (raw is null) return null;
        // Exif values are usually fixed-width; truncating tolerates a trailing
        // timezone or sub-second field without depending on its format.
        string text = raw.Length > 19 ? raw[..19] : raw;
        string[] formats =
        [
            "yyyy:MM:dd HH:mm:ss", "yyyy:MM:dd HH:mm",
            "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm"
        ];
        if (!DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture,
                                    DateTimeStyles.AllowWhiteSpaces, out var value)) return null;
        if (value.Year is < 1900 or > 2200) return null;
        return value.ToString("yyyy.MM.dd HH:mm:ss", CultureInfo.InvariantCulture);
    }
}
