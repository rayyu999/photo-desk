using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;

namespace PhotoDesk;

internal record Folder(string Path, bool Recursive)
{
    public bool Contains(string file) =>
        string.Equals(System.IO.Path.GetDirectoryName(file), Path, StringComparison.OrdinalIgnoreCase) ||
        Recursive && file.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(Path).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
}

internal record Stamp(string Identity, long Bytes, long Written);
internal record Details(int Width, int Height, int Orientation, string Date, string? Camera, string? Lens, bool FromExif);
internal record Photo(string Id, string Path, Stamp Stamp, Details Info, string Version,
                      int Stars = 0, bool Marked = false, bool Offline = false,
                      bool Trashed = false, string? TrashRoot = null, string? TrashPath = null,
                      string? TrashBatch = null, DateTimeOffset? TrashAt = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string ReadPath => Trashed ? TrashPath ?? throw new IOException("回收路径缺失") : Path;
}
internal record Found(string Path, Stamp Stamp, Details Info);
internal record Issue(string Path, string Reason);

internal static class LocalFile
{
    private const FileAttributes Skip = FileAttributes.Offline | FileAttributes.ReparsePoint |
        (FileAttributes)0x40000 | (FileAttributes)0x400000; // RecallOnOpen / RecallOnDataAccess

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInfo
    {
        public FileAttributes Attributes;
        public uint CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    public static void CheckPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
            new DriveInfo(path).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("仅支持本机目录");
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            if ((File.GetAttributes(part) & Skip) != 0)
                throw new IOException("已跳过链接或云端占位文件");
    }

    public static FileStream Open(string path, out Stamp stamp)
    {
        CheckPath(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try
        {
            stamp = Inspect(stream.SafeFileHandle, path);
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    internal static Stamp Inspect(SafeFileHandle handle, string path, bool directory = false, bool writable = false)
    {
        if (!GetFileInformationByHandle(handle, out var f)) throw new Win32Exception();
        if ((f.Attributes & (Skip | FileAttributes.Device)) != 0 ||
            f.Attributes.HasFlag(FileAttributes.Directory) != directory ||
            !directory && (f.IndexHigh | f.IndexLow) == 0)
            throw new IOException("无法核对文件身份");
        if (writable && f.Attributes.HasFlag(FileAttributes.ReadOnly))
            throw new IOException("文件只读");
        var actual = new StringBuilder(path.Length + 8);
        uint length = GetFinalPathNameByHandle(handle, actual, (uint)actual.Capacity, 0);
        if (length == 0 || length >= actual.Capacity ||
            !string.Equals(actual.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase))
            throw new IOException("文件路径已更改或经过链接");
        return new Stamp($"{f.Volume:X8}-{f.IndexHigh:X8}{f.IndexLow:X8}-{f.CreatedHigh:X8}{f.CreatedLow:X8}",
            ((long)f.SizeHigh << 32) | f.SizeLow, ((long)f.WriteHigh << 32) | f.WriteLow);
    }

    public static FileStream Verified(Photo photo)
    {
        var file = Open(photo.ReadPath, out var stamp);
        if (stamp == photo.Stamp) return file;
        file.Dispose();
        throw new IOException("照片已修改或被替换，请刷新图库后重新选择");
    }

    public static bool Supported(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png";
}

internal static class Imaging
{
    public static Details ReadInfo(Stream input, Stamp stamp)
    {
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation |
            BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        if (decoder is not (JpegBitmapDecoder or PngBitmapDecoder) || decoder.Frames.Count != 1)
            throw new InvalidDataException("仅支持静态 JPEG 和 PNG");
        var frame = decoder.Frames[0];
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 150_000_000)
            throw new InvalidDataException("无效尺寸或图片过大");
        int orientation = 1;
        string? camera = null, lens = null;
        DateTime date = DateTime.FromFileTime(stamp.Written);
        bool fromExif = false;
        try
        {
            if (frame.Metadata is BitmapMetadata metadata)
            {
                if (metadata.GetQuery("/app1/ifd/{ushort=274}") is ushort o && o is >= 1 and <= 8) orientation = o;
                if (DateTime.TryParse(metadata.DateTaken, CultureInfo.CurrentCulture, DateTimeStyles.None, out var taken))
                { date = taken; fromExif = true; }
                camera = metadata.CameraModel;
                lens = metadata.GetQuery("/app1/ifd/exif/{ushort=42036}") as string;
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or COMException or ArgumentException or FormatException) { }
        if (orientation >= 5) (width, height) = (height, width);
        return new Details(width, height, orientation, date.ToString("yyyy.MM.dd HH:mm:ss", CultureInfo.InvariantCulture),
                           camera, lens, fromExif);
    }

    public static byte[] Decode(Photo photo, int edge)
    {
        using var input = LocalFile.Verified(photo);
        var info = photo.Info;
        var source = new BitmapImage();
        source.BeginInit();
        source.StreamSource = input;
        source.CacheOption = BitmapCacheOption.OnLoad;
        if (Math.Max(info.Width, info.Height) > edge)
        {
            if ((info.Width >= info.Height) != (info.Orientation >= 5)) source.DecodePixelWidth = edge;
            else source.DecodePixelHeight = edge;
        }
        source.EndInit();
        BitmapSource bitmap = source;
        if (info.Orientation != 1)
        {
            var matrix = info.Orientation switch
            {
                2 => new Matrix(-1, 0, 0, 1, 0, 0),
                3 => new Matrix(-1, 0, 0, -1, 0, 0),
                4 => new Matrix(1, 0, 0, -1, 0, 0),
                5 => new Matrix(0, 1, 1, 0, 0, 0),
                6 => new Matrix(0, 1, -1, 0, 0, 0),
                7 => new Matrix(0, -1, -1, 0, 0, 0),
                _ => new Matrix(0, -1, 1, 0, 0, 0)
            };
            bitmap = new TransformedBitmap(source, new MatrixTransform(matrix));
        }
        BitmapEncoder encoder = Path.GetExtension(photo.Path).Equals(".png", StringComparison.OrdinalIgnoreCase)
            ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = edge > 512 ? 94 : 86 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}

// Enumerate off the UI thread. A batch is acknowledged before continuing, so scans
// cannot flood the dispatcher or overwrite ratings entered between batches.
internal sealed class Scan
{
    public int FoundCount { get; private set; }
    public int Unsupported { get; private set; }
    public int Skipped { get; private set; }
    public List<Issue> Issues { get; } = [];
    public HashSet<string> Seen { get; } = new(StringComparer.OrdinalIgnoreCase);

    private void Reject(string path, string reason)
    {
        Skipped++;
        if (Issues.Count < 100) Issues.Add(new(path, reason));
    }

    public async Task Run(Folder root, IReadOnlyDictionary<string, Photo> known,
                          Func<List<Found>, Task> onBatch, CancellationToken cancel)
    {
        var timer = Stopwatch.StartNew();
        var batch = new List<Found>();
        var pending = new Stack<string>();
        pending.Push(root.Path);
        while (pending.TryPop(out var dir))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                LocalFile.CheckPath(dir);
                foreach (var path in Directory.EnumerateFileSystemEntries(dir))
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        if (File.GetAttributes(path).HasFlag(FileAttributes.Directory))
                        {
                            if (root.Recursive && !string.Equals(Path.GetFileName(path), "$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(Path.GetFileName(path), Trash.Bin, StringComparison.OrdinalIgnoreCase))
                                pending.Push(path);
                            continue;
                        }
                        if (!LocalFile.Supported(path)) { Unsupported++; continue; }
                        FoundCount++;
                        using var file = LocalFile.Open(path, out var stamp);
                        var info = known.TryGetValue(path, out var old) && old.Stamp == stamp ?
                            old.Info : Imaging.ReadInfo(file, stamp);
                        Seen.Add(path);
                        if (old is null || old.Stamp != stamp || old.Offline || old.Path != path)
                            batch.Add(new(path, stamp, info));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { Reject(path, ex.Message); }
                    if (batch.Count >= (FoundCount <= 12 ? 12 : 200) || timer.ElapsedMilliseconds >= 100)
                    {
                        await onBatch(batch);
                        batch = [];
                        timer.Restart();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Reject(dir, ex.Message); }
        }
        if (batch.Count > 0) await onBatch(batch);
    }
}
