using System.IO;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhotoDesk;

internal sealed record FrameOptions([property: JsonRequired] int Size, int Margin, int Border, string Background,
                                    string BorderAt, string Format, int? Quality = null,
                                    string FrameMode = "classic", string FilmStock = "auto",
                                    string FilmFallback = "kodak-portra-400", string FilmMount = "mounted",
                                    string FilmNumbers = "auto", int FilmStart = 14, bool FilmNotch = false)
{
    // Zero means keep the decoded photo at 1:1, with a different square for each file.
    public bool Original => Size == 0;
    public bool IsFilm => FrameMode == "film";
    public int Stroke => !IsFilm && Background == "white" ? Border : 0;

    public int CanvasSize(int longEdge)
    {
        if (!Original) return Size;
        // The margin is a percentage of the final square. Round just the gap
        // so the extra space on both sides is identical, even for an odd edge.
        long framed = (long)longEdge + 2 * Stroke;
        int denominator = 100 - 2 * Margin;
        long gap = (framed * Margin + denominator / 2) / denominator;
        long size = framed + 2 * gap;
        if (longEdge <= 0 || size > 12247) // floor(sqrt(150,000,000)), same pixel limit as the decoder
            throw new IOException("原图画布过大，请减小边距或选择固定尺寸");
        return (int)size;
    }

    public void Validate()
    {
        if (Size is not (0 or 1080 or 2048 or 4096) || Margin is < 0 or > 25 || Border is < 0 or > 80 ||
            Quality is < 60 or > 100 ||
            Background is not ("white" or "black") || BorderAt is not ("photo" or "canvas") ||
            Format is not ("jpg" or "png") ||
            FrameMode is not ("classic" or "film") ||
            FilmMount is not ("mounted" or "raw") ||
            FilmNumbers is not ("auto" or "hide") ||
            FilmStart is < 0 or > 99)
            throw new InvalidOperationException("无效的相框设置，请重新选择");
        if (IsFilm)
        {
            if ((FilmStock != "auto" && FilmCatalog.FindById(FilmStock) == null) ||
                FilmCatalog.FindById(FilmFallback) == null)
                throw new InvalidOperationException("无效的胶片边框型号，请重新选择");
        }
    }
}

internal sealed class FrameDirectoryException(Exception cause) : IOException(cause.Message, cause);

internal static class FrameExport
{
    // Temporary inputs have no catalog entry and never use the persistent cache.
    public static Photo Open(string path, string home)
    {
        path = LocalFile.NormalizeRoot(path);
        if (!LocalFile.Supported(path) || LocalFile.InCache(path, PreviewCache.DirectoryFor(home)))
            throw new IOException("请选择 JPEG、PNG 或相机 RAW 原图");
        LocalFile.CheckPath(path);
        var file = Scan.Read(path, null);
        return new Photo("frame-" + Guid.NewGuid().ToString("N"), path, file.Stamp, file.Info, "1");
    }

    public static string Destination(string directory, string home)
    {
        var folder = LocalFile.Prepare(new Folder(directory, false));
        if (LocalFile.InCache(folder.Path, PreviewCache.DirectoryFor(home)))
            throw new IOException("请选择预览缓存以外的导出文件夹");
        return folder.Path;
    }

    static BitmapSource Compose(Photo photo, FrameOptions options, CancellationToken cancel)
    {
        const uint black = 0xff000000, white = 0xffffffff;
        int longest = Math.Max(photo.Info.Width, photo.Info.Height);
        int size = options.CanvasSize(longest), border = options.Stroke;
        int edge = options.Original ? longest : size - 2 * ((size * options.Margin + 50) / 100 + border);
        var source = options.Original ? Imaging.LoadOriginal(photo) : Imaging.Load(photo, edge, fit: true);
        int w = source.PixelWidth, h = source.PixelHeight;
        if (Math.Max(w, h) != edge) throw new IOException("无法按所选尺寸缩放图片");
        int x = (size - w) / 2, y = (size - h) / 2;
        bool light = options.Background == "white";
        // Write strips into the output bitmap to avoid allocating a second
        // full square (hundreds of megabytes for a camera original).
        var canvas = new WriteableBitmap(size, size, 96, 96, PixelFormats.Bgra32, null);
        const int rows = 128;
        var pixels = new uint[size * Math.Min(rows, size)];
        var image = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        bool outer = border > 0 && options.BorderAt == "canvas";
        for (int top = 0; top < size; top += rows)
        {
            cancel.ThrowIfCancellationRequested();
            int bottom = Math.Min(top + rows, size);
            Array.Fill(pixels, light && !outer ? white : black);
            if (outer)
                for (int row = Math.Max(top, border); row < Math.Min(bottom, size - border); row++)
                    Array.Fill(pixels, white, (row - top) * size + border, size - 2 * border);
            else if (border > 0)
                for (int row = Math.Max(top, y - border); row < Math.Min(bottom, y + h + border); row++)
                    Array.Fill(pixels, black, (row - top) * size + x - border, w + 2 * border);

            int first = Math.Max(top, y), last = Math.Min(bottom, y + h);
            if (first < last)
            {
                image.CopyPixels(new Int32Rect(0, first - y, w, last - first), pixels, size * 4, (first - top) * size + x);
                // Pbgra32 is premultiplied. Flatten any transparency onto the mat.
                for (int row = first; row < last; row++)
                {
                    int start = (row - top) * size + x;
                    for (int i = start; i < start + w; i++)
                    {
                        uint pixel = pixels[i];
                        uint fill = light ? (255 - (pixel >> 24)) * 0x010101u : 0;
                        pixels[i] = black | (pixel + fill);
                    }
                }
            }
            canvas.WritePixels(new Int32Rect(0, top, size, bottom - top), pixels, size * 4, 0);
        }
        return canvas;
    }

    public static string Write(Photo photo, string directory, FrameOptions options, CancellationToken cancel, int frameIndex = 0)
    {
        options.Validate();
        cancel.ThrowIfCancellationRequested();
        if (photo.Trashed || photo.Offline) throw new IOException("原图已离线或已移入回收站");
        var image = options.IsFilm
            ? FilmBorder.Compose(photo, options, frameIndex, cancel)
            : Compose(photo, options, cancel);
        cancel.ThrowIfCancellationRequested();
        BitmapEncoder encoder = options.Format == "jpg"
            ? new JpegBitmapEncoder { QualityLevel = options.Quality ?? (options.Original ? 100 : 95) } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        var scratch = Path.Combine(directory, ".photodesk-" + Guid.NewGuid().ToString("N") + ".tmp");
        FileStream stream;
        try
        {
            LocalFile.CheckPath(directory);
            stream = new FileStream(scratch, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FrameDirectoryException(ex);
        }
        try
        {
            using (stream)
            {
                if (options.Format == "jpg")
                {
                    using var mem = new MemoryStream();
                    encoder.Save(mem);
                    var effCam = photo.CameraOverride != null ? (photo.CameraOverride.Length == 0 ? null : photo.CameraOverride) : photo.Info.Camera;
                    var effLens = photo.LensOverride != null ? (photo.LensOverride.Length == 0 ? null : photo.LensOverride) : photo.Info.Lens;
                    var effFilm = photo.FilmOverride != null ? (photo.FilmOverride.Length == 0 ? null : photo.FilmOverride) : photo.Info.Film;
                    var effRoll = photo.RollOverride != null ? (photo.RollOverride.Length == 0 ? null : photo.RollOverride) : photo.Info.Roll;
                    var bytes = PhotoMetadata.InjectFrameExif(mem.ToArray(), effCam, effLens, photo.Info.Date, photo.Info.FromExif, photo.Info.Location, effFilm, photo.Stars, PhotoTags.Split(photo.Tags), effRoll);
                    stream.Write(bytes, 0, bytes.Length);
                }
                else
                {
                    encoder.Save(stream);
                }
            }
            // Publish only complete files. Never overwrite a source or a previous export.
            string stem = Path.GetFileNameWithoutExtension(photo.Path);
            if (stem.Length > 220) stem = stem[..(char.IsHighSurrogate(stem[219]) ? 219 : 220)];
            string tag = options.IsFilm ? "-胶片" : "-相框";
            for (int n = 1; ; n++)
            {
                cancel.ThrowIfCancellationRequested();
                var suffix = n == 1 ? "" : $" ({n})";
                var path = Path.Combine(directory, $"{stem}{tag}{suffix}.{options.Format}");
                try { File.Move(scratch, path, overwrite: false); return path; }
                catch (IOException) when (File.Exists(path) && n < 10000) { }
            }
        }
        catch
        {
            File.Delete(scratch);
            throw;
        }
    }
}
