using System.Buffers.Binary;
using System.IO;
using System.Text;
using PhotoDesk;

internal static class RafPreviewTests
{
    const int HeaderSize = 108;

    static void Check(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException(what);
        Console.WriteLine("PASS " + what);
    }

    static T Throws<T>(Action action, string what) where T : Exception
    {
        try { action(); }
        catch (T ex) { Console.WriteLine("PASS " + what); return ex; }
        catch (Exception ex) { throw new Exception(what + " threw " + ex.GetType().Name, ex); }
        throw new Exception(what + " did not throw");
    }

    // The camera string occupies 32 NUL-terminated bytes at offset 28.
    static byte[] Build(byte[] jpeg, long offset, long length, string? camera = "X-T5",
                        int size = 400_000, string magic = "FUJIFILMCCD-RAW ")
    {
        var data = new byte[size];
        var signature = Encoding.ASCII.GetBytes(magic);
        Array.Copy(signature, 0, data, 0, Math.Min(signature.Length, size));
        if (camera is not null && size >= 60)
        {
            var bytes = Encoding.ASCII.GetBytes(camera);
            Array.Copy(bytes, 0, data, 28, Math.Min(bytes.Length, 32));
        }
        if (size >= 92)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(84), checked((uint)offset));
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(88), checked((uint)length));
        }
        if (offset >= HeaderSize && (long)offset + jpeg.Length <= size)
            jpeg.CopyTo(data, checked((int)offset));
        // Poison the tail so an accidental full read is visible in the accounting test.
        long tail = Math.Min(size, Math.Max(HeaderSize, offset + jpeg.Length));
        if (tail < size) data.AsSpan((int)tail).Fill(0xAB);
        return data;
    }

    // A seekable in-memory file that only tolerates reads inside the allowed range.
    sealed class BoundedStream(byte[] data, long start, long end) : Stream
    {
        long position;
        public long TotalRead { get; private set; }
        public long MaxEnd { get; private set; }
        public int Repositions { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position
        {
            get => position;
            set
            {
                if (value < 0) throw new IOException("negative position");
                Repositions++;
                position = value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0) return 0;
            if (position < start || position + buffer.Length > end)
                throw new InvalidOperationException($"read outside allowed range at {position} for {buffer.Length}");
            int count = (int)Math.Min(buffer.Length, end - position);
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
    }

    sealed class ForwardOnlyStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    public static void Run(string fixture)
    {
        var jpeg = File.ReadAllBytes(fixture);
        Check(jpeg.Length > 4 && jpeg[0] == 0xFF && jpeg[1] == 0xD8 && jpeg[^2] == 0xFF && jpeg[^1] == 0xD9,
              "fixture is a complete JPEG");

        // A valid container points at the embedded JPEG and exposes the camera string.
        const long Offset = 4096;
        var valid = Build(jpeg, Offset, jpeg.Length, "X-T5", size: 4096 + jpeg.Length + 20000);
        var tracking = new BoundedStream(valid, 0, valid.Length);
        var startPosition = tracking.Position;
        var found = RafPreview.Find(tracking);
        Check(found is { Camera: "X-T5", Orientation: 0, Lens: null, DateTaken: null } &&
              found.Offset == Offset && found.Length == jpeg.Length,
              "valid RAF returns the embedded JPEG, camera and default metadata");
        Check(tracking.Position == startPosition, "Find restores the caller's stream position");
        Check(tracking.TotalRead <= HeaderSize + 2 && tracking.MaxEnd <= Offset + 2,
              "Find reads only the header and SOI, never the raw tail");

        // Header variants: empty or full-width camera strings are handled without overrun.
        var noCamera = RafPreview.Find(new MemoryStream(Build(jpeg, Offset, jpeg.Length, null)));
        Check(noCamera is { Camera: null }, "blank camera field stays null");
        var fullCamera = new string('C', 32);
        var wide = RafPreview.Find(new MemoryStream(Build(jpeg, Offset, jpeg.Length, fullCamera)));
        Check(wide?.Camera == fullCamera, "32-byte camera string without NUL is accepted");
        var jpegAtHeader = RafPreview.Find(new MemoryStream(Build(jpeg, HeaderSize, jpeg.Length, "X-T5",
                                                                   size: HeaderSize + jpeg.Length + 100)));
        Check(jpegAtHeader is { Offset: HeaderSize } && jpegAtHeader.Length == jpeg.Length,
              "JPEG may start immediately after the header");

        // Illegal signatures, pointers, lengths and truncation all fail closed.
        Check(RafPreview.Find(new MemoryStream(Build(jpeg, Offset, jpeg.Length, magic: "FUJIFILMCCD-RAW\0"))) == null,
              "missing trailing space in signature is rejected");
        Check(RafPreview.Find(new MemoryStream(Build(jpeg, Offset, jpeg.Length, magic: "FUJIFILMCCD-RAX "))) == null,
              "wrong signature is rejected");
        Check(RafPreview.Find(new MemoryStream(Build(jpeg, 64, jpeg.Length))) == null,
              "offset inside the header is rejected");
        Check(RafPreview.Find(new MemoryStream(Build(jpeg, 500_000, jpeg.Length, size: 1000))) == null,
              "offset beyond EOF is rejected");
        Check(RafPreview.Find(new MemoryStream(Build(jpeg, Offset, jpeg.Length, size: 4096 + jpeg.Length - 1))) == null,
              "length past EOF is rejected");
        Check(RafPreview.Find(new MemoryStream(Build(jpeg, 4096, 0))) == null, "zero-length JPEG is rejected");
        Check(RafPreview.Find(new MemoryStream(Build(jpeg, 4096, 1))) == null, "one-byte JPEG is rejected");
        Check(RafPreview.Find(new MemoryStream(Build(jpeg, uint.MaxValue, 2, size: 1000))) == null,
              "overflowing offset and length are rejected");
        var truncatedHeader = Build(jpeg, Offset, jpeg.Length)[..100];
        Check(RafPreview.Find(new MemoryStream(truncatedHeader)) == null, "truncated header is rejected");
        var badSoi = Build(jpeg, Offset, jpeg.Length);
        badSoi[Offset] = 0xFF;
        badSoi[Offset + 1] = 0xD9;
        Check(RafPreview.Find(new MemoryStream(badSoi)) == null, "non-JPEG payload is rejected");
        Check(RafPreview.Find(new ForwardOnlyStream()) == null, "non-seekable stream is rejected");
        Check(RafPreview.Find(null!) == null, "null stream is rejected");

        // The slice exposes exactly the located JPEG and keeps the source alive.
        var source = new BoundedStream(valid, Offset, Offset + jpeg.Length);
        var slice = new PreviewSlice(source, Offset, jpeg.Length);
        Check(slice.CanRead && slice.CanSeek && !slice.CanWrite && slice.Length == jpeg.Length && slice.Position == 0,
              "slice advertises read-only seekable JPEG bounds");
        var copy = new byte[jpeg.Length];
        int read = 0;
        while (read < copy.Length)
        {
            int n = slice.Read(copy, read, Math.Min(997, copy.Length - read));
            if (n == 0) break;
            read += n;
        }
        Check(read == jpeg.Length && copy.SequenceEqual(jpeg), "slice streams the exact JPEG in chunks");
        Check(source.Repositions == 1, "sequential JPEG reads do not repeatedly seek the same source");
        Check(slice.Position == jpeg.Length && slice.Read(copy, 0, copy.Length) == 0,
              "slice returns EOF without touching the source beyond its bounds");
        Check(source.Position == Offset + jpeg.Length, "slice never leaves the source outside its range");

        slice.Seek(-1, SeekOrigin.End);
        Check(slice.ReadByte() == 0xD9 && slice.ReadByte() == -1, "slice supports Seek from End and byte reads");
        slice.Position = 2;
        Check(slice.ReadByte() == jpeg[2], "slice supports absolute positioning");

        // Reading near the end clamps the request before it reaches the source.
        slice.Position = jpeg.Length - 3;
        var tail = new byte[64];
        Check(slice.Read(tail, 0, tail.Length) == 3 && tail.AsSpan(0, 3).SequenceEqual(jpeg.AsSpan(jpeg.Length - 3)),
              "slice clamps oversized reads to its remaining length");
        Throws<IOException>(() => slice.Seek(1, SeekOrigin.End), "slice rejects seeking past its end");
        Throws<IOException>(() => slice.Seek(-1, SeekOrigin.Begin), "slice rejects seeking before its start");
        Throws<NotSupportedException>(() => slice.WriteByte(1), "slice rejects writes");
        Throws<NotSupportedException>(() => slice.SetLength(1), "slice rejects length changes");
        Throws<ArgumentOutOfRangeException>(() => new PreviewSlice(source, -1, 1), "negative slice offset is rejected");
        Throws<ArgumentOutOfRangeException>(() => new PreviewSlice(source, 0, -1), "negative slice length is rejected");
        Throws<ArgumentOutOfRangeException>(() => new PreviewSlice(source, 0, (int)source.Length + 1),
                                           "slice range past EOF is rejected");

        slice.Dispose();
        Throws<ObjectDisposedException>(() => slice.ReadByte(), "disposed slice rejects reads");
        source.Position = Offset;
        Check(source.ReadByte() == 0xFF && source.Position == Offset + 1, "disposing a slice leaves the source open");

        // Async reads follow the same bounds.
        using var asyncSource = new BoundedStream(valid, Offset, Offset + jpeg.Length);
        using var asyncSlice = new PreviewSlice(asyncSource, Offset, jpeg.Length);
        var first = new byte[16];
        Check(asyncSlice.ReadAsync(first, 0, first.Length).GetAwaiter().GetResult() == 16 &&
              first.AsSpan().SequenceEqual(jpeg.AsSpan(0, 16)), "slice supports async reads");

        Console.WriteLine("PASS RAF preview and preview slice");
    }
}
