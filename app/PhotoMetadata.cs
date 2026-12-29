using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace PhotoDesk;

internal readonly record struct XmpGear(bool HasCamera, string? Camera, bool HasLens, string? Lens,
                                          bool HasFilm = false, string? Film = null,
                                          bool HasRating = false, int Rating = 0,
                                          bool HasTags = false, string[]? Tags = null,
                                          bool HasRoll = false, string? Roll = null);

internal sealed record FileWriteSummary(int Exif, int Xmp, int Skipped = 0, string? SkippedReason = null);

internal static class PhotoMetadata
{
    const int MaxXmpBytes = 2 * 1024 * 1024;
    static readonly XNamespace NsX = "adobe:ns:meta/";
    static readonly XNamespace NsRdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    static readonly XNamespace NsTiff = "http://ns.adobe.com/tiff/1.0/";
    static readonly XNamespace NsExifEx = "http://cipa.jp/exif/1.0/";
    static readonly XNamespace NsAux = "http://ns.adobe.com/exif/1.0/aux/";
    static readonly XNamespace NsDc = "http://purl.org/dc/elements/1.1/";
    static readonly XNamespace NsXmp = "http://ns.adobe.com/xap/1.0/";
    static readonly XNamespace NsPhotoDesk = "https://photodesk.app/ns/1.0/";
    const string FilmKeywordPrefix = "Film:";
    const string RollKeywordPrefix = "Roll:";
    static readonly byte[] ExifPrefix = "Exif\0\0"u8.ToArray();
    static readonly byte[] XmpPrefix = "http://ns.adobe.com/xap/1.0/\0"u8.ToArray();

    public static bool IsJpegPath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg";

    public static string? CleanMeta(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Replace('\0', ' ').Trim();
        while (text.Contains("  ", StringComparison.Ordinal)) text = text.Replace("  ", " ", StringComparison.Ordinal);
        if (text.Length == 0 || text.Trim('-').Length == 0 ||
            text.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("n/a", StringComparison.OrdinalIgnoreCase)) return null;
        return text;
    }

    static string? CombineLens(string? make, string? model)
    {
        if (model == null) return null;
        if (make == null || model.Contains(make, StringComparison.OrdinalIgnoreCase)) return model;
        foreach (var prefix in new[] { "FE ", "E ", "XF", "XC", "GF", "RF", "EF", "NIKKOR", "LUMIX", "LEICA", "iPhone", "Pixel", "ZEISS", "SIGMA", "TAMRON", "VILTROX" })
            if (model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return model;
        return make + " " + model;
    }

    public static string? InferCameraMake(string? camera)
    {
        var raw = camera?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        var u = raw.ToUpperInvariant();
        if (u.StartsWith("FUJIFILM") || u.StartsWith("FUJI ") || u.StartsWith("X-T") || u.StartsWith("X-PRO") ||
            u.StartsWith("X-E") || u.StartsWith("X-H") || u.StartsWith("X-S") || u.StartsWith("X-M") ||
            u.StartsWith("X100") || u.StartsWith("GFX")) return "FUJIFILM";
        if (u.StartsWith("SONY") || u.StartsWith("ILCE-") || u.StartsWith("ILME-") || u.StartsWith("DSC-")) return "SONY";
        if (u.StartsWith("CANON") || u.StartsWith("EOS ") || u.StartsWith("AUTOBOY") || u.StartsWith("SURE SHOT") || u.StartsWith("PRIMA ")) return "Canon";
        if (u.StartsWith("NIKON")) return "NIKON CORPORATION";
        if (u.StartsWith("LEICA")) return "LEICA CAMERA AG";
        if (u.StartsWith("RICOH") || u.StartsWith("GR III") || u.StartsWith("GR II") || u == "GR") return "RICOH IMAGING COMPANY, LTD.";
        if (u.StartsWith("HASSELBLAD")) return "Hasselblad";
        if (u.StartsWith("ROLLEI")) return "Rollei";
        if (u.StartsWith("KONICA")) return "Konica";
        if (u.StartsWith("MINOLTA")) return "Minolta";
        if (u.StartsWith("CONTAX")) return "Contax";
        if (u.StartsWith("OLYMPUS") || u.StartsWith("OM-")) return "OLYMPUS CORPORATION";
        if (u.StartsWith("PENTAX")) return "PENTAX";
        if (u.StartsWith("MAMIYA")) return "Mamiya";
        if (u.StartsWith("IPHONE") || u.StartsWith("IPAD")) return "Apple";
        if (u.StartsWith("PIXEL")) return "Google";
        if (u.StartsWith("OPPO") || u.StartsWith("PLP1") || u.StartsWith("PKH1") || u.StartsWith("PHN1") ||
            u.StartsWith("PKU1") || u.StartsWith("PKC1") || u.StartsWith("PKB1") || u.StartsWith("PHY1")) return "OPPO";
        if (u.StartsWith("LUMIX") || u.StartsWith("DC-") || u.StartsWith("DMC-") || u.StartsWith("PANASONIC")) return "Panasonic";
        if (u.StartsWith("SIGMA")) return "SIGMA";
        return null;
    }

    static ushort ReadU16(ReadOnlySpan<byte> d, int o, bool le) =>
        le ? (ushort)(d[o] | (d[o + 1] << 8)) : (ushort)((d[o] << 8) | d[o + 1]);

    static uint ReadU32(ReadOnlySpan<byte> d, int o, bool le) =>
        le ? (uint)(d[o] | (d[o + 1] << 8) | (d[o + 2] << 16) | (d[o + 3] << 24))
           : (uint)((d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3]);

    static void PutU32(List<byte> d, int o, uint v, bool le)
    {
        if (le)
        {
            d[o] = (byte)(v & 0xFF);
            d[o + 1] = (byte)((v >> 8) & 0xFF);
            d[o + 2] = (byte)((v >> 16) & 0xFF);
            d[o + 3] = (byte)((v >> 24) & 0xFF);
        }
        else
        {
            d[o] = (byte)((v >> 24) & 0xFF);
            d[o + 1] = (byte)((v >> 16) & 0xFF);
            d[o + 2] = (byte)((v >> 8) & 0xFF);
            d[o + 3] = (byte)(v & 0xFF);
        }
    }

    static void AppendU16(List<byte> d, ushort v, bool le)
    {
        if (le) { d.Add((byte)(v & 0xFF)); d.Add((byte)((v >> 8) & 0xFF)); }
        else { d.Add((byte)((v >> 8) & 0xFF)); d.Add((byte)(v & 0xFF)); }
    }

    static void AppendU32(List<byte> d, uint v, bool le)
    {
        if (le) { d.Add((byte)(v & 0xFF)); d.Add((byte)((v >> 8) & 0xFF)); d.Add((byte)((v >> 16) & 0xFF)); d.Add((byte)((v >> 24) & 0xFF)); }
        else { d.Add((byte)((v >> 24) & 0xFF)); d.Add((byte)((v >> 16) & 0xFF)); d.Add((byte)((v >> 8) & 0xFF)); d.Add((byte)(v & 0xFF)); }
    }

    static bool StartsWith(ReadOnlySpan<byte> data, ReadOnlySpan<byte> prefix) =>
        data.Length >= prefix.Length && data[..prefix.Length].SequenceEqual(prefix);

    sealed class IfdEntry
    {
        public ushort Tag;
        public ushort Type;
        public uint Count;
        public byte B0, B1, B2, B3;
        public byte[]? NewAscii;
    }

    static (List<IfdEntry> Entries, uint NextOffset) ReadIfd(ReadOnlySpan<byte> tiff, int offset, bool le)
    {
        if (offset < 8 || offset + 2 > tiff.Length) throw new InvalidDataException("EXIF 结构无效");
        int count = ReadU16(tiff, offset, le);
        if (count > 512 || offset + 2 + count * 12 + 4 > tiff.Length) throw new InvalidDataException("EXIF 目录项越界");
        var entries = new List<IfdEntry>(count);
        for (int i = 0; i < count; i++)
        {
            int p = offset + 2 + i * 12;
            entries.Add(new IfdEntry
            {
                Tag = ReadU16(tiff, p, le),
                Type = ReadU16(tiff, p + 2, le),
                Count = ReadU32(tiff, p + 4, le),
                B0 = tiff[p + 8], B1 = tiff[p + 9], B2 = tiff[p + 10], B3 = tiff[p + 11]
            });
        }
        uint next = ReadU32(tiff, offset + 2 + count * 12, le);
        return (entries, next);
    }

    static IfdEntry AsciiEntry(ushort tag, string text)
    {
        var utf8 = Encoding.UTF8.GetBytes(text);
        var bytes = new byte[utf8.Length + 1];
        Buffer.BlockCopy(utf8, 0, bytes, 0, utf8.Length);
        return new IfdEntry { Tag = tag, Type = 2, Count = (uint)bytes.Length, NewAscii = bytes };
    }

    static IfdEntry LongEntry(ushort tag, uint value, bool le)
    {
        var tmp = new List<byte>(4);
        AppendU32(tmp, value, le);
        return new IfdEntry { Tag = tag, Type = 4, Count = 1, B0 = tmp[0], B1 = tmp[1], B2 = tmp[2], B3 = tmp[3] };
    }

    static void SetEntry(List<IfdEntry> entries, IfdEntry entry)
    {
        entries.RemoveAll(e => e.Tag == entry.Tag);
        entries.Add(entry);
    }

    static string? ReadAsciiValue(ReadOnlySpan<byte> tiff, IfdEntry entry, bool le)
    {
        if (entry.Type != 2 || entry.Count == 0 || entry.Count > 4096) return null;
        int n = (int)entry.Count;
        byte[] inline = [entry.B0, entry.B1, entry.B2, entry.B3];
        ReadOnlySpan<byte> slice;
        if (n <= 4) slice = inline.AsSpan(0, n);
        else
        {
            int off = (int)ReadU32(inline, 0, le);
            if (off < 8 || off + n > tiff.Length) return null;
            slice = tiff.Slice(off, n);
        }
        int nul = slice.IndexOf((byte)0);
        if (nul >= 0) slice = slice[..nul];
        return CleanMeta(Encoding.UTF8.GetString(slice));
    }

    static void MaterializeEntries(List<IfdEntry> entries, List<byte> tiff, bool le)
    {
        entries.Sort((a, b) => a.Tag.CompareTo(b.Tag));
        foreach (var e in entries)
        {
            if (e.NewAscii == null) continue;
            var bytes = e.NewAscii;
            if (bytes.Length <= 4)
            {
                e.B0 = bytes.Length > 0 ? bytes[0] : (byte)0;
                e.B1 = bytes.Length > 1 ? bytes[1] : (byte)0;
                e.B2 = bytes.Length > 2 ? bytes[2] : (byte)0;
                e.B3 = bytes.Length > 3 ? bytes[3] : (byte)0;
            }
            else
            {
                if ((tiff.Count & 1) == 1) tiff.Add(0);
                uint off = (uint)tiff.Count;
                tiff.AddRange(bytes);
                if ((tiff.Count & 1) == 1) tiff.Add(0);
                var tmp = new List<byte>(4);
                AppendU32(tmp, off, le);
                e.B0 = tmp[0]; e.B1 = tmp[1]; e.B2 = tmp[2]; e.B3 = tmp[3];
            }
            e.NewAscii = null;
        }
    }

    static uint WriteIfd(List<IfdEntry> entries, uint nextOffset, List<byte> tiff, int reuseOffset, int reuseCapacity, bool le)
    {
        var table = new List<byte>(2 + entries.Count * 12 + 4);
        AppendU16(table, (ushort)entries.Count, le);
        foreach (var e in entries)
        {
            AppendU16(table, e.Tag, le);
            AppendU16(table, e.Type, le);
            AppendU32(table, e.Count, le);
            table.Add(e.B0); table.Add(e.B1); table.Add(e.B2); table.Add(e.B3);
        }
        AppendU32(table, nextOffset, le);
        if (reuseOffset >= 8 && entries.Count <= reuseCapacity)
        {
            for (int i = 0; i < table.Count; i++) tiff[reuseOffset + i] = table[i];
            return (uint)reuseOffset;
        }
        if ((tiff.Count & 1) == 1) tiff.Add(0);
        uint off = (uint)tiff.Count;
        tiff.AddRange(table);
        return off;
    }

    static byte[] PatchTiff(byte[]? original, bool hasCamera, string? camera, bool hasLens, string? lens)
    {
        List<byte> tiff;
        bool le;
        int ifd0Offset;
        List<IfdEntry> ifd0Entries;
        uint ifd0Next;
        int ifd0OldCount;

        if (original is { Length: >= 8 })
        {
            if (original[0] == 0x49 && original[1] == 0x49) le = true;
            else if (original[0] == 0x4D && original[1] == 0x4D) le = false;
            else throw new InvalidDataException("不支持的 EXIF 字节序");
            if (ReadU16(original, 2, le) != 42) throw new InvalidDataException("EXIF 头部标记无效");
            ifd0Offset = (int)ReadU32(original, 4, le);
            (ifd0Entries, ifd0Next) = ReadIfd(original, ifd0Offset, le);
            ifd0OldCount = ifd0Entries.Count;
            tiff = new List<byte>(original.Length + 256);
            tiff.AddRange(original);
        }
        else
        {
            le = true;
            tiff = [0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00];
            ifd0Offset = -1;
            ifd0Entries = [];
            ifd0Next = 0;
            ifd0OldCount = 0;
        }

        if (hasCamera)
        {
            var cleanCam = CleanMeta(camera);
            if (cleanCam != null)
            {
                SetEntry(ifd0Entries, AsciiEntry(0x0110, cleanCam));
                var make = InferCameraMake(cleanCam);
                if (make != null) SetEntry(ifd0Entries, AsciiEntry(0x010F, make));
                else ifd0Entries.RemoveAll(e => e.Tag == 0x010F);
            }
            else
            {
                ifd0Entries.RemoveAll(e => e.Tag is 0x0110 or 0x010F);
            }
        }

        if (hasLens)
        {
            var cleanLens = CleanMeta(lens);
            var ptr = ifd0Entries.FirstOrDefault(e => e.Tag == 0x8769 && e.Count == 1);
            int exifOff = -1;
            List<IfdEntry> exifEntries = [];
            uint exifNext = 0;
            int exifOldCount = 0;
            if (ptr != null)
            {
                Span<byte> rv = [ptr.B0, ptr.B1, ptr.B2, ptr.B3];
                exifOff = (int)ReadU32(rv, 0, le);
                (exifEntries, exifNext) = ReadIfd(tiff.ToArray(), exifOff, le);
                exifOldCount = exifEntries.Count;
            }
            if (cleanLens != null)
            {
                SetEntry(exifEntries, AsciiEntry(0xA434, cleanLens));
                exifEntries.RemoveAll(e => e.Tag == 0xA433);
            }
            else
            {
                exifEntries.RemoveAll(e => e.Tag is 0xA434 or 0xA433);
            }
            if (exifEntries.Count > 0 || exifOff >= 8)
            {
                MaterializeEntries(exifEntries, tiff, le);
                uint newExifOff = WriteIfd(exifEntries, exifNext, tiff, exifOff, exifOldCount, le);
                SetEntry(ifd0Entries, LongEntry(0x8769, newExifOff, le));
            }
        }

        MaterializeEntries(ifd0Entries, tiff, le);
        uint newIfd0Off = WriteIfd(ifd0Entries, ifd0Next, tiff, ifd0Offset, ifd0OldCount, le);
        PutU32(tiff, 4, newIfd0Off, le);
        if (tiff.Count + 6 > 65533) throw new IOException("照片 EXIF 空间已满，无法无损写入");
        return tiff.ToArray();
    }

    public static (string? Camera, string? Lens) ReadJpegExifGear(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return (null, null);
        int pos = 2;
        while (pos + 1 < data.Length)
        {
            while (pos < data.Length && data[pos] == 0xFF) pos++;
            if (pos >= data.Length) break;
            byte marker = data[pos++];
            if (marker is 0xDA or 0xD9) break;
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7) continue;
            if (pos + 2 > data.Length) break;
            int segLen = (data[pos] << 8) | data[pos + 1];
            if (segLen < 2 || pos + segLen > data.Length) break;
            int payloadStart = pos + 2, payloadLen = segLen - 2;
            if (marker == 0xE1 && payloadLen >= 14 && StartsWith(data.Slice(payloadStart, payloadLen), ExifPrefix))
                return ReadTiffGear(data.Slice(payloadStart + 6, payloadLen - 6));
            pos += segLen;
        }
        return (null, null);
    }

    public static (string? Camera, string? Lens) ReadJpegExifGear(Stream stream)
    {
        long saved = stream.Position;
        try
        {
            stream.Position = 0;
            var buf = new byte[Math.Min(131072, (int)Math.Min(int.MaxValue, stream.Length))];
            int total = 0;
            while (total < buf.Length)
            {
                int n = stream.Read(buf, total, buf.Length - total);
                if (n <= 0) break;
                total += n;
            }
            return ReadJpegExifGear(buf.AsSpan(0, total));
        }
        catch { return (null, null); }
        finally { stream.Position = saved; }
    }

    static (string? Camera, string? Lens) ReadTiffGear(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8) return (null, null);
        bool le;
        if (tiff[0] == 0x49 && tiff[1] == 0x49) le = true;
        else if (tiff[0] == 0x4D && tiff[1] == 0x4D) le = false;
        else return (null, null);
        if (ReadU16(tiff, 2, le) != 42) return (null, null);
        int ifd0Off = (int)ReadU32(tiff, 4, le);
        List<IfdEntry> ifd0;
        try { (ifd0, _) = ReadIfd(tiff, ifd0Off, le); } catch { return (null, null); }
        string? camera = null, lensMake = null, lensModel = null;
        foreach (var e in ifd0)
        {
            if (e.Tag == 0x0110) camera = ReadAsciiValue(tiff, e, le);
            if (e.Tag == 0x8769 && e.Count == 1)
            {
                Span<byte> rv = [e.B0, e.B1, e.B2, e.B3];
                int exifOff = (int)ReadU32(rv, 0, le);
                try
                {
                    var (exif, _) = ReadIfd(tiff, exifOff, le);
                    foreach (var ex in exif)
                    {
                        if (ex.Tag == 0xA433) lensMake = ReadAsciiValue(tiff, ex, le);
                        if (ex.Tag == 0xA434) lensModel = ReadAsciiValue(tiff, ex, le);
                    }
                }
                catch { }
            }
        }
        return (camera, CombineLens(lensMake, lensModel));
    }

    public static XmpGear ReadJpegXmp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8) return default;
        int pos = 2;
        while (pos + 1 < data.Length)
        {
            while (pos < data.Length && data[pos] == 0xFF) pos++;
            if (pos >= data.Length) break;
            byte marker = data[pos++];
            if (marker is 0xDA or 0xD9) break;
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7) continue;
            if (pos + 2 > data.Length) break;
            int segLen = (data[pos] << 8) | data[pos + 1];
            if (segLen < 2 || pos + segLen > data.Length) break;
            int payloadStart = pos + 2, payloadLen = segLen - 2;
            if (marker == 0xE1 && payloadLen > XmpPrefix.Length && StartsWith(data.Slice(payloadStart, payloadLen), XmpPrefix))
            {
                var xml = data.Slice(payloadStart + XmpPrefix.Length, payloadLen - XmpPrefix.Length).ToArray();
                return ReadXmpData(xml);
            }
            pos += segLen;
        }
        return default;
    }

    public static XmpGear ReadJpegXmp(Stream stream)
    {
        long saved = stream.Position;
        try
        {
            stream.Position = 0;
            var buf = new byte[Math.Min(131072, (int)Math.Min(int.MaxValue, stream.Length))];
            int total = 0;
            while (total < buf.Length)
            {
                int n = stream.Read(buf, total, buf.Length - total);
                if (n <= 0) break;
                total += n;
            }
            return ReadJpegXmp(buf.AsSpan(0, total));
        }
        catch { return default; }
        finally { stream.Position = saved; }
    }

    public static string? ReadJpegXmpFilm(ReadOnlySpan<byte> data)
    {
        var xmp = ReadJpegXmp(data);
        return xmp.HasFilm ? xmp.Film : null;
    }

    public static string? ReadJpegXmpFilm(Stream stream)
    {
        var xmp = ReadJpegXmp(stream);
        return xmp.HasFilm ? xmp.Film : null;
    }

    public static byte[] PatchJpeg(byte[] data, bool hasCamera, string? camera, bool hasLens, string? lens,
                                   bool hasFilm = false, string? film = null,
                                   bool hasRating = false, int rating = 0,
                                   bool hasTags = false, string[]? tags = null,
                                   bool hasRoll = false, string? roll = null)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
            throw new InvalidDataException("不是有效的 JPEG 文件");
        var segments = new List<(byte Marker, byte[] Payload)>();
        int pos = 2;
        int sosOffset = -1;
        while (pos < data.Length)
        {
            if (data[pos] != 0xFF) throw new InvalidDataException("JPEG 段结构无效");
            while (pos < data.Length && data[pos] == 0xFF) pos++;
            if (pos >= data.Length) throw new InvalidDataException("JPEG 文件不完整");
            byte marker = data[pos];
            if (marker is 0xDA or 0xD9) { sosOffset = pos - 1; break; }
            pos++;
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7)
            {
                segments.Add((marker, []));
                continue;
            }
            if (pos + 2 > data.Length) throw new InvalidDataException("JPEG 段长度缺失");
            int segLen = (data[pos] << 8) | data[pos + 1];
            if (segLen < 2 || pos + segLen > data.Length) throw new InvalidDataException("JPEG 段越界");
            var payload = new byte[segLen - 2];
            Buffer.BlockCopy(data, pos + 2, payload, 0, payload.Length);
            segments.Add((marker, payload));
            pos += segLen;
        }
        if (sosOffset < 0) throw new InvalidDataException("JPEG 缺少图像扫描数据");

        bool needExif = hasCamera || hasLens;
        bool needXmp = hasFilm || hasRoll || hasRating || hasTags;
        int clampedRating = Math.Clamp(rating, 0, 5);
        string[] cleanTags = hasTags ? NormalizeXmpTags(tags) : [];
        bool patchedExif = false;
        bool patchedXmp = false;
        var removeIndices = new List<int>();
        for (int i = 0; i < segments.Count; i++)
        {
            var (marker, payload) = segments[i];
            if (needExif && marker == 0xE1 && !patchedExif && StartsWith(payload, ExifPrefix))
            {
                var oldTiff = payload[6..];
                var newTiff = PatchTiff(oldTiff, hasCamera, camera, hasLens, lens);
                var nextPayload = new byte[6 + newTiff.Length];
                Buffer.BlockCopy(ExifPrefix, 0, nextPayload, 0, 6);
                Buffer.BlockCopy(newTiff, 0, nextPayload, 6, newTiff.Length);
                segments[i] = (marker, nextPayload);
                patchedExif = true;
            }
            else if (marker == 0xE1 && StartsWith(payload, XmpPrefix))
            {
                try
                {
                    var oldXml = payload[XmpPrefix.Length..];
                    var merged = MergeXmpData(oldXml, hasCamera, camera, hasLens, lens, null, null,
                        allowDelete: needXmp && !needExif, hasFilm: hasFilm, film: film,
                        hasRating: hasRating, rating: clampedRating, hasTags: hasTags, tags: cleanTags,
                        hasRoll: hasRoll, roll: roll);
                    if (merged != null)
                    {
                        if (XmpPrefix.Length + merged.Length <= 65533)
                        {
                            var nextPayload = new byte[XmpPrefix.Length + merged.Length];
                            Buffer.BlockCopy(XmpPrefix, 0, nextPayload, 0, XmpPrefix.Length);
                            Buffer.BlockCopy(merged, 0, nextPayload, XmpPrefix.Length, merged.Length);
                            segments[i] = (marker, nextPayload);
                        }
                        patchedXmp = true;
                    }
                    else if (needXmp && !needExif)
                    {
                        removeIndices.Add(i);
                        patchedXmp = true;
                    }
                }
                catch { /* Keep original embedded XMP if malformed */ }
            }
        }
        for (int i = removeIndices.Count - 1; i >= 0; i--) segments.RemoveAt(removeIndices[i]);

        if (needExif && !patchedExif)
        {
            var newTiff = PatchTiff(null, hasCamera, camera, hasLens, lens);
            var nextPayload = new byte[6 + newTiff.Length];
            Buffer.BlockCopy(ExifPrefix, 0, nextPayload, 0, 6);
            Buffer.BlockCopy(newTiff, 0, nextPayload, 6, newTiff.Length);
            int insertAt = segments.Count > 0 && segments[0].Marker == 0xE0 ? 1 : 0;
            segments.Insert(insertAt, (0xE1, nextPayload));
        }

        bool hasNewXmpContent = (hasFilm && CleanMeta(film) != null) ||
            (hasRoll && CleanMeta(roll) != null) ||
            (hasRating && clampedRating > 0) ||
            (hasTags && cleanTags.Length > 0);
        if (needXmp && !patchedXmp && hasNewXmpContent)
        {
            var xmpData = MergeXmpData(null, false, null, false, null, null, null, allowDelete: false,
                hasFilm: hasFilm, film: film, hasRating: hasRating, rating: clampedRating,
                hasTags: hasTags, tags: cleanTags, hasRoll: hasRoll, roll: roll);
            if (xmpData != null && XmpPrefix.Length + xmpData.Length <= 65533)
            {
                var nextPayload = new byte[XmpPrefix.Length + xmpData.Length];
                Buffer.BlockCopy(XmpPrefix, 0, nextPayload, 0, XmpPrefix.Length);
                Buffer.BlockCopy(xmpData, 0, nextPayload, XmpPrefix.Length, xmpData.Length);
                int insertAt = segments.Count > 0 && segments[0].Marker == 0xE0 ? 1 : 0;
                int exifIdx = segments.FindIndex(s => s.Marker == 0xE1 && StartsWith(s.Payload, ExifPrefix));
                if (exifIdx >= 0) insertAt = exifIdx + 1;
                segments.Insert(insertAt, (0xE1, nextPayload));
            }
        }

        using var ms = new MemoryStream(data.Length + 512);
        ms.WriteByte(0xFF); ms.WriteByte(0xD8);
        foreach (var (marker, payload) in segments)
        {
            ms.WriteByte(0xFF); ms.WriteByte(marker);
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7) continue;
            int segLen = payload.Length + 2;
            if (segLen > 65535) throw new IOException("JPEG 元数据段超出大小上限");
            ms.WriteByte((byte)((segLen >> 8) & 0xFF));
            ms.WriteByte((byte)(segLen & 0xFF));
            ms.Write(payload, 0, payload.Length);
        }
        ms.Write(data, sosOffset, data.Length - sosOffset);
        var result = ms.ToArray();

        if (needExif)
        {
            var verify = ReadJpegExifGear(result);
            if (hasCamera && verify.Camera != CleanMeta(camera))
                throw new IOException("EXIF 机身信息写入校验失败，原图未修改");
            if (hasLens && verify.Lens != CleanMeta(lens))
                throw new IOException("EXIF 镜头信息写入校验失败，原图未修改");
        }
        if (needXmp)
        {
            var vx = ReadJpegXmp(result);
            if (hasFilm && (vx.HasFilm ? vx.Film : null) != CleanMeta(film))
                throw new IOException("胶片信息写入校验失败，原图未修改");
            if (hasRoll && (vx.HasRoll ? vx.Roll : null) != CleanMeta(roll))
                throw new IOException("胶片卷信息写入校验失败，原图未修改");
            if (hasRating && (vx.HasRating ? vx.Rating : 0) != clampedRating)
                throw new IOException("星级信息写入校验失败，原图未修改");
            if (hasTags)
            {
                var got = vx.Tags ?? [];
                if (got.Length != cleanTags.Length || !got.Select(t => t.ToLowerInvariant()).SequenceEqual(cleanTags.Select(t => t.ToLowerInvariant())))
                    throw new IOException("标签信息写入校验失败，原图未修改");
            }
        }
        return result;
    }

    public static byte[] InjectFrameExif(byte[] jpeg, string? camera, string? lens, string? date, bool fromExif, GeoPoint? location,
                                         string? film = null, int stars = 0, string[]? tags = null, string? roll = null)
    {
        var cleanCam = CleanMeta(camera);
        var cleanLens = CleanMeta(lens);
        var cleanFilm = CleanMeta(film);
        var cleanRoll = CleanMeta(roll);
        int clampedStars = Math.Clamp(stars, 0, 5);
        var cleanTags = NormalizeXmpTags(tags);
        string? exifDate = null;
        if (fromExif && date is { Length: 19 })
        {
            var parts = date.Split(' ');
            if (parts.Length == 2) exifDate = parts[0].Replace('.', ':') + " " + parts[1];
        }
        if (cleanCam == null && cleanLens == null && cleanFilm == null && cleanRoll == null && clampedStars == 0 && cleanTags.Length == 0 && exifDate == null && location == null)
            return jpeg;
        try
        {
            byte[] result = jpeg;
            if (cleanCam != null || cleanLens != null || cleanFilm != null || cleanRoll != null || clampedStars > 0 || cleanTags.Length > 0)
                result = PatchJpeg(jpeg, cleanCam != null, cleanCam, cleanLens != null, cleanLens, cleanFilm != null, cleanFilm,
                    clampedStars > 0, clampedStars, cleanTags.Length > 0, cleanTags, cleanRoll != null, cleanRoll);
            if (exifDate == null && location == null) return result;
            if (cleanCam == null && cleanLens == null)
                result = PatchJpeg(result, true, "", false, null);
            int pos = 2;
            while (pos + 4 <= result.Length && result[pos] == 0xFF)
            {
                byte marker = result[pos + 1];
                if (marker is 0xDA or 0xD9) break;
                int segLen = (result[pos + 2] << 8) | result[pos + 3];
                if (segLen < 2 || pos + 2 + segLen > result.Length) break;
                int payloadStart = pos + 4, payloadLen = segLen - 2;
                if (marker == 0xE1 && payloadLen >= 14 && StartsWith(result.AsSpan(payloadStart, payloadLen), ExifPrefix))
                {
                    var tiff = new List<byte>(payloadLen + 256);
                    tiff.AddRange(result.AsSpan(payloadStart + 6, payloadLen - 6).ToArray());
                    bool le = tiff[0] == 0x49;
                    int ifd0Off = (int)ReadU32(tiff.ToArray(), 4, le);
                    var (ifd0, ifd0Next) = ReadIfd(tiff.ToArray(), ifd0Off, le);
                    int ifd0Cap = ifd0.Count;
                    if (exifDate != null)
                    {
                        var ptr = ifd0.FirstOrDefault(e => e.Tag == 0x8769 && e.Count == 1);
                        int exifOff = -1, exifCap = 0;
                        List<IfdEntry> exif = [];
                        if (ptr != null)
                        {
                            Span<byte> rv = [ptr.B0, ptr.B1, ptr.B2, ptr.B3];
                            exifOff = (int)ReadU32(rv, 0, le);
                            (exif, _) = ReadIfd(tiff.ToArray(), exifOff, le);
                            exifCap = exif.Count;
                        }
                        SetEntry(exif, AsciiEntry(0x9003, exifDate));
                        MaterializeEntries(exif, tiff, le);
                        uint newExifOff = WriteIfd(exif, 0, tiff, exifOff, exifCap, le);
                        SetEntry(ifd0, LongEntry(0x8769, newExifOff, le));
                    }
                    if (location != null)
                    {
                        uint gpsOff = AppendGpsIfd(location, tiff, le);
                        SetEntry(ifd0, LongEntry(0x8825, gpsOff, le));
                    }
                    MaterializeEntries(ifd0, tiff, le);
                    uint newIfd0Off = WriteIfd(ifd0, ifd0Next, tiff, ifd0Off, ifd0Cap, le);
                    PutU32(tiff, 4, newIfd0Off, le);
                    if (tiff.Count + 6 <= 65533)
                    {
                        using var ms = new MemoryStream(result.Length + 256);
                        ms.Write(result, 0, pos + 2);
                        int newSegLen = tiff.Count + 6 + 2;
                        ms.WriteByte((byte)((newSegLen >> 8) & 0xFF));
                        ms.WriteByte((byte)(newSegLen & 0xFF));
                        ms.Write(ExifPrefix, 0, 6);
                        ms.Write(tiff.ToArray(), 0, tiff.Count);
                        ms.Write(result, pos + 2 + segLen, result.Length - (pos + 2 + segLen));
                        return ms.ToArray();
                    }
                    break;
                }
                pos += 2 + segLen;
            }
            return result;
        }
        catch { return jpeg; }
    }

    static uint AppendGpsIfd(GeoPoint loc, List<byte> tiff, bool le)
    {
        uint AppendDms(double value)
        {
            double a = Math.Abs(value);
            uint deg = (uint)Math.Floor(a);
            double remMin = (a - deg) * 60.0;
            uint min = (uint)Math.Floor(remMin);
            uint secNum = (uint)Math.Round((remMin - min) * 60.0 * 10000.0);
            if ((tiff.Count & 1) == 1) tiff.Add(0);
            uint off = (uint)tiff.Count;
            AppendU32(tiff, deg, le); AppendU32(tiff, 1, le);
            AppendU32(tiff, min, le); AppendU32(tiff, 1, le);
            AppendU32(tiff, secNum, le); AppendU32(tiff, 10000, le);
            return off;
        }
        uint latOff = AppendDms(loc.Lat);
        uint lonOff = AppendDms(loc.Lon);
        var latEntry = new IfdEntry { Tag = 0x0002, Type = 5, Count = 3 };
        var lonEntry = new IfdEntry { Tag = 0x0004, Type = 5, Count = 3 };
        var tmp = new List<byte>(4);
        AppendU32(tmp, latOff, le); latEntry.B0 = tmp[0]; latEntry.B1 = tmp[1]; latEntry.B2 = tmp[2]; latEntry.B3 = tmp[3];
        tmp.Clear();
        AppendU32(tmp, lonOff, le); lonEntry.B0 = tmp[0]; lonEntry.B1 = tmp[1]; lonEntry.B2 = tmp[2]; lonEntry.B3 = tmp[3];
        var gps = new List<IfdEntry>
        {
            AsciiEntry(0x0001, loc.Lat < 0 ? "S" : "N"),
            latEntry,
            AsciiEntry(0x0003, loc.Lon < 0 ? "W" : "E"),
            lonEntry
        };
        MaterializeEntries(gps, tiff, le);
        return WriteIfd(gps, 0, tiff, -1, 0, le);
    }

    // ---- XMP Sidecar Read / Merge / Write ----

    public static string DefaultSidecarPath(string photoPath)
    {
        var dir = Path.GetDirectoryName(photoPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(photoPath);
        return Path.Combine(dir, stem + ".xmp");
    }

    public static string? FindSidecar(string photoPath)
    {
        if (IsJpegPath(photoPath)) return null;
        var primary = DefaultSidecarPath(photoPath);
        if (File.Exists(primary)) return primary;
        var secondary = photoPath + ".xmp";
        if (File.Exists(secondary)) return secondary;
        return null;
    }

    public static string? SidecarStamp(string? xmpPath)
    {
        if (string.IsNullOrEmpty(xmpPath) || !File.Exists(xmpPath)) return null;
        try
        {
            var fi = new FileInfo(xmpPath);
            return fi.Exists ? $"{fi.Length}:{fi.LastWriteTimeUtc.ToFileTimeUtc()}" : null;
        }
        catch { return null; }
    }

    public static XmpGear ReadSidecar(string xmpPath)
    {
        try
        {
            var fi = new FileInfo(xmpPath);
            if (!fi.Exists || fi.Length <= 0 || fi.Length > MaxXmpBytes) return default;
            return ReadXmpData(File.ReadAllBytes(xmpPath));
        }
        catch { return default; }
    }

    static XDocument LoadXmpDocument(byte[] data)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 0
        };
        using var ms = new MemoryStream(data);
        using var reader = XmlReader.Create(ms, settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    public static XmpGear ReadXmpData(byte[] data)
    {
        if (data.Length == 0 || data.Length > MaxXmpBytes) return default;
        try
        {
            var doc = LoadXmpDocument(data);
            bool hasCam = false, hasExifLens = false, hasAuxLens = false, hasFilm = false, hasRoll = false, hasRating = false;
            int rating = 0;
            string? camera = null, exifLens = null, auxLens = null, lensMake = null, film = null, subjectFilm = null, roll = null, subjectRoll = null;
            var rawTags = new List<string>();
            static bool TryParseRating(string? raw, out int parsed)
            {
                parsed = 0;
                var t = raw?.Trim();
                if (string.IsNullOrEmpty(t) || !int.TryParse(t, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int n))
                    return false;
                parsed = Math.Clamp(n, 0, 5);
                return true;
            }
            foreach (var desc in doc.Descendants(NsRdf + "Description"))
            {
                if (desc.Attribute(NsTiff + "Model") is { } aCam) { hasCam = true; camera = CleanMeta(aCam.Value); }
                if (desc.Element(NsTiff + "Model") is { } eCam) { hasCam = true; camera = CleanMeta(eCam.Value); }
                if (desc.Attribute(NsExifEx + "LensModel") is { } aLens) { hasExifLens = true; exifLens = CleanMeta(aLens.Value); }
                if (desc.Element(NsExifEx + "LensModel") is { } eLens) { hasExifLens = true; exifLens = CleanMeta(eLens.Value); }
                if (desc.Attribute(NsExifEx + "LensMake") is { } aMake) lensMake = CleanMeta(aMake.Value);
                if (desc.Element(NsExifEx + "LensMake") is { } eMake) lensMake = CleanMeta(eMake.Value);
                if (desc.Attribute(NsAux + "Lens") is { } aAux) { hasAuxLens = true; auxLens = CleanMeta(aAux.Value); }
                if (desc.Element(NsAux + "Lens") is { } eAux) { hasAuxLens = true; auxLens = CleanMeta(eAux.Value); }
                if (desc.Attribute(NsPhotoDesk + "Film") is { } aFilm) { hasFilm = true; film = CleanMeta(aFilm.Value); }
                if (desc.Element(NsPhotoDesk + "Film") is { } eFilm) { hasFilm = true; film = CleanMeta(eFilm.Value); }
                if (desc.Attribute(NsPhotoDesk + "Roll") is { } aRoll) { hasRoll = true; roll = CleanMeta(aRoll.Value); }
                if (desc.Element(NsPhotoDesk + "Roll") is { } eRoll) { hasRoll = true; roll = CleanMeta(eRoll.Value); }
                if (desc.Attribute(NsXmp + "Rating") is { } aRat && TryParseRating(aRat.Value, out int ar)) { hasRating = true; rating = ar; }
                if (desc.Element(NsXmp + "Rating") is { } eRat && TryParseRating(eRat.Value, out int er)) { hasRating = true; rating = er; }
                foreach (var subj in desc.Elements(NsDc + "subject"))
                {
                    foreach (var li in subj.Descendants(NsRdf + "li"))
                    {
                        if (ParseFilmKeyword(li.Value) is { } kf) subjectFilm = kf;
                        else if (ParseRollKeyword(li.Value) is { } kr) subjectRoll = kr;
                        else rawTags.Add(li.Value);
                    }
                }
            }
            bool hasLens = hasExifLens || hasAuxLens;
            string? lens = hasLens ? CombineLens(lensMake, hasExifLens ? exifLens : auxLens) : null;
            if (!hasFilm && subjectFilm != null) { hasFilm = true; film = subjectFilm; }
            if (!hasRoll && subjectRoll != null) { hasRoll = true; roll = subjectRoll; }
            var tags = NormalizeXmpTags(rawTags);
            return new XmpGear(hasCam, camera, hasLens, lens, hasFilm, film, hasRating, rating, tags.Length > 0, tags.Length > 0 ? tags : null, hasRoll, roll);
        }
        catch { return default; }
    }

    static string[] NormalizeXmpTags(IEnumerable<string?>? raw)
    {
        if (raw == null) return [];
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in raw)
        {
            if (IsFilmKeyword(item) || IsRollKeyword(item)) continue;
            var s = item ?? "";
            if (s.Any(char.IsControl)) continue;
            var text = string.Concat(s.Select(ch => char.IsWhiteSpace(ch) ? ' ' : ch)).Trim();
            while (text.Contains("  ", StringComparison.Ordinal))
                text = text.Replace("  ", " ", StringComparison.Ordinal);
            if (text.Length == 0 || text.Length > PhotoTags.MaxLength) continue;
            if (seen.Add(text))
            {
                list.Add(text);
                if (list.Count >= PhotoTags.MaxCount) break;
            }
        }
        return list.ToArray();
    }

    static bool IsFilmKeyword(string? raw)
    {
        var text = raw?.Trim();
        return text != null && text.StartsWith(FilmKeywordPrefix, StringComparison.OrdinalIgnoreCase);
    }

    static string? ParseFilmKeyword(string? raw)
    {
        var text = raw?.Trim();
        if (text == null || !text.StartsWith(FilmKeywordPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        return CleanMeta(text[FilmKeywordPrefix.Length..]);
    }

    static bool IsRollKeyword(string? raw)
    {
        var text = raw?.Trim();
        return text != null && text.StartsWith(RollKeywordPrefix, StringComparison.OrdinalIgnoreCase);
    }

    static string? ParseRollKeyword(string? raw)
    {
        var text = raw?.Trim();
        if (text == null || !text.StartsWith(RollKeywordPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        return CleanMeta(text[RollKeywordPrefix.Length..]);
    }

    static void SetSubjectTags(XElement desc, IEnumerable<string?>? tags)
    {
        var cleanTags = NormalizeXmpTags(tags);
        var subj = desc.Element(NsDc + "subject");
        var bag = subj?.Element(NsRdf + "Bag") ?? subj?.Element(NsRdf + "Seq");
        if (bag != null)
        {
            foreach (var li in bag.Elements(NsRdf + "li").Where(e => !IsFilmKeyword(e.Value) && !IsRollKeyword(e.Value)).ToList())
                li.Remove();
        }
        if (cleanTags.Length > 0)
        {
            EnsurePrefix(desc, "dc", NsDc);
            EnsurePrefix(desc, "rdf", NsRdf);
            if (subj == null)
            {
                subj = new XElement(NsDc + "subject");
                desc.Add(subj);
            }
            if (bag == null)
            {
                bag = new XElement(NsRdf + "Bag");
                subj.Add(bag);
            }
            foreach (var tag in cleanTags)
                bag.Add(new XElement(NsRdf + "li", tag));
        }
        else if (subj != null && (bag == null || !bag.Elements().Any()))
        {
            subj.Remove();
        }
    }

    static void SetFilmKeyword(XElement desc, string? film) => SetPrefixedKeyword(desc, FilmKeywordPrefix, film, IsFilmKeyword);

    static void SetRollKeyword(XElement desc, string? roll) => SetPrefixedKeyword(desc, RollKeywordPrefix, roll, IsRollKeyword);

    static void SetPrefixedKeyword(XElement desc, string prefix, string? value, Func<string?, bool> matches)
    {
        var subj = desc.Element(NsDc + "subject");
        var bag = subj?.Element(NsRdf + "Bag") ?? subj?.Element(NsRdf + "Seq");
        if (bag != null)
        {
            foreach (var li in bag.Elements(NsRdf + "li").Where(e => matches(e.Value)).ToList())
                li.Remove();
        }
        if (value != null)
        {
            EnsurePrefix(desc, "dc", NsDc);
            EnsurePrefix(desc, "rdf", NsRdf);
            if (subj == null)
            {
                subj = new XElement(NsDc + "subject");
                desc.Add(subj);
            }
            if (bag == null)
            {
                bag = new XElement(NsRdf + "Bag");
                subj.Add(bag);
            }
            bag.Add(new XElement(NsRdf + "li", prefix + value));
        }
        else if (subj != null && (bag == null || !bag.Elements().Any()))
        {
            subj.Remove();
        }
    }

    static void EnsurePrefix(XElement desc, string prefix, XNamespace ns)
    {
        if (desc.GetPrefixOfNamespace(ns) != null) return;
        desc.SetAttributeValue(XNamespace.Xmlns + prefix, ns.NamespaceName);
    }

    static void RemoveProp(XElement desc, XName name)
    {
        desc.Attribute(name)?.Remove();
        foreach (var el in desc.Elements(name).ToList()) el.Remove();
    }

    static void SetProp(XElement desc, string prefix, XNamespace ns, string localName, string value)
    {
        RemoveProp(desc, ns + localName);
        EnsurePrefix(desc, prefix, ns);
        desc.SetAttributeValue(ns + localName, value);
    }

    public static byte[]? MergeXmpData(byte[]? existing, bool hasCamera, string? camera,
                                       bool hasLens, string? lens,
                                       string? embeddedCamera, string? embeddedLens,
                                       bool allowDelete = true,
                                       bool hasFilm = false, string? film = null,
                                       bool hasRating = false, int rating = 0,
                                       bool hasTags = false, string[]? tags = null,
                                       bool hasRoll = false, string? roll = null)
    {
        XDocument doc;
        XElement desc;
        bool isPhotoDeskOwned;

        if (existing is { Length: > 0 })
        {
            if (existing.Length > MaxXmpBytes) throw new IOException("现有 .xmp 文件过大");
            doc = LoadXmpDocument(existing);
            var root = doc.Root ?? throw new InvalidDataException("现有 .xmp 文件无效");
            isPhotoDeskOwned = string.Equals(root.Attribute(NsX + "xmptk")?.Value, "Photo Desk", StringComparison.Ordinal);
            desc = doc.Descendants(NsRdf + "Description").FirstOrDefault()!;
            if (desc == null)
            {
                var rdf = doc.Descendants(NsRdf + "RDF").FirstOrDefault();
                if (rdf == null)
                {
                    rdf = new XElement(NsRdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", NsRdf.NamespaceName));
                    root.Add(rdf);
                }
                desc = new XElement(NsRdf + "Description", new XAttribute(NsRdf + "about", ""));
                rdf.Add(desc);
            }
        }
        else
        {
            isPhotoDeskOwned = true;
            desc = new XElement(NsRdf + "Description", new XAttribute(NsRdf + "about", ""));
            var rdf = new XElement(NsRdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", NsRdf.NamespaceName), desc);
            var root = new XElement(NsX + "xmpmeta",
                new XAttribute(XNamespace.Xmlns + "x", NsX.NamespaceName),
                new XAttribute(NsX + "xmptk", "Photo Desk"),
                rdf);
            doc = new XDocument(root);
        }

        if (hasCamera)
        {
            var cleanCam = CleanMeta(camera);
            if (cleanCam != null)
            {
                SetProp(desc, "tiff", NsTiff, "Model", cleanCam);
                var make = InferCameraMake(cleanCam);
                if (make != null) SetProp(desc, "tiff", NsTiff, "Make", make);
                else RemoveProp(desc, NsTiff + "Make");
            }
            else if (camera != null && embeddedCamera != null)
            {
                SetProp(desc, "tiff", NsTiff, "Model", "");
                RemoveProp(desc, NsTiff + "Make");
            }
            else
            {
                RemoveProp(desc, NsTiff + "Model");
                RemoveProp(desc, NsTiff + "Make");
            }
        }

        if (hasLens)
        {
            var cleanLens = CleanMeta(lens);
            if (cleanLens != null)
            {
                SetProp(desc, "exifEX", NsExifEx, "LensModel", cleanLens);
                SetProp(desc, "aux", NsAux, "Lens", cleanLens);
                RemoveProp(desc, NsExifEx + "LensMake");
            }
            else if (lens != null && embeddedLens != null)
            {
                SetProp(desc, "exifEX", NsExifEx, "LensModel", "");
                SetProp(desc, "aux", NsAux, "Lens", "");
                RemoveProp(desc, NsExifEx + "LensMake");
            }
            else
            {
                RemoveProp(desc, NsExifEx + "LensModel");
                RemoveProp(desc, NsAux + "Lens");
                RemoveProp(desc, NsExifEx + "LensMake");
            }
        }

        if (hasFilm)
        {
            var cleanFilm = CleanMeta(film);
            if (cleanFilm != null)
            {
                SetProp(desc, "photodesk", NsPhotoDesk, "Film", cleanFilm);
                SetFilmKeyword(desc, cleanFilm);
            }
            else
            {
                RemoveProp(desc, NsPhotoDesk + "Film");
                SetFilmKeyword(desc, null);
            }
        }

        if (hasRoll)
        {
            var cleanRoll = CleanMeta(roll);
            if (cleanRoll != null)
            {
                SetProp(desc, "photodesk", NsPhotoDesk, "Roll", cleanRoll);
                SetRollKeyword(desc, cleanRoll);
            }
            else
            {
                RemoveProp(desc, NsPhotoDesk + "Roll");
                SetRollKeyword(desc, null);
            }
        }

        if (hasRating)
        {
            int clamped = Math.Clamp(rating, 0, 5);
            if (clamped > 0) SetProp(desc, "xmp", NsXmp, "Rating", clamped.ToString(System.Globalization.CultureInfo.InvariantCulture));
            else RemoveProp(desc, NsXmp + "Rating");
        }

        if (hasTags)
        {
            SetSubjectTags(desc, tags);
        }

        if (allowDelete && isPhotoDeskOwned)
        {
            bool hasAnyAttr = desc.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name != NsRdf + "about");
            bool hasAnyElem = desc.Elements().Any();
            if (!hasAnyAttr && !hasAnyElem) return null;
        }

        var body = doc.Root!.ToString(SaveOptions.None);
        var packet = "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n" + body + "\n<?xpacket end=\"w\"?>\n";
        return Encoding.UTF8.GetBytes(packet);
    }

    // ---- Atomic Disk Operations ----

    public static void VerifyWritable(Photo photo)
    {
        LocalFile.CheckPath(photo.Path);
        using var check = LocalFile.Verified(photo);
        if (IsJpegPath(photo.Path))
        {
            var attr = File.GetAttributes(photo.Path);
            if (attr.HasFlag(FileAttributes.ReadOnly)) throw new IOException("原图文件只读，无法写入 EXIF");
        }
        else if (FindSidecar(photo.Path) is { } sidecar)
        {
            var attr = File.GetAttributes(sidecar);
            if (attr.HasFlag(FileAttributes.ReadOnly)) throw new IOException("伴随 .xmp 文件只读，无法更新");
        }
    }

    public static void WriteFileAtomic(string targetPath, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(targetPath) ?? throw new IOException("无效的目标目录");
        var tempPath = Path.Combine(dir, ".photodesk-meta-" + Guid.NewGuid().ToString("N") + ".tmp");
        var backupPath = Path.Combine(dir, ".photodesk-bak-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            if (File.Exists(targetPath))
            {
                File.Replace(tempPath, targetPath, backupPath, ignoreMetadataErrors: true);
                try { File.Delete(backupPath); } catch { }
            }
            else
            {
                File.Move(tempPath, targetPath, overwrite: false);
            }
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            if (!File.Exists(targetPath) && File.Exists(backupPath))
            {
                try { File.Move(backupPath, targetPath, overwrite: false); } catch { }
            }
            throw;
        }
    }

    public static (Photo Updated, string Kind) WritePhotoGear(Photo photo, bool hasCamera, string? camera,
                                                            bool hasLens, string? lens,
                                                            bool hasFilm = false, string? film = null,
                                                            bool hasStars = false, int stars = 0,
                                                            bool hasTags = false, string[]? tags = null,
                                                            bool hasRoll = false, string? roll = null)
    {
        var normCam = hasCamera ? PhotoGearText.Normalize(camera) : null;
        var normLens = hasLens ? PhotoGearText.Normalize(lens) : null;
        var normFilm = hasFilm ? PhotoGearText.Normalize(film) : null;
        var normRoll = hasRoll ? PhotoGearText.Normalize(roll) : null;
        var normTagsJoined = hasTags ? PhotoTags.Normalize(tags ?? []) : null;
        var normTags = hasTags ? PhotoTags.Split(normTagsJoined) : null;
        if (IsJpegPath(photo.Path))
        {
            byte[] original;
            using (var input = LocalFile.Verified(photo))
            {
                using var ms = new MemoryStream();
                input.CopyTo(ms);
                original = ms.ToArray();
            }
            var patched = PatchJpeg(original, hasCamera, normCam, hasLens, normLens, hasFilm, normFilm,
                hasStars, stars, hasTags, normTags, hasRoll, normRoll);
            WriteFileAtomic(photo.Path, patched);
            Stamp newStamp;
            using (var reopened = LocalFile.OpenScanned(photo.Path, out newStamp, out _)) { }
            var nextInfo = photo.Info with
            {
                Camera = hasCamera ? CleanMeta(normCam) : photo.Info.Camera,
                Lens = hasLens ? CleanMeta(normLens) : photo.Info.Lens,
                Film = hasFilm ? CleanMeta(normFilm) : photo.Info.Film,
                Roll = hasRoll ? CleanMeta(normRoll) : photo.Info.Roll
            };
            var next = photo with
            {
                Stamp = newStamp,
                Info = nextInfo,
                Stars = hasStars ? Math.Clamp(stars, 0, 5) : photo.Stars,
                Tags = hasTags ? normTagsJoined! : photo.Tags,
                CameraOverride = hasCamera ? null : photo.CameraOverride,
                LensOverride = hasLens ? null : photo.LensOverride,
                FilmOverride = hasFilm ? null : photo.FilmOverride,
                RollOverride = hasRoll ? null : photo.RollOverride
            };
            return (next, "exif");
        }
        else
        {
            Details? embedded = null;
            using (var input = LocalFile.Verified(photo))
            {
                if (hasCamera || hasLens)
                {
                    try
                    {
                        embedded = LocalFile.IsRaw(photo.Path)
                            ? RawImage.ReadInfo(input, photo.Stamp, photo.Path)
                            : Imaging.ReadInfo(input, photo.Stamp);
                    }
                    catch { }
                }
            }
            var sidecarPath = FindSidecar(photo.Path) ?? DefaultSidecarPath(photo.Path);
            byte[]? existing = File.Exists(sidecarPath) ? File.ReadAllBytes(sidecarPath) : null;
            var merged = MergeXmpData(existing, hasCamera, normCam, hasLens, normLens,
                embedded?.Camera, embedded?.Lens, allowDelete: true, hasFilm: hasFilm, film: normFilm,
                hasRating: hasStars, rating: stars, hasTags: hasTags, tags: normTags,
                hasRoll: hasRoll, roll: normRoll);
            string? nextXmpStamp;
            if (merged != null)
            {
                WriteFileAtomic(sidecarPath, merged);
                nextXmpStamp = SidecarStamp(sidecarPath);
            }
            else
            {
                if (File.Exists(sidecarPath)) File.Delete(sidecarPath);
                nextXmpStamp = null;
            }
            var nextInfo = photo.Info with
            {
                Camera = hasCamera ? (normCam == null ? embedded?.Camera : CleanMeta(normCam)) : photo.Info.Camera,
                Lens = hasLens ? (normLens == null ? embedded?.Lens : CleanMeta(normLens)) : photo.Info.Lens,
                Film = hasFilm ? (normFilm == null ? null : CleanMeta(normFilm)) : photo.Info.Film,
                Roll = hasRoll ? (normRoll == null ? null : CleanMeta(normRoll)) : photo.Info.Roll,
                XmpStamp = nextXmpStamp
            };
            var next = photo with
            {
                Info = nextInfo,
                Stars = hasStars ? Math.Clamp(stars, 0, 5) : photo.Stars,
                Tags = hasTags ? normTagsJoined! : photo.Tags,
                CameraOverride = hasCamera ? null : photo.CameraOverride,
                LensOverride = hasLens ? null : photo.LensOverride,
                FilmOverride = hasFilm ? null : photo.FilmOverride,
                RollOverride = hasRoll ? null : photo.RollOverride
            };
            return (next, "xmp");
        }
    }
}
