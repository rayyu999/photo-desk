using System.IO;

namespace PhotoDesk;

// A bounded, read-only window over an already verified stream. WPF's JPEG
// decoder seeks and reads through it while the caller keeps ownership of the
// source, so a RAF preview never needs a temporary copy of the original.
internal sealed class PreviewSlice : Stream
{
    readonly Stream source;
    readonly long offset;
    readonly long length;
    readonly object gate = new();
    long position;
    bool disposed;

    public PreviewSlice(Stream source, long offset, int length)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead) throw new ArgumentException("源流必须可读", nameof(source));
        if (!source.CanSeek) throw new ArgumentException("源流必须可定位", nameof(source));
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset), "偏移不能为负");
        if (length < 0) throw new ArgumentOutOfRangeException(nameof(length), "长度不能为负");

        long available;
        try { available = source.Length; }
        catch (NotSupportedException) { throw new ArgumentException("源流必须提供长度", nameof(source)); }
        if (offset > available) throw new ArgumentOutOfRangeException(nameof(offset), "偏移超出源流");
        if (length > available - offset) throw new ArgumentOutOfRangeException(nameof(length), "预览区间超出源流");

        this.source = source;
        this.offset = offset;
        this.length = length;
    }

    public override bool CanRead => !disposed;
    public override bool CanSeek => !disposed;
    public override bool CanWrite => false;

    public override long Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return length;
        }
    }

    public override long Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return position;
        }
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadCore(buffer.AsSpan(offset, count));
    }

    public override int Read(Span<byte> buffer) => ReadCore(buffer);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return ValueTask.FromCanceled<int>(cancellationToken);
        try { return ValueTask.FromResult(ReadCore(buffer.Span)); }
        catch (Exception ex) { return ValueTask.FromException<int>(ex); }
    }

    int ReadCore(Span<byte> buffer)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            int count = (int)Math.Min(buffer.Length, length - position);
            if (count <= 0) return 0;
            long start = offset + position;
            if (source.Position != start) source.Position = start;
            int read = source.Read(buffer[..count]);
            position += read;
            return read;
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        lock (gate) return SeekCore(offset, origin);
    }

    long SeekCore(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        long target;
        try
        {
            target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => checked(position + offset),
                SeekOrigin.End => checked(length + offset),
                _ => throw new ArgumentException("无效的定位基准", nameof(origin))
            };
        }
        catch (OverflowException)
        {
            throw new IOException("定位超出预览范围");
        }
        if (target < 0 || target > length) throw new IOException("定位超出预览范围");
        position = target;
        return position;
    }

    public override void Flush() { }

    public override void SetLength(long value) => throw new NotSupportedException("预览区间不可调整长度");

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("预览区间只读");

    // Closing the window leaves the caller's stream open for other readers.
    protected override void Dispose(bool disposing)
    {
        disposed = true;
        base.Dispose(disposing);
    }
}
