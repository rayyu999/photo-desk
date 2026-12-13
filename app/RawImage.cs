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
                               string? Lens = null, string? DateTaken = null);

internal static class RawImage
{
    static bool CodecError(Exception error) => error is NotSupportedException or FormatException or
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
            Date = info.FromExif ? info.Date : jpeg.DateTaken ?? info.Date,
            FromExif = info.FromExif || jpeg.DateTaken != null
        };
    }

    public static Details ReadInfo(Stream stream, Stamp stamp, string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        Details? small = null;
        var jpeg = ext switch
        {
            ".raf" => RafPreview.Find(stream),
            ".cr3" => null,
            _ => TiffPreview.Find(stream)
        };
        if (jpeg != null)
        {
            try
            {
                small = Embedded(stream, stamp, jpeg);
                // Some cameras store only a tiny EXIF thumbnail. Prefer a system
                // decode over enlarging it, retaining it if no codec exists.
                if (Math.Max(small.Width, small.Height) >= 512) return small;
            }
            catch (Exception ex) when (CodecError(ex)) { }
        }

        stream.Position = 0;
        try { return Imaging.ReadInfo(stream, stamp, ext); }
        catch (Exception ex) when (CodecError(ex))
        {
            if (small != null) return small;
            throw new InvalidDataException("无法读取 RAW。请检查文件是否完整，或安装、更新 Windows RAW 图像扩展后按 F5。", ex);
        }
    }
}
