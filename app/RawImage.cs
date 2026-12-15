using System.IO;
using System.Runtime.InteropServices;

namespace PhotoDesk;

// Only offsets are persisted, so a cold preview need not walk the file again.
// Opening the slice still requires the original, version-checked file handle.
internal sealed record PreviewRegion(long Offset, int Length)
{
    public PreviewSlice Open(Stream source) => new(source, Offset, Length);
}

internal sealed record RawJpeg(long Offset, int Length, int Orientation = 0, string? Camera = null,
                               string? Lens = null, string? DateTaken = null, GeoPoint? Location = null);

internal static class RawImage
{
    internal static bool CodecError(Exception error) => error is NotSupportedException or FormatException or
        InvalidDataException or ArgumentException or COMException or InvalidOperationException;

    static Details Embedded(Stream stream, Stamp stamp, RawJpeg jpeg)
    {
        var region = new PreviewRegion(jpeg.Offset, jpeg.Length);
        using var view = region.Open(stream);
        var info = Imaging.ReadInfo(view, stamp);
        // TIFF-based cameras often keep the orientation in the outer IFD.
        // Use one orientation for both dimensions and rendering.
        int orientation = jpeg.Orientation is >= 1 and <= 8 ? jpeg.Orientation : info.Orientation;
        bool swap = (orientation >= 5) != (info.Orientation >= 5);
        return info with
        {
            Preview = region,
            Width = swap ? info.Height : info.Width, Height = swap ? info.Width : info.Height,
            Orientation = orientation,
            Camera = info.Camera ?? jpeg.Camera,
            Lens = info.Lens ?? jpeg.Lens,
            Location = jpeg.Location ?? info.Location,
            Date = info.FromExif ? info.Date : jpeg.DateTaken ?? info.Date,
            FromExif = info.FromExif || jpeg.DateTaken != null
        };
    }

    public static Details ReadInfo(Stream stream, Stamp stamp, string path) =>
        Sources(stream, stamp, path).First();

    // Read only as far as the first usable source. Pixel decoding may discover
    // damage after a valid header, in which case skip that region and retry.
    internal static IEnumerable<Details> Sources(Stream stream, Stamp stamp, string path,
                                                 PreviewRegion? failed = null)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        IReadOnlyList<RawJpeg> candidates = ext switch
        {
            ".raf" => RafPreview.Find(stream) is { } raf ? [raf] : [],
            ".cr3" => [],
            _ => TiffPreview.FindAll(stream)
        };

        Details? small = null;
        foreach (var jpeg in candidates.Take(4))
        {
            if (failed?.Offset == jpeg.Offset && failed.Length == jpeg.Length) continue;
            Details embedded;
            try { embedded = Embedded(stream, stamp, jpeg); }
            catch (Exception ex) when (CodecError(ex)) { continue; }

            if (Math.Max(embedded.Width, embedded.Height) >= 512)
                yield return embedded;
            else
                small ??= embedded;
        }

        // Prefer the system codec over enlarging a tiny EXIF thumbnail.
        stream.Position = 0;
        Details? system = null;
        try { system = Imaging.ReadInfo(stream, stamp, ext); }
        catch (Exception ex) when (CodecError(ex))
        {
            if (small == null)
                throw new InvalidDataException("无法读取 RAW。请检查文件是否完整，或安装、更新 Windows RAW 图像扩展后按 F5。", ex);
        }
        if (system != null) yield return system;
        if (small != null) yield return small;
    }
}
