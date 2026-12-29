using System.IO;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace PhotoDesk;

internal sealed class Assets
{
    readonly Catalog catalog;
    // File-picker inputs are session-only. Never save them in the gallery cache.
    internal Dictionary<string, Photo> FrameSources { get; } = [];
    readonly PreviewCache disk;
    readonly Func<Photo, int, byte[]> decode;
    internal Task PendingRemovals { get; private set; } = Task.CompletedTask;

    public Assets(Catalog catalog, PreviewCache disk, Func<Photo, int, byte[]>? decode = null)
    {
        this.catalog = catalog;
        this.disk = disk;
        this.decode = decode ?? Imaging.Decode;
        catalog.Removed += Remove;
    }

    public const string Origin = "https://photodesk.invalid/";
    readonly SemaphoreSlim thumbs = new(2);
    readonly SemaphoreSlim full = new(1);
    // The grid, filmstrip and footer frequently need the same version at once.
    // Keep encoded previews only. The UI dispatcher owns both dictionaries.
    readonly Dictionary<string, Task<byte[]>> loading = [];
    readonly Dictionary<string, byte[]> cache = [];
    readonly LinkedList<string> order = [];
    const int Budget = 48 * 1024 * 1024;
    int cached;
    readonly Dictionary<string, (string Type, byte[] Bytes)> embedded = new();
    private const string Policy = "Content-Security-Policy: default-src 'none'; img-src 'self' data: https://tile.openstreetmap.org; script-src 'self'; style-src 'self' 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'\r\nX-Content-Type-Options: nosniff";

    (string, byte[]) Static(string name)
    {
        if (embedded.TryGetValue(name, out var saved)) return saved;
        string mime = name switch
        {
            "index.html" => "text/html", "desktop.js" or "home.js" or "selection.js" or "gear-art.js" or "film-art.js" or "film.js" or "gear.js" or "map.js" or "map-data.js" or "thumbnail-size.js" or "frames.js" or "editors.js" or "settings.js" or "tags.js" or "rolls.js" => "text/javascript", "map.css" or "desk.css" or "desktop.css" or "home.css" => "text/css",
            _ => throw new FileNotFoundException()
        };
        using var stream = typeof(Assets).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        if (name == "index.html")
        {
            using var homeStream = typeof(Assets).Assembly.GetManifestResourceStream("home.html")!;
            using var homeReader = new StreamReader(homeStream);
            text = text
                .Replace("<body>", "<body>\n" + homeReader.ReadToEnd())
                .Replace("<script src=\"desk.js\"></script>", "<script src=\"home.js\"></script>\n<script src=\"desktop.js\"></script>")
                .Replace("选片台设计稿", "选片台")
                .Replace("</head>", "<link rel=\"stylesheet\" href=\"desktop.css\">\n<link rel=\"stylesheet\" href=\"home.css\">\n</head>");
        }
        return embedded[name] = (mime + "; charset=utf-8", Encoding.UTF8.GetBytes(text));
    }

    void Evict(string key)
    {
        cached -= cache[key].Length;
        cache.Remove(key);
        order.Remove(key);
    }

    void Remove(string id)
    {
        var prefix = PreviewCache.Prefix(id);
        foreach (var key in cache.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            Evict(key);
        var removal = disk.RemoveAsync(id);
        PendingRemovals = PendingRemovals.IsCompleted ? removal : Task.WhenAll(PendingRemovals, removal);
    }

    internal async Task<byte[]> Preview(Photo photo, int edge, CancellationToken ct = default)
    {
        var key = PreviewCache.Name(photo, edge);
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (disk.IsRemoved(photo.Id)) throw new FileNotFoundException();
        }
        void CheckSource()
        {
            Check();
            // Refresh can reconnect or move the same version while this shared
            // request waits for disk I/O or a decoder. Never switch versions.
            if (catalog.Photos.TryGetValue(photo.Id, out var current) && current.Version == photo.Version)
                photo = current;
            if (catalog.Offline(photo)) throw new FileNotFoundException();
        }
        Check();
        if (cache.TryGetValue(key, out var hit)) return hit;
        if (loading.TryGetValue(key, out var pending)) return await pending;

        async Task<byte[]> Load()
        {
            var bytes = await disk.ReadAsync(photo, edge);
            if (bytes == null)
            {
                // Do not queue known offline sources ahead of local photos.
                CheckSource();
                var gate = edge == 512 ? thumbs : full;
                await gate.WaitAsync(ct);
                try
                {
                    CheckSource();
                    bytes = await Task.Run(() => decode(photo, edge), ct);
                }
                finally { gate.Release(); }
                Check();
                await disk.WriteAsync(photo, edge, bytes);
            }
            Check();
            if (bytes.Length <= Budget)
            {
                while (cached + bytes.Length > Budget) Evict(order.First!.Value);
                order.AddLast(key);
                cache[key] = bytes;
                cached += bytes.Length;
            }
            return bytes;
        }

        try { return await (loading[key] = Load()); }
        finally { loading.Remove(key); }
    }

    public async void Handle(CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e, CancellationToken ct)
    {
        var deferral = e.GetDeferral();
        try
        {
            if (!e.Request.Uri.StartsWith(Origin, StringComparison.Ordinal)) throw new FileNotFoundException();
            var url = e.Request.Uri[Origin.Length..];
            var parts = url.Split('/');
            string mime;
            byte[] bytes;
            if (parts.Length == 3 && parts[0] is "thumb" or "large")
            {
                if (FrameSources.TryGetValue(parts[1], out var photo))
                {
                    if (photo.Version != parts[2]) throw new FileNotFoundException();
                    var gate = parts[0] == "thumb" ? thumbs : full;
                    await gate.WaitAsync(ct);
                    try
                    {
                        if (!FrameSources.ContainsKey(photo.Id)) throw new FileNotFoundException();
                        bytes = await Task.Run(() => decode(photo, parts[0] == "thumb" ? 192 : 1536), ct);
                    }
                    finally { gate.Release(); }
                }
                else
                {
                    photo = catalog.RequirePreview(new Ticket(parts[1], parts[2]));
                    bytes = await Preview(photo, parts[0] == "thumb" ? 512 : 3072, ct);
                }
                mime = Path.GetExtension(photo.Path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
            }
            else (mime, bytes) = Static(url == "" ? "index.html" : url);
            if (!ct.IsCancellationRequested)
                e.Response = env.CreateWebResourceResponse(new MemoryStream(bytes, false), 200, "OK",
                    $"Content-Type: {mime}\r\nCache-Control: no-store\r\n{Policy}");
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store");
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        finally { if (!ct.IsCancellationRequested) deferral.Complete(); }
    }
}
