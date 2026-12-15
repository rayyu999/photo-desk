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
    const int MaxHeaderBytes = 1024 * 1024;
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
    const ushort TagPhotometric = 0x0106;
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
    const ushort TagGpsIfd = 0x8825;
    const ushort TagDateTimeOriginal = 0x9003;
    const ushort TagDateTimeDigitized = 0x9004;
    const ushort TagLensModel = 0xA434;

    public static RawJpeg? Find(Stream input) => FindAll(input).FirstOrDefault();

    public static IReadOnlyList<RawJpeg> FindAll(Stream input)
    {
        if (input is null || !input.CanRead || !input.CanSeek) return [];

        long origin;
        try { origin = input.Position; }
        catch (Exception ex) when (IsStreamFailure(ex)) { return []; }

        try
        {
            long length = input.Length;
            if (length < 8) return [];
            return new Parser(input, length).Read();
        }
        catch (Exception ex) when (IsStreamFailure(ex))
        {
            return [];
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
        public GeoPoint? Location;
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

        public IReadOnlyList<RawJpeg> Read()
        {
            Span<byte> header = stackalloc byte[8];
            if (!reader.Read(0, header)) return [];
            if (header[0] == (byte)'I' && header[1] == (byte)'I') little = true;
            else if (header[0] == (byte)'M' && header[1] == (byte)'M') little = false;
            else return [];

            // 42 is classic TIFF; 0x4F52/0x5352 are Olympus ORF ("OR"/"SR"),
            // and 0x0055 is Panasonic RW2 ("IIU\0"). All keep TIFF directory
            // offsets relative to the start of the file.
            ushort magic = ReadU16(header, 2, little);
            if (magic is not (42 or 0x4F52 or 0x5352 or 0x0055)) return [];

            long first = ReadU32(header, 4, little);
            if (first < 8 || first > length - 6) return [];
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
            if (item.Offset == ifd0 && map.TryGetValue(TagGpsIfd, out var gps) &&
                TryScalar(gps, out long gpsOffset) && TryReadIfd(gpsOffset, out var gpsEntries, out _))
                meta.Location = ReadGps(gpsEntries);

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
                // A DNG sensor strip can itself be a baseline JPEG. Neither
                // CFA nor LinearRaw samples are a displayable photo.
                bool sensor = map.TryGetValue(TagPhotometric, out var photo) &&
                              TryScalar(photo, out long encoding) && encoding is 32803 or 34892;
                if (!sensor && map.TryGetValue(TagCompression, out var compression) &&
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

        GeoPoint? ReadGps(List<Entry> entries)
        {
            var map = new Dictionary<ushort, Entry>();
            foreach (var e in entries) map.TryAdd(e.Tag, e);
            ulong[]? Dms(ushort tag)
            {
                Span<byte> bytes = stackalloc byte[24];
                if (!map.TryGetValue(tag, out var e) || e.Type != 5 || e.Count != 3 ||
                    !reader.Read(e.Value, bytes)) return null;
                var result = new ulong[3];
                for (int i = 0; i < 3; i++)
                    result[i] = ReadU32(bytes, 8 * i, little) | ((ulong)ReadU32(bytes, 8 * i + 4, little) << 32);
                return result;
            }
            return GeoPoint.FromExif(ReadText(map, 1), Dms(2), ReadText(map, 3), Dms(4));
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

        IReadOnlyList<RawJpeg> Select()
        {
            var valid = new List<(Candidate Image, long Area)>();
            foreach (var candidate in candidates)
            {
                if (!TryReadJpeg(reader, candidate, out long area) || area > MaxPixels) continue;
                valid.Add((candidate, area));
            }
            if (valid.Count == 0) return [];

            string? date = FormatDate(meta.DateOriginal) ?? FormatDate(meta.DateDigitized) ??
                           FormatDate(meta.DateGeneric);
            return valid.OrderByDescending(x => x.Area)
                .ThenByDescending(x => x.Image.DeclaredArea)
                .ThenByDescending(x => x.Image.Length)
                .Select(x => new RawJpeg(x.Image.Offset, x.Image.Length,
                    meta.Ifd0Orientation != 0 ? meta.Ifd0Orientation :
                    x.Image.Orientation != 0 ? x.Image.Orientation : meta.FirstOrientation,
                    meta.Model ?? meta.Make, meta.Lens, date, meta.Location))
                .ToArray();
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
    static bool TryReadJpeg(BlockReader reader, Candidate image, out long area)
    {
        area = 0;
        int limit = Math.Min(MaxHeaderBytes, image.Length);
        Span<byte> field = stackalloc byte[6];
        if (!reader.Read(image.Offset, field[..2]) || field[0] != 0xff || field[1] != 0xd8) return false;

        // Jump over large APP/EXIF segments without reading their payloads.
        // Even a malicious marker sequence is bounded by bytes and iterations.
        int i = 2;
        for (int n = 0; n < 256 && i + 2 <= limit; n++)
        {
            if (!reader.Read(image.Offset + i, field[..2]) || field[0] != 0xff) return false;
            byte marker = field[1];
            if (marker == 0xff) { i++; continue; }
            i += 2;
            if (marker is 0x00 or 0xd8 or 0xd9 or 0xda) return false;
            if (marker == 0x01 || marker is >= 0xd0 and <= 0xd7) continue;
            if (i + 2 > limit || !reader.Read(image.Offset + i, field[..2])) return false;
            int segment = BinaryPrimitives.ReadUInt16BigEndian(field);
            if (segment < 2 || segment > limit - i) return false;
            if (marker is 0xc0 or 0xc1 or 0xc2 or 0xc9 or 0xca)
            {
                if (segment < 8 || !reader.Read(image.Offset + i + 2, field)) return false;
                int height = BinaryPrimitives.ReadUInt16BigEndian(field[1..]);
                int width = BinaryPrimitives.ReadUInt16BigEndian(field[3..]);
                int components = field[5];
                if (field[0] != 8 || width == 0 || height == 0 || components is < 1 or > 4 ||
                    segment != 8 + 3 * components) return false;
                area = (long)width * height;
                return true;
            }
            if (marker is 0xc3 or 0xc5 or 0xc6 or 0xc7 or 0xcb or 0xcd or 0xce or 0xcf) return false;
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
