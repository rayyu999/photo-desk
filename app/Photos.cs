using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhotoDesk;

internal record Folder(string Path, bool Recursive)
{
    public bool Contains(string file) =>
        string.Equals(System.IO.Path.GetDirectoryName(file), Path, StringComparison.OrdinalIgnoreCase) ||
        Recursive && file.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(Path).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
}

internal record Stamp(string Identity, long Bytes, long Written)
{
    // The legacy key is observed on this same handle, never inferred from the path.
    public bool SameFile(Stamp? old, string? legacy) =>
        old != null && Identity.Length != 0 && (old.Identity == Identity || legacy != null && old.Identity == legacy);

    public bool Matches(Stamp? old, string? legacy) =>
        SameFile(old, legacy) && old!.Bytes == Bytes && old.Written == Written;
}
internal record GeoPoint(double Lat, double Lon)
{
    // WIC exposes an unsigned rational as numerator in the low DWORD.
    internal static GeoPoint? FromExif(string? ns, ulong[]? latitude, string? ew, ulong[]? longitude)
    {
        static double Degrees(ulong[]? values)
        {
            if (values is not { Length: 3 }) return double.NaN;
            static double Ratio(ulong r) => (uint)r / (double)(r >> 32);
            double d = Ratio(values[0]), m = Ratio(values[1]), s = Ratio(values[2]);
            return m < 60 && s < 60 ? d + m / 60 + s / 3600 : double.NaN;
        }
        if (ns is not ("N" or "S") || ew is not ("E" or "W")) return null;
        double lat = Degrees(latitude), lon = Degrees(longitude);
        if (!(lat <= 90 && lon <= 180) || lat == 0 && lon == 0) return null;
        return new(ns == "S" ? -lat : lat, ew == "W" ? -lon : lon);
    }
}
internal record Details(int Width, int Height, int Orientation, string Date, string? Camera, string? Lens, bool FromExif,
                        PreviewRegion? Preview = null, GeoPoint? Location = null, bool LocationChecked = false,
                        int MetaVersion = 0, string? XmpStamp = null, string? Film = null, string? Roll = null);
// Tags are stored newline-separated so Photo record equality stays value-based
// across journal round trips; normalized tags never contain newlines.
internal static class PhotoTags
{
    public const int MaxCount = 30;
    public const int MaxLength = 32;

    public static string[] Split(string? tags) =>
        string.IsNullOrEmpty(tags) ? [] : tags.Split('\n');

    public static string Normalize(IEnumerable<string?> raw)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in raw)
        {
            var text = string.Concat((item ?? "").Select(ch => char.IsWhiteSpace(ch) ? ' ' : ch)).Trim();
            while (text.Contains("  ", StringComparison.Ordinal))
                text = text.Replace("  ", " ", StringComparison.Ordinal);
            if (text.Length == 0) throw new InvalidOperationException("标签不能为空");
            if (text.Length > MaxLength) throw new InvalidOperationException($"标签不能超过 {MaxLength} 个字");
            if (text.Any(char.IsControl)) throw new InvalidOperationException("标签包含无效字符");
            if (seen.Add(text)) list.Add(text);
        }
        if (list.Count > MaxCount) throw new InvalidOperationException($"每张照片最多 {MaxCount} 个标签");
        return string.Join('\n', list);
    }
}
internal static class PhotoGearText
{
    public const int MaxLength = 80;

    public static string? Normalize(string? raw)
    {
        if (raw is null) return null;
        var text = string.Concat(raw.Select(ch => char.IsWhiteSpace(ch) ? ' ' : ch)).Trim();
        while (text.Contains("  ", StringComparison.Ordinal))
            text = text.Replace("  ", " ", StringComparison.Ordinal);
        if (text.Length > MaxLength) throw new InvalidOperationException($"设备或镜头名称不能超过 {MaxLength} 个字");
        if (text.Any(char.IsControl)) throw new InvalidOperationException("设备或镜头名称包含无效字符");
        return text;
    }
}
internal record Photo(string Id, string Path, Stamp Stamp, Details Info, string Version,
                      int Stars = 0, bool Offline = false,
                      bool Trashed = false, string? TrashRoot = null, string? TrashPath = null,
                      string? TrashBatch = null, DateTimeOffset? TrashAt = null, string Tags = "",
                      string? CameraOverride = null, string? LensOverride = null, string? FilmOverride = null,
                      string? RollOverride = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string ReadPath => Trashed ? TrashPath ?? throw new IOException("回收路径缺失") : Path;
}
internal record Found(string Path, Stamp Stamp, Details Info, string? Legacy = null, int? XmpRating = null, string[]? XmpTags = null);
internal record Issue(string Path, string Reason);

internal static class Imaging
{
    // ReadInfo now normalizes EXIF text values that WIC returns as string arrays.
    // Older catalog records lack this version and are re-read once on scan.
    internal const int MetaVersion = 2;

    public static Details ReadInfo(Stream input, Stamp stamp, string? rawExtension = null)
    {
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation |
            BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        if (rawExtension != null)
        {
            // The installed Windows RAW/DNG codecs advertise their extensions.
            // A JPEG renamed to .RAF or an ordinary TIFF is not a RAW decode.
            if (!decoder.CodecInfo.FileExtensions.Split(',',
                    StringSplitOptions.TrimEntries).Contains(rawExtension, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("没有匹配的 RAW 解码器");
        }
        else if (decoder is not (JpegBitmapDecoder or PngBitmapDecoder) || decoder.Frames.Count != 1)
            throw new InvalidDataException("仅支持静态 JPEG 和 PNG");
        var frame = decoder.Frames[0];
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 150_000_000)
            throw new InvalidDataException("无效尺寸或图片过大");
        int orientation = 1;
        string? camera = null, lens = null, film = null, roll = null;
        GeoPoint? location = null;
        DateTime date = DateTime.FromFileTime(stamp.Written);
        bool fromExif = false;
        try
        {
            if (frame.Metadata is BitmapMetadata metadata)
            {
                var ifd = rawExtension == null ? "/app1/ifd" : "/ifd";
                try
                {
                    object? Gps(int tag) => metadata.GetQuery(ifd + "/gps/{ushort=" + tag + "}");
                    location = GeoPoint.FromExif(MetaText(Gps(1)), Gps(2) as ulong[],
                                                 MetaText(Gps(3)), Gps(4) as ulong[]);
                }
                catch (Exception ex) when (ex is NotSupportedException or COMException or ArgumentException or FormatException or InvalidOperationException) { }
                if (metadata.GetQuery(ifd + "/{ushort=274}") is ushort o && o is >= 1 and <= 8) orientation = o;
                if (DateTime.TryParse(metadata.DateTaken, CultureInfo.CurrentCulture, DateTimeStyles.None, out var taken))
                { date = taken; fromExif = true; }
                camera = CleanMeta(metadata.CameraModel);
                lens = CombineLens(MetaText(metadata.GetQuery(ifd + "/exif/{ushort=42035}")),
                                   MetaText(metadata.GetQuery(ifd + "/exif/{ushort=42036}")));
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or COMException or ArgumentException or FormatException) { }
        if (rawExtension == null && decoder is JpegBitmapDecoder && input.CanSeek)
        {
            var (utf8Cam, utf8Lens) = PhotoMetadata.ReadJpegExifGear(input);
            if (utf8Cam != null) camera = utf8Cam;
            if (utf8Lens != null) lens = utf8Lens;
            var xmp = PhotoMetadata.ReadJpegXmp(input);
            if (xmp.HasFilm) film = xmp.Film;
            if (xmp.HasRoll) roll = xmp.Roll;
        }
        if (orientation >= 5) (width, height) = (height, width);
        return new Details(width, height, orientation, date.ToString("yyyy.MM.dd HH:mm:ss", CultureInfo.InvariantCulture),
                           camera, lens, fromExif, Location: location, LocationChecked: true, MetaVersion: MetaVersion, Film: film, Roll: roll);
    }

    // WIC returns EXIF ASCII tags as string or, when a value is NUL padded, as a
    // string array with empty trailing entries. Take the first meaningful value.
    static string? MetaText(object? value)
    {
        if (value == null) return null;
        if (value is string text) return CleanMeta(text);
        if (value is System.Collections.IEnumerable parts and not string)
        {
            foreach (var part in parts)
                if (part is string entry && CleanMeta(entry) is { } clean) return clean;
            return null;
        }
        return CleanMeta(value.ToString());
    }

    static string? CleanMeta(string? raw)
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

    internal static BitmapSource Load(Photo photo, int edge, bool fit = false)
    {
        using var input = LocalFile.Verified(photo);
        try { return Load(input, photo.Info, edge, fit); }
        catch (Exception ex) when (photo.Info.Preview != null && RawImage.CodecError(ex))
        {
            // A valid frame header does not guarantee that the pixels decode.
            // Stay on the same verified handle when trying other previews/WIC.
            foreach (var alternate in RawImage.Sources(input, photo.Stamp, photo.Path, photo.Info.Preview))
            {
                try { return Load(input, alternate, edge, fit); }
                catch (Exception failure) when (RawImage.CodecError(failure)) { }
            }
            throw;
        }
    }

    public static BitmapSource LoadOriginal(Photo photo)
    {
        // Never substitute a smaller RAW preview when the selected source fails.
        using var input = LocalFile.Verified(photo);
        var bitmap = Load(input, photo.Info, int.MaxValue, fit: false);
        if (bitmap.PixelWidth != photo.Info.Width || bitmap.PixelHeight != photo.Info.Height)
            throw new IOException("无法读取原尺寸照片，请重新添加或选择固定尺寸");
        return bitmap;
    }

    static BitmapSource Load(Stream input, Details info, int edge, bool fit)
    {
        input.Position = 0;
        using var preview = info.Preview?.Open(input);
        var source = new BitmapImage();
        source.BeginInit();
        source.StreamSource = preview ?? input;
        source.CacheOption = BitmapCacheOption.OnLoad;
        if (fit)
        {
            // Decode directly to the export rectangle, before applying EXIF orientation.
            double scale = (double)edge / Math.Max(info.Width, info.Height);
            int Fit(int n) => Math.Max(1, (int)Math.Round(n * scale, MidpointRounding.AwayFromZero));
            source.DecodePixelWidth = Fit(info.Orientation >= 5 ? info.Height : info.Width);
            source.DecodePixelHeight = Fit(info.Orientation >= 5 ? info.Width : info.Height);
        }
        else if (Math.Max(info.Width, info.Height) > edge)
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
        return bitmap;
    }

    public static byte[] Decode(Photo photo, int edge)
    {
        var bitmap = Load(photo, edge);
        BitmapEncoder encoder = Path.GetExtension(photo.Path).Equals(".png", StringComparison.OrdinalIgnoreCase)
            ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = edge > 512 ? 94 : 86 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}

// A bounded queue keeps slow SQLite or UI batches from letting readers run far ahead.
// Only the consumer touches the scan counters, Seen and the current batch.
internal sealed class Scan(bool? network = null, Func<string, Photo?, Found>? read = null, string? cacheDirectory = null, bool fastUnchanged = false)
{
    const int NetworkLimit = 4;
    // A synchronous SMB call can outlive the scan that issued it. Its slot
    // remains occupied until the read actually returns, even across F5.
    static readonly SemaphoreSlim NetworkReads = new(NetworkLimit, NetworkLimit);
    public int FoundCount { get; private set; }
    public int Unsupported { get; private set; }
    public int Skipped { get; private set; }
    public bool Cancelled { get; private set; }
    public List<Issue> Issues { get; } = [];
    public HashSet<string> Seen { get; } = new(StringComparer.OrdinalIgnoreCase);

    sealed record Entry(string Path, bool Photo = false, Exception? Error = null, Found? Result = null, long Bytes = -1, long Written = 0, string? XmpStamp = null);

    IEnumerable<Entry> Walk(Folder root, CancellationToken cancel)
    {
        var pending = new Stack<string>();
        pending.Push(root.Path);
        while (pending.TryPop(out var dir))
        {
            cancel.ThrowIfCancellationRequested();
            IEnumerator<FileSystemInfo>? files = null;
            Exception? failure = null;
            try
            {
                if (dir == root.Path) LocalFile.CheckPath(dir);
                LocalFile.CheckDirectory(dir);
                files = new DirectoryInfo(dir).EnumerateFileSystemInfos().GetEnumerator();
            }
            catch (Exception ex) { failure = ex; }
            var dirPhotos = new List<Entry>();
            Dictionary<string, string>? xmpByLower = null;
            using (files)
            {
                while (files != null)
                {
                    cancel.ThrowIfCancellationRequested();
                    FileSystemInfo file;
                    try
                    {
                        if (!files.MoveNext()) break;
                        file = files.Current;
                    }
                    catch (Exception ex) { failure = ex; break; }
                    // FindFirstFile already returned these attributes. Do not query
                    // every ancestor over SMB for every file in this directory.
                    if (file is DirectoryInfo && (!root.Recursive || LocalFile.SkipDirectory(file.Name) ||
                        LocalFile.InCache(file.FullName, cacheDirectory))) continue;
                    Exception? rejected = null;
                    try { LocalFile.CheckAttributes(file.Attributes); }
                    catch (Exception ex) { rejected = ex; }
                    if (rejected != null) yield return new(file.FullName, Error: rejected);
                    else if (file is DirectoryInfo) pending.Push(file.FullName);
                    else if (file is FileInfo fi)
                    {
                        if (fi.Extension.Equals(".xmp", StringComparison.OrdinalIgnoreCase))
                        {
                            xmpByLower ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            xmpByLower[fi.Name] = $"{fi.Length}:{fi.LastWriteTimeUtc.ToFileTimeUtc()}";
                        }
                        if (LocalFile.Supported(fi.Name))
                            dirPhotos.Add(new(fi.FullName, true, Bytes: fi.Length, Written: fi.LastWriteTimeUtc.ToFileTimeUtc()));
                        else yield return new(fi.FullName, false, Bytes: fi.Length, Written: fi.LastWriteTimeUtc.ToFileTimeUtc());
                    }
                    else yield return new(file.FullName, LocalFile.Supported(file.Name));
                }
            }
            foreach (var p in dirPhotos)
            {
                string? xmpStamp = null;
                if (xmpByLower != null && !PhotoMetadata.IsJpegPath(p.Path))
                {
                    var name = Path.GetFileName(p.Path);
                    var stem = Path.GetFileNameWithoutExtension(p.Path);
                    if (!xmpByLower.TryGetValue(stem + ".xmp", out xmpStamp))
                        xmpByLower.TryGetValue(name + ".xmp", out xmpStamp);
                }
                yield return xmpStamp != null ? p with { XmpStamp = xmpStamp } : p;
            }
            if (failure != null) yield return new(dir, Error: failure);
        }
    }

    internal static Found Read(string path, Photo? old)
    {
        using var file = LocalFile.OpenScanned(path, out var stamp, out var legacy);
        var xmpPath = PhotoMetadata.FindSidecar(path);
        var xmpStamp = PhotoMetadata.SidecarStamp(xmpPath);
        var unchanged = old?.Info.LocationChecked == true && old.Info.MetaVersion == Imaging.MetaVersion &&
                        stamp.Matches(old.Stamp, legacy);
        var info = unchanged && old!.Info.XmpStamp == xmpStamp ? old.Info :
            LocalFile.IsRaw(path) ? RawImage.ReadInfo(file, stamp, path) : Imaging.ReadInfo(file, stamp);
        int? xmpRating = null;
        string[]? xmpTags = null;
        if (PhotoMetadata.IsJpegPath(path) && !(unchanged && old!.Info.XmpStamp == xmpStamp) && file.CanSeek)
        {
            var xmp = PhotoMetadata.ReadJpegXmp(file);
            if (xmp.HasRating) xmpRating = xmp.Rating;
            if (xmp.HasTags && xmp.Tags is { Length: > 0 }) xmpTags = xmp.Tags;
        }
        else if (!PhotoMetadata.IsJpegPath(path) && !(unchanged && old!.Info.XmpStamp == xmpStamp))
        {
            if (xmpPath != null && xmpStamp != null)
            {
                var xmp = PhotoMetadata.ReadSidecar(xmpPath);
                if (xmp.HasRating) xmpRating = xmp.Rating;
                if (xmp.HasTags && xmp.Tags is { Length: > 0 }) xmpTags = xmp.Tags;
                info = info with
                {
                    Camera = xmp.HasCamera ? xmp.Camera : info.Camera,
                    Lens = xmp.HasLens ? xmp.Lens : info.Lens,
                    Film = xmp.HasFilm ? xmp.Film : info.Film,
                    Roll = xmp.HasRoll ? xmp.Roll : info.Roll,
                    XmpStamp = xmpStamp
                };
            }
            else if (info.XmpStamp != null)
            {
                info = info with { XmpStamp = null };
            }
        }
        return new(path, stamp, info, legacy, xmpRating, xmpTags);
    }

    // The enumerator can block opening a directory too. Release the slot before
    // yielding so a reader never has to acquire a second slot to process a file.
    async IAsyncEnumerable<Entry> Entries(Folder root, bool remote,
        [EnumeratorCancellation] CancellationToken cancel)
    {
        using var files = Walk(root, cancel).GetEnumerator();
        while (true)
        {
            if (remote) await NetworkReads.WaitAsync(cancel);
            try { if (!files.MoveNext()) yield break; }
            finally { if (remote) NetworkReads.Release(); }
            yield return files.Current;
        }
    }

    internal static bool CanReuseUnchanged(long bytes, long written, string path, Photo? old, string? xmpStamp = null) =>
        old != null && !old.Offline &&
        old.Info.LocationChecked && old.Info.MetaVersion == Imaging.MetaVersion &&
        old.Info.XmpStamp == xmpStamp &&
        (old.Stamp.Identity.StartsWith("i:", StringComparison.Ordinal) || old.Stamp.Identity.StartsWith("h:", StringComparison.Ordinal)) &&
        bytes >= 0 && old.Stamp.Bytes == bytes && old.Stamp.Written == written &&
        string.Equals(old.Path, path, StringComparison.Ordinal);

    async Task Produce(Folder root, IReadOnlyDictionary<string, Photo> known, ChannelWriter<Entry> writer,
                       CancellationToken cancel)
    {
        try
        {
            bool remote = network ?? LocalFile.IsNetwork(root.Path);
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = remote ? NetworkLimit : Math.Clamp(Environment.ProcessorCount, 2, 4),
                CancellationToken = cancel
            };
            await Parallel.ForEachAsync(Entries(root, remote, cancel), options, async (entry, token) =>
            {
                if (entry.Photo)
                {
                    var old = known.GetValueOrDefault(entry.Path);
                    if (fastUnchanged && read == null && CanReuseUnchanged(entry.Bytes, entry.Written, entry.Path, old, entry.XmpStamp))
                    {
                        entry = entry with { Result = new Found(old!.Path, old.Stamp, old.Info) };
                    }
                    else
                    {
                        if (remote) await NetworkReads.WaitAsync(token);
                        try { entry = entry with { Result = (read ?? Read)(entry.Path, old) }; }
                        catch (Exception ex) { entry = entry with { Error = ex }; }
                        finally { if (remote) NetworkReads.Release(); }
                    }
                }
                await writer.WriteAsync(entry, token);
            });
            writer.TryComplete();
        }
        catch (Exception ex) { writer.TryComplete(ex); }
    }

    public async Task Run(Folder root, IReadOnlyDictionary<string, Photo> known,
                          Func<List<Found>, Task> onBatch, CancellationToken cancel)
    {
        // A root read from a v0.1 library never went through the current picker.
        // Reject protected paths before even looking up the drive.
        if (LocalFile.Excluded(root.Path, cacheDirectory))
        {
            Skipped++;
            Issues.Add(new(root.Path, "已跳过系统、回收或预览缓存目录，可从图库移除此目录"));
            return;
        }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var channel = Channel.CreateBounded<Entry>(new BoundedChannelOptions(64) { SingleReader = true });
        // A stalled remote syscall may outlive Stop. It can only finish into this
        // private channel, never access the catalog or report late results.
        var producerToken = stop.Token;
        _ = Task.Run(() => Produce(root, known, channel.Writer, producerToken));
        var batch = new List<Found>();
        int processed = 0;
        var timer = new Stopwatch();
        async Task Flush()
        {
            cancel.ThrowIfCancellationRequested();
            await onBatch(batch);
            batch = [];
            processed = 0;
        }
        try
        {
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (!channel.Reader.TryRead(out var entry))
                {
                    if (processed > 0)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                        timeout.CancelAfter(Math.Max(0, 100 - (int)timer.ElapsedMilliseconds));
                        try { if (!await channel.Reader.WaitToReadAsync(timeout.Token)) break; }
                        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { await Flush(); }
                    }
                    else if (!await channel.Reader.WaitToReadAsync(cancel)) break;
                    continue;
                }

                if (processed == 0) timer.Restart();
                bool first = false;
                if (entry.Photo) FoundCount++;
                if (entry.Error != null)
                {
                    Skipped++;
                    if (Issues.Count < 100) Issues.Add(new(entry.Path, LocalFile.Reason(entry.Path, entry.Error)));
                }
                else if (entry.Result is { } found)
                {
                    Seen.Add(found.Path);
                    first = Seen.Count == 12;
                    if (!known.TryGetValue(found.Path, out var old) || old.Stamp != found.Stamp ||
                        old.Offline || old.Path != found.Path || old.Info != found.Info) batch.Add(found);
                }
                else Unsupported++;

                processed++;
                if (first || processed >= 200 || timer.ElapsedMilliseconds >= 100)
                    await Flush();
            }
            if (processed > 0) await Flush();
            cancel.ThrowIfCancellationRequested();
        }
        finally
        {
            Cancelled = cancel.IsCancellationRequested;
            stop.Cancel();
        }
    }
}
