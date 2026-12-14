using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhotoDesk;

internal sealed record FrameOptions(int Size, int Margin, int Border, string Background, string BorderAt, string Format)
{
    public void Validate()
    {
        if (Size is not (1080 or 2048 or 4096) || Margin is < 0 or > 25 || Border is < 0 or > 80 ||
            Background is not ("white" or "black") || BorderAt is not ("photo" or "canvas") ||
            Format is not ("jpg" or "png"))
            throw new InvalidOperationException("无效的相框设置，请重新选择");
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

    static BitmapSource Compose(Photo photo, FrameOptions options)
    {
        const uint black = 0xff000000, white = 0xffffffff;
        int size = options.Size, border = options.Border;
        int gap = (size * options.Margin + 50) / 100;
        int edge = size - 2 * (gap + border);
        var source = Imaging.Load(photo, edge, fit: true);
        int w = source.PixelWidth, h = source.PixelHeight;
        if (Math.Max(w, h) != edge) throw new IOException("无法按所选尺寸缩放图片");
        int x = (size - w) / 2, y = (size - h) / 2;
        bool light = options.Background == "white";
        var pixels = new uint[size * size];
        Array.Fill(pixels, light ? white : black);
        if (border > 0 && light)
        {
            if (options.BorderAt == "canvas")
            {
                Array.Fill(pixels, black);
                for (int row = border; row < size - border; row++)
                    Array.Fill(pixels, white, row * size + border, size - 2 * border);
            }
            else
                for (int row = y - border; row < y + h + border; row++)
                    Array.Fill(pixels, black, row * size + x - border, w + 2 * border);
        }

        // Flatten transparent PNGs onto the chosen mat. Pbgra32 already contains
        // the premultiplied foreground, so only the missing white needs adding.
        var image = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        image.CopyPixels(Int32Rect.Empty, pixels, size * 4, y * size + x);
        for (int row = y; row < y + h; row++)
        {
            int start = row * size + x;
            for (int i = start; i < start + w; i++)
            {
                uint pixel = pixels[i];
                uint fill = light ? (255 - (pixel >> 24)) * 0x010101u : 0;
                pixels[i] = black | (pixel + fill);
            }
        }
        return BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
    }

    public static string Write(Photo photo, string directory, FrameOptions options, CancellationToken cancel)
    {
        options.Validate();
        cancel.ThrowIfCancellationRequested();
        if (photo.Trashed || photo.Offline) throw new IOException("原图已离线或已移入回收站");
        var image = Compose(photo, options);
        cancel.ThrowIfCancellationRequested();
        BitmapEncoder encoder = options.Format == "jpg"
            ? new JpegBitmapEncoder { QualityLevel = 95 } : new PngBitmapEncoder();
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
            using (stream) encoder.Save(stream);
            // Publish only complete files. Never overwrite a source or a previous export.
            string stem = Path.GetFileNameWithoutExtension(photo.Path);
            if (stem.Length > 220) stem = stem[..(char.IsHighSurrogate(stem[219]) ? 219 : 220)];
            for (int n = 1; ; n++)
            {
                cancel.ThrowIfCancellationRequested();
                var suffix = n == 1 ? "" : $" ({n})";
                var path = Path.Combine(directory, $"{stem}-相框{suffix}.{options.Format}");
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
