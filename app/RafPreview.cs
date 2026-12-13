using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace PhotoDesk;

// Locates the camera-embedded JPEG in a Fujifilm RAF without reading the raw data.
// The header is documented at https://libopenraw.pages.freedesktop.org/formats/raf/.
internal static class RafPreview
{
    // The directory ends after the CFA length. Extra fields before the JPEG
    // are optional, so let the offset in the file decide where it starts.
    const int HeaderSize = 108;
    const int CameraOffset = 28;
    const int CameraLength = 32;
    const int JpegOffset = 84;
    const int JpegLength = 88;

    public static RawJpeg? Find(Stream input)
    {
        if (input is null || !input.CanRead || !input.CanSeek) return null;

        long origin;
        try { origin = input.Position; }
        catch (Exception ex) when (IsStreamFailure(ex)) { return null; }

        try
        {
            long total = input.Length;
            if (total < HeaderSize) return null;

            var header = new byte[HeaderSize];
            input.Position = 0;
            if (!ReadExactly(input, header)) return null;
            if (!header.AsSpan(0, 16).SequenceEqual("FUJIFILMCCD-RAW "u8)) return null;

            long offset = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(JpegOffset));
            long length = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(JpegLength));

            // The slice takes an int length, and a real embedded JPEG is far smaller.
            if (length < 2 || length > int.MaxValue) return null;
            if (offset < HeaderSize || offset > total || length > total - offset) return null;

            var soi = new byte[2];
            input.Position = offset;
            if (!ReadExactly(input, soi) || soi[0] != 0xFF || soi[1] != 0xD8) return null;

            return new RawJpeg(offset, (int)length, Camera: ReadCamera(header));
        }
        catch (Exception ex) when (IsStreamFailure(ex))
        {
            return null;
        }
        finally
        {
            // Finding a preview must not disturb the caller's own cursor.
            try { input.Position = origin; }
            catch (Exception ex) when (IsStreamFailure(ex)) { }
        }
    }

    static bool ReadExactly(Stream input, Span<byte> buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int count = input.Read(buffer[read..]);
            if (count <= 0) return false;
            read += count;
        }
        return true;
    }

    // 32 NUL-terminated bytes; absent or non-printable values are not reported.
    static string? ReadCamera(ReadOnlySpan<byte> header)
    {
        var field = header.Slice(CameraOffset, CameraLength);
        int end = field.IndexOf((byte)0);
        if (end < 0) end = field.Length;
        var bytes = field[..end];
        foreach (byte value in bytes)
            if (value < 0x20 || value > 0x7E) return null;
        var camera = Encoding.ASCII.GetString(bytes).Trim();
        return camera.Length == 0 ? null : camera;
    }

    static bool IsStreamFailure(Exception ex) =>
        ex is IOException or NotSupportedException or ObjectDisposedException or ArgumentException;
}
