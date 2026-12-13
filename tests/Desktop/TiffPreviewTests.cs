using System.Buffers.Binary;
using System.IO;
using System.Text;
using PhotoDesk;

internal static class TiffPreviewTests
{
    const ushort Byte = 1;
    const ushort Ascii = 2;
    const ushort Short = 3;
    const ushort Long = 4;
    const ushort Undefined = 7;

    static void Check(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException(what);
        Console.WriteLine("PASS " + what);
    }

    // A tiny classic-TIFF writer. Values that fit in four bytes stay in the
    // entry; longer ones are appended after the directory.
    sealed class Ent
    {
        public ushort Tag;
        public ushort Type;
        public uint Count;
        public byte[]? Inline;
        public byte[]? Extra;
        public uint? Pointer;
    }

    sealed class TiffBuilder
    {
        readonly MemoryStream output = new();
        readonly bool little;

        public TiffBuilder(bool little, ushort magic = 42)
        {
            this.little = little;
            output.Write(little ? "II"u8 : "MM"u8);
            WriteU16(magic);
            WriteU32(0);
        }

        public uint AddBlob(ReadOnlySpan<byte> bytes)
        {
            uint at = checked((uint)output.Position);
            output.Write(bytes);
            return at;
        }

        public Ent Num(ushort tag, ushort type, uint value)
        {
            byte[] bytes = type switch
            {
                Byte => [(byte)value],
                Short => U16((ushort)value),
                Long => U32(value),
                _ => throw new ArgumentException("bad numeric type", nameof(type))
            };
            return new Ent { Tag = tag, Type = type, Count = 1, Inline = bytes };
        }

        public Ent Text(ushort tag, string text)
        {
            var encoded = Encoding.UTF8.GetBytes(text);
            var bytes = new byte[encoded.Length + 1];
            encoded.CopyTo(bytes, 0);
            return new Ent
            {
                Tag = tag, Type = Ascii, Count = (uint)bytes.Length,
                Inline = bytes.Length <= 4 ? bytes : null,
                Extra = bytes.Length > 4 ? bytes : null
            };
        }

        public Ent Array(ushort tag, ushort type, params uint[] values)
        {
            using var buffer = new MemoryStream();
            foreach (uint value in values)
            {
                if (type == Short) buffer.Write(U16((ushort)value));
                else if (type is Long or 13) buffer.Write(U32(value));
                else throw new ArgumentException("bad array type", nameof(type));
            }
            var bytes = buffer.ToArray();
            return new Ent
            {
                Tag = tag, Type = type, Count = (uint)values.Length,
                Inline = bytes.Length <= 4 ? bytes : null,
                Extra = bytes.Length > 4 ? bytes : null
            };
        }

        // For vendor tags such as RW2 JpgFromRaw: count is a byte length and
        // the four-byte value field itself is a file offset.
        public Ent Offset(ushort tag, ushort type, uint count, uint pointer) =>
            new() { Tag = tag, Type = type, Count = count, Pointer = pointer };

        public uint AddIfd(List<Ent> entries, uint next = 0)
        {
            uint start = checked((uint)output.Position);
            int size = 2 + 12 * entries.Count + 4;
            uint extra = checked((uint)(start + size));
            WriteU16((ushort)entries.Count);
            var appended = new List<(long Field, byte[] Data)>();
            foreach (var entry in entries)
            {
                WriteU16(entry.Tag);
                WriteU16(entry.Type);
                WriteU32(entry.Count);
                long field = output.Position;
                if (entry.Pointer is uint pointer)
                {
                    WriteU32(pointer);
                }
                else if (entry.Extra is byte[] data)
                {
                    WriteU32(extra);
                    extra = checked(extra + (uint)data.Length);
                    appended.Add((field, data));
                }
                else
                {
                    var inline = entry.Inline ?? [];
                    if (inline.Length > 4) throw new InvalidOperationException("inline value is too long");
                    output.Write(inline);
                    output.Write(new byte[4 - inline.Length]);
                }
            }
            WriteU32(next);
            foreach (var (_, data) in appended) output.Write(data);
            return start;
        }

        public byte[] Finish(uint ifd0)
        {
            var result = output.ToArray();
            if (little) BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), ifd0);
            else BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), ifd0);
            return result;
        }

        byte[] U16(ushort value)
        {
            var bytes = new byte[2];
            if (little) BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
            else BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
            return bytes;
        }

        byte[] U32(uint value)
        {
            var bytes = new byte[4];
            if (little) BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            else BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return bytes;
        }

        void WriteU16(ushort value) => output.Write(U16(value));
        void WriteU32(uint value) => output.Write(U32(value));
    }

    // Repaint only the SOF dimensions so two copies rank differently while
    // keeping the project JPEG bytes intact.
    static byte[] Resize(byte[] jpeg, int width, int height)
    {
        var copy = (byte[])jpeg.Clone();
        for (int i = 2; i + 9 < copy.Length;)
        {
            if (copy[i] != 0xFF) { i++; continue; }
            byte marker = copy[i + 1];
            if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) { i += 2; continue; }
            if (marker is 0xDA or 0xD9) break;
            int length = (copy[i + 2] << 8) | copy[i + 3];
            if (length < 2) break;
            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                copy[i + 5] = (byte)(height >> 8);
                copy[i + 6] = (byte)height;
                copy[i + 7] = (byte)(width >> 8);
                copy[i + 8] = (byte)width;
                return copy;
            }
            i += 2 + length;
        }
        throw new InvalidOperationException("fixture has no baseline or progressive SOF");
    }

    // A complete lossless JPEG (SOF3) header, as found in CR2 sensor data.
    static byte[] LosslessJpeg() =>
    [
        0xFF, 0xD8, 0xFF, 0xC3, 0x00, 0x0B, 0x08, 0x00, 0x64,
        0x00, 0x64, 0x01, 0x01, 0x11, 0x00, 0xFF, 0xD9
    ];

    sealed class TrackingStream(byte[] data) : Stream
    {
        long position;
        public long TotalRead { get; private set; }
        public long MaxEnd { get; private set; }
        public bool Disposed { get; private set; }

        public override bool CanRead => !Disposed;
        public override bool CanSeek => !Disposed;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => position; set => position = value; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int count = (int)Math.Clamp(data.Length - position, 0, buffer.Length);
            if (count == 0) return 0;
            data.AsSpan((int)position, count).CopyTo(buffer);
            position += count;
            TotalRead += count;
            MaxEnd = Math.Max(MaxEnd, position);
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => position + offset,
                SeekOrigin.End => data.Length + offset,
                _ => throw new ArgumentException(null, nameof(origin))
            };
            if (target < 0) throw new IOException("negative seek");
            position = target;
            return position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
    }

    sealed class ForwardOnlyStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override int Read(Span<byte> buffer) => 0;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    public static byte[] WithDamagedPreview(byte[] jpeg)
    {
        var b = new TiffBuilder(true);
        // A frame header is enough to rank this candidate first, but it has
        // no scan data and cannot produce any pixels.
        byte[] broken = [0xff, 0xd8, 0xff, 0xc0, 0, 11, 8, 0x0f, 0xa0, 0x17, 0x70, 1, 1, 0x11, 0, 0xff, 0xd9];
        var first = b.AddBlob(broken);
        var good = b.AddBlob(jpeg);
        var next = b.AddIfd([b.Num(0x0201, Long, good), b.Num(0x0202, Long, (uint)jpeg.Length)]);
        return b.Finish(b.AddIfd([b.Num(0x0201, Long, first), b.Num(0x0202, Long, (uint)broken.Length)], next));
    }

    public static void Run(string fixture)
    {
        var jpeg = File.ReadAllBytes(fixture);
        Check(jpeg.Length > 100 && jpeg[0] == 0xFF && jpeg[1] == 0xD8 &&
              jpeg[^2] == 0xFF && jpeg[^1] == 0xD9, "fixture is a complete JPEG");
        var small = Resize(jpeg, 400, 300);

        foreach (uint photometric in new uint[] { 32803, 34892, 2, 6 })
        {
            var b = new TiffBuilder(true);
            uint main = b.AddBlob(jpeg), preview = b.AddBlob(small);
            uint sub = b.AddIfd([b.Num(0x0103, Short, 7), b.Num(0x0106, Short, photometric),
                b.Num(0x0111, Long, main), b.Num(0x0117, Long, (uint)jpeg.Length)]);
            uint first = b.AddIfd([b.Num(0x014a, Long, sub), b.Num(0x0201, Long, preview),
                                   b.Num(0x0202, Long, (uint)small.Length)]);
            var found = TiffPreview.Find(new MemoryStream(b.Finish(first)));
            Check(found?.Offset == (photometric is 2 or 6 ? main : preview),
                  $"JPEG strips respect photometric interpretation {photometric}");
        }
        {
            var b = new TiffBuilder(true);
            using var extended = new MemoryStream();
            extended.Write(jpeg.AsSpan(0, 2));
            for (int i = 0; i < 2; i++)
            {
                extended.Write([0xff, 0xe1, 0xa0, 2]);
                extended.Write(new byte[0xa000]);
            }
            extended.Write(jpeg.AsSpan(2));
            var offset = b.AddBlob(extended.ToArray());
            var first = b.AddIfd([b.Num(0x0201, Long, offset), b.Num(0x0202, Long, (uint)extended.Length)]);
            Check(TiffPreview.Find(new MemoryStream(b.Finish(first)))?.Offset == offset,
                  "JPEG frame after multiple large APP segments is located");
        }

        // Little-endian IFD0 with JPEGInterchangeFormat and an Exif sub-directory.
        {
            var b = new TiffBuilder(true);
            uint jpegAt = b.AddBlob(jpeg);
            uint exif = b.AddIfd(
            [
                b.Text(0x9003, "2024:05:06 07:08:09+08:00"),
                b.Text(0xA434, "XF 23mm F1.4 R")
            ]);
            uint ifd0 = b.AddIfd(
            [
                b.Text(0x010F, "FUJIFILM"),
                b.Text(0x0110, "X-T5"),
                b.Num(0x0112, Short, 6),
                b.Num(0x0100, Long, 1200),
                b.Num(0x0101, Long, 800),
                b.Num(0x8769, Long, exif),
                b.Num(0x0201, Long, jpegAt),
                b.Num(0x0202, Long, (uint)jpeg.Length)
            ]);
            using var stream = new MemoryStream(b.Finish(ifd0));
            stream.Position = 3;
            var found = TiffPreview.Find(stream);
            Check(found is not null, "little-endian JPEGInterchangeFormat preview is found");
            var value = found!;
            Check(value.Offset == jpegAt && value.Length == jpeg.Length,
                  "JPEGInterchangeFormat offset and length are returned");
            Check(value.Orientation == 6, "orientation is read from IFD0");
            Check(value.Camera == "X-T5", "camera model is read from IFD0");
            Check(value.Lens == "XF 23mm F1.4 R", "lens is read from the Exif IFD");
            Check(value.DateTaken == "2024.05.06 07:08:09", "DateTimeOriginal is normalized");
            Check(stream.Position == 3, "Find restores the caller's stream position");
            Check(stream.CanRead, "Find leaves the caller's stream open");
        }

        // Big-endian IFD0 with a single-strip JPEG, plus a smaller IFD1.
        {
            var b = new TiffBuilder(false);
            uint bigAt = b.AddBlob(jpeg);
            uint smallAt = b.AddBlob(small);
            uint ifd1 = b.AddIfd(
            [
                b.Num(0x0100, Long, 400),
                b.Num(0x0101, Long, 300),
                b.Num(0x0201, Long, smallAt),
                b.Num(0x0202, Long, (uint)small.Length)
            ]);
            uint ifd0 = b.AddIfd(
            [
                b.Num(0x0103, Short, 7),
                b.Num(0x0111, Long, bigAt),
                b.Num(0x0117, Long, (uint)jpeg.Length),
                b.Num(0x0100, Long, 1200),
                b.Num(0x0101, Long, 800),
                b.Text(0x010F, "NIKON CORPORATION"),
                b.Text(0x0110, "NIKON D850")
            ], next: ifd1);
            var value = TiffPreview.Find(new MemoryStream(b.Finish(ifd0)));
            Check(value is not null && value.Offset == bigAt && value.Length == jpeg.Length,
                  "big-endian single-strip JPEG wins over the IFD1 thumbnail");
            Check(value!.Orientation == 0, "missing orientation is reported as unknown");
            Check(value.Camera == "NIKON D850", "big-endian out-of-line text is decoded");
        }

        // Big-endian SubIFD preview, invalid SubIFD pointer first.
        {
            var b = new TiffBuilder(false);
            uint bigAt = b.AddBlob(jpeg);
            uint smallAt = b.AddBlob(small);
            uint sub = b.AddIfd(
            [
                b.Num(0x0100, Long, 1200),
                b.Num(0x0101, Long, 800),
                b.Num(0x0201, Long, bigAt),
                b.Num(0x0202, Long, (uint)jpeg.Length)
            ]);
            uint ifd0 = b.AddIfd(
            [
                b.Num(0x0112, Short, 8),
                b.Num(0x0100, Long, 400),
                b.Num(0x0101, Long, 300),
                b.Num(0x0201, Long, smallAt),
                b.Num(0x0202, Long, (uint)small.Length),
                b.Array(0x014A, 13, 0x7FFFFFF0, sub)
            ]);
            var value = TiffPreview.Find(new MemoryStream(b.Finish(ifd0)));
            Check(value is not null && value.Offset == bigAt, "valid SubIFD preview is preferred");
            Check(value!.Orientation == 8, "IFD0 orientation applies to a SubIFD preview");
        }

        // The first directory may be metadata only; the sibling chain still counts.
        {
            var b = new TiffBuilder(true);
            uint jpegAt = b.AddBlob(jpeg);
            uint ifd1 = b.AddIfd(
            [
                b.Num(0x0201, Long, jpegAt),
                b.Num(0x0202, Long, (uint)jpeg.Length)
            ]);
            uint ifd0 = b.AddIfd([b.Num(0x0112, Short, 3)], next: ifd1);
            var value = TiffPreview.Find(new MemoryStream(b.Finish(ifd0)));
            Check(value is not null && value.Offset == jpegAt && value.Orientation == 3,
                  "preview in a later IFD is found with IFD0 orientation");
        }

        // Standard TIFF, ORF and RW2 magic values, both byte orders.
        foreach (var (little, magic) in new[]
                 {
                     (true, (ushort)42), (false, (ushort)42),
                     (true, (ushort)0x4F52), (false, (ushort)0x4F52),
                     (true, (ushort)0x5352), (true, (ushort)0x0055)
                 })
        {
            var b = new TiffBuilder(little, magic);
            uint jpegAt = b.AddBlob(jpeg);
            uint ifd0 = b.AddIfd(
            [
                b.Num(0x0201, Long, jpegAt),
                b.Num(0x0202, Long, (uint)jpeg.Length)
            ]);
            var value = TiffPreview.Find(new MemoryStream(b.Finish(ifd0)));
            Check(value is not null && value.Offset == jpegAt && value.Length == jpeg.Length,
                  $"TIFF magic 0x{magic:X4} ({(little ? "LE" : "BE")}) is accepted");
        }

        // Panasonic RW2 uses JpgFromRaw / JpgFromRaw2 instead of strip tags.
        {
            var b = new TiffBuilder(true, 0x0055);
            uint smallAt = b.AddBlob(small);
            uint bigAt = b.AddBlob(jpeg);
            uint ifd0 = b.AddIfd(
            [
                b.Offset(0x0127, Undefined, (uint)small.Length, smallAt),
                b.Offset(0x002E, Undefined, (uint)jpeg.Length, bigAt),
                b.Num(0x0103, Short, 6),
                b.Num(0x0111, Long, 0xFFFFFFFF),
                b.Num(0x0117, Long, 0),
                b.Text(0x0110, "DC-GX7")
            ]);
            var value = TiffPreview.Find(new MemoryStream(b.Finish(ifd0)));
            Check(value is not null && value.Offset == bigAt && value.Length == jpeg.Length,
                  "RW2 JpgFromRaw uses byte counts and prefers the larger preview");
            Check(value!.Camera == "DC-GX7", "RW2 camera model is reported");
        }

        // Lossless JPEG sensor data must never be offered as a preview.
        {
            var lossless = LosslessJpeg();
            var b = new TiffBuilder(true);
            uint rawAt = b.AddBlob(lossless);
            uint ifd0 = b.AddIfd(
            [
                b.Num(0x0103, Short, 6),
                b.Num(0x0111, Long, rawAt),
                b.Num(0x0117, Long, (uint)lossless.Length)
            ]);
            Check(TiffPreview.Find(new MemoryStream(b.Finish(ifd0))) is null,
                  "SOF3 lossless sensor strip is rejected");

            var b2 = new TiffBuilder(true);
            uint jpegAt = b2.AddBlob(jpeg);
            uint raw2 = b2.AddBlob(lossless);
            uint ifd2 = b2.AddIfd(
            [
                b2.Num(0x0201, Long, jpegAt),
                b2.Num(0x0202, Long, (uint)jpeg.Length),
                b2.Num(0x0103, Short, 6),
                b2.Num(0x0111, Long, raw2),
                b2.Num(0x0117, Long, (uint)lossless.Length)
            ]);
            var value = TiffPreview.Find(new MemoryStream(b2.Finish(ifd2)));
            Check(value is not null && value.Offset == jpegAt,
                  "standard JPEG wins when a lossless strip is also present");
        }

        // Compression 7 with more than one strip is not a usable JPEG stream.
        {
            var b = new TiffBuilder(true);
            uint jpegAt = b.AddBlob(jpeg);
            uint ifd0 = b.AddIfd(
            [
                b.Num(0x0103, Short, 7),
                b.Array(0x0111, Long, jpegAt, jpegAt),
                b.Array(0x0117, Long, (uint)(jpeg.Length / 2), (uint)(jpeg.Length / 2))
            ]);
            Check(TiffPreview.Find(new MemoryStream(b.Finish(ifd0))) is null,
                  "multi-strip JPEG is not treated as one preview");
        }

        // Equal embedded bytes are ranked by the directory's declared size.
        {
            var b = new TiffBuilder(true);
            uint firstAt = b.AddBlob(jpeg);
            uint secondAt = b.AddBlob(jpeg);
            uint ifd1 = b.AddIfd(
            [
                b.Num(0x0100, Long, 1200),
                b.Num(0x0101, Long, 800),
                b.Num(0x0201, Long, secondAt),
                b.Num(0x0202, Long, (uint)jpeg.Length)
            ]);
            uint ifd0 = b.AddIfd(
            [
                b.Num(0x0100, Long, 600),
                b.Num(0x0101, Long, 400),
                b.Num(0x0201, Long, firstAt),
                b.Num(0x0202, Long, (uint)jpeg.Length)
            ], next: ifd1);
            var value = TiffPreview.Find(new MemoryStream(b.Finish(ifd0)));
            Check(value is not null && value.Offset == secondAt,
                  "equal JPEG payloads are ranked by declared dimensions");
        }

        // Metadata fallbacks: model -> make, invalid original date -> digitized.
        {
            var b = new TiffBuilder(true);
            uint jpegAt = b.AddBlob(jpeg);
            uint exif = b.AddIfd(
            [
                b.Text(0x9003, "0000:00:00 00:00:00"),
                b.Text(0x9004, "2023:12:31 23:59:58")
            ]);
            uint ifd0 = b.AddIfd(
            [
                b.Text(0x010F, "OLYMPUS IMAGING CORP."),
                b.Text(0x0110, ""),
                b.Num(0x8769, Long, exif),
                b.Num(0x0201, Long, jpegAt),
                b.Num(0x0202, Long, (uint)jpeg.Length)
            ]);
            var value = TiffPreview.Find(new MemoryStream(b.Finish(ifd0)));
            Check(value is not null && value.Camera == "OLYMPUS IMAGING CORP.",
                  "blank model falls back to Make");
            Check(value!.DateTaken == "2023.12.31 23:59:58",
                  "invalid DateTimeOriginal falls back to DateTimeDigitized");
            Check(value.Orientation == 0 && value.Lens is null, "missing orientation and lens stay empty");

            var c = new TiffBuilder(true);
            uint at = c.AddBlob(jpeg);
            uint plain = c.AddIfd(
            [
                c.Text(0x0132, "2022:01:02 03:04:05"),
                c.Num(0x0201, Long, at),
                c.Num(0x0202, Long, (uint)jpeg.Length)
            ]);
            var generic = TiffPreview.Find(new MemoryStream(c.Finish(plain)));
            Check(generic?.DateTaken == "2022.01.02 03:04:05",
                  "IFD0 DateTime is the final date fallback");
        }

        // Malformed and hostile directories fail closed without allocating large buffers.
        {
            Check(TiffPreview.Find(new MemoryStream("not a tiff image"u8.ToArray())) is null,
                  "non-TIFF data is rejected");
            Check(TiffPreview.Find(new MemoryStream("II*\0"u8.ToArray())) is null,
                  "truncated TIFF header is rejected");
            var wrongMagic = new TiffBuilder(true, 43);
            uint at = wrongMagic.AddBlob(jpeg);
            uint ifd = wrongMagic.AddIfd([wrongMagic.Num(0x0201, Long, at),
                                          wrongMagic.Num(0x0202, Long, (uint)jpeg.Length)]);
            Check(TiffPreview.Find(new MemoryStream(wrongMagic.Finish(ifd))) is null,
                  "BigTIFF magic 43 is rejected");
            var badOrder = wrongMagic.Finish(ifd);
            badOrder[0] = (byte)'X';
            Check(TiffPreview.Find(new MemoryStream(badOrder)) is null,
                  "unknown byte order is rejected");

            var b = new TiffBuilder(true);
            uint jpegAt = b.AddBlob(jpeg);
            uint ifd0 = b.AddIfd([b.Num(0x0201, Long, jpegAt),
                                  b.Num(0x0202, Long, (uint)jpeg.Length)]);
            var valid = b.Finish(ifd0);

            Check(TiffPreview.Find(new MemoryStream(b.Finish(0))) is null,
                  "IFD0 offset zero is rejected");
            Check(TiffPreview.Find(new MemoryStream(b.Finish(0x7FFFFFF0))) is null,
                  "IFD0 offset past EOF is rejected");
            Check(TiffPreview.Find(new MemoryStream(valid[..10])) is null,
                  "truncated IFD is rejected");

            var hugeCount = (byte[])valid.Clone();
            BinaryPrimitives.WriteUInt16LittleEndian(hugeCount.AsSpan((int)ifd0), 0xFFFF);
            Check(TiffPreview.Find(new MemoryStream(hugeCount)) is null,
                  "oversized IFD entry count is rejected");

            var badOffset = new TiffBuilder(true);
            uint good = badOffset.AddBlob(jpeg);
            uint badIfd = badOffset.AddIfd(
            [
                badOffset.Num(0x0201, Long, 0xFFFFFFF0),
                badOffset.Num(0x0202, Long, (uint)jpeg.Length)
            ]);
            Check(TiffPreview.Find(new MemoryStream(badOffset.Finish(badIfd))) is null,
                  "preview offset past EOF is rejected");

            var badLength = new TiffBuilder(true);
            uint lengthAt = badLength.AddBlob(jpeg);
            uint lengthIfd = badLength.AddIfd(
            [
                badLength.Num(0x0201, Long, lengthAt),
                badLength.Num(0x0202, Long, (uint)jpeg.Length + 1_000_000)
            ]);
            Check(TiffPreview.Find(new MemoryStream(badLength.Finish(lengthIfd))) is null,
                  "preview length past EOF is rejected");

            var zero = new TiffBuilder(true);
            uint zeroAt = zero.AddBlob(jpeg);
            uint zeroIfd = zero.AddIfd([zero.Num(0x0201, Long, zeroAt), zero.Num(0x0202, Long, 0)]);
            Check(TiffPreview.Find(new MemoryStream(zero.Finish(zeroIfd))) is null,
                  "zero preview length is rejected");

            var headerAt = new TiffBuilder(true);
            uint headerIfd = headerAt.AddIfd([headerAt.Num(0x0201, Long, 0),
                                               headerAt.Num(0x0202, Long, 4)]);
            Check(TiffPreview.Find(new MemoryStream(headerAt.Finish(headerIfd))) is null,
                  "preview pointing into the header is rejected");

            var noJpeg = new TiffBuilder(true);
            uint textAt = noJpeg.AddBlob("plain text"u8.ToArray());
            uint textIfd = noJpeg.AddIfd([noJpeg.Num(0x0201, Long, textAt),
                                           noJpeg.Num(0x0202, Long, 10)]);
            Check(TiffPreview.Find(new MemoryStream(noJpeg.Finish(textIfd))) is null,
                  "non-JPEG preview payload is rejected");

            // A self-referencing next pointer must not loop forever.
            var loop = new TiffBuilder(true);
            uint loopAt = loop.AddBlob(jpeg);
            uint loopIfd = loop.AddIfd([loop.Num(0x0201, Long, loopAt),
                                        loop.Num(0x0202, Long, (uint)jpeg.Length)]);
            var looping = loop.Finish(loopIfd);
            BinaryPrimitives.WriteUInt32LittleEndian(
                looping.AsSpan((int)(loopIfd + 2 + 12 * 2)), loopIfd);
            var looped = TiffPreview.Find(new MemoryStream(looping));
            Check(looped is not null && looped.Offset == loopAt,
                  "self-referencing IFD chain terminates and still finds the preview");

            Check(TiffPreview.Find(new ForwardOnlyStream()) is null,
                  "non-seekable stream is rejected");
            Check(TiffPreview.Find(null!) is null, "null stream is rejected");
        }

        // Directory reads are block-based and never sweep the raw tail.
        {
            var b = new TiffBuilder(true);
            uint jpegAt = b.AddBlob(jpeg);
            uint ifd0 = b.AddIfd([b.Num(0x0201, Long, jpegAt),
                                  b.Num(0x0202, Long, (uint)jpeg.Length)]);
            var tiff = b.Finish(ifd0);
            var poisoned = new byte[tiff.Length + 4 * 1024 * 1024];
            tiff.CopyTo(poisoned, 0);
            poisoned.AsSpan(tiff.Length).Fill(0xAB);
            var tracking = new TrackingStream(poisoned);
            var value = TiffPreview.Find(tracking);
            Check(value is not null && value.Offset == jpegAt, "preview in a file with a raw tail is found");
            // One directory block plus at most a few preview-header blocks.
            Check(tracking.TotalRead <= 512 * 1024 &&
                  tracking.MaxEnd <= tiff.Length + 64 * 1024,
                  "Find reads directory/picture blocks instead of the whole file");
            Check(!tracking.Disposed && tracking.CanRead, "Find never disposes the caller's stream");
        }

        Console.WriteLine("PASS TIFF preview");
    }
}
