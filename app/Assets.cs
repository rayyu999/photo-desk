using System.IO;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace PhotoDesk;

internal sealed class Assets(Catalog catalog)
{
    public const string Origin = "https://photodesk.invalid/";
    readonly SemaphoreSlim thumbs = new(2);
    readonly SemaphoreSlim full = new(1);
    // The grid, filmstrip and footer frequently need the same version at once.
    // Keep encoded previews only. The UI dispatcher owns both dictionaries.
    readonly Dictionary<string, Task<byte[]>> loading = [];
    readonly Dictionary<string, byte[]> cache = [];
    readonly Queue<string> order = [];
    const int Budget = 48 * 1024 * 1024;
    int cached;
    readonly Dictionary<string, (string Type, byte[] Bytes)> embedded = new();
    private const string Policy = "Content-Security-Policy: default-src 'none'; img-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'\r\nX-Content-Type-Options: nosniff";

    (string, byte[]) Static(string name)
    {
        if (embedded.TryGetValue(name, out var saved)) return saved;
        string mime = name switch
        {
            "index.html" => "text/html", "desktop.js" => "text/javascript", "desk.css" or "desktop.css" => "text/css",
            _ => throw new FileNotFoundException()
        };
        using var stream = typeof(Assets).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        if (name == "index.html") text = text.Replace("desk.js", "desktop.js")
            .Replace("选片台设计稿", "选片台").Replace("</head>", "<link rel=\"stylesheet\" href=\"desktop.css\"></head>");
        return embedded[name] = (mime + "; charset=utf-8", Encoding.UTF8.GetBytes(text));
    }

    async Task<byte[]> Preview(string url, Photo photo, bool small, CancellationToken ct)
    {
        if (cache.TryGetValue(url, out var hit)) return hit;
        if (loading.TryGetValue(url, out var pending)) return await pending;
        async Task<byte[]> Decode()
        {
            var gate = small ? thumbs : full;
            await gate.WaitAsync(ct);
            try { return await Task.Run(() => Imaging.Decode(photo, small ? 512 : 3072), ct); }
            finally { gate.Release(); }
        }
        try
        {
            var task = loading[url] = Decode();
            var bytes = await task;
            if (bytes.Length <= Budget)
            {
                while (cached + bytes.Length > Budget)
                {
                    var oldest = order.Dequeue();
                    cached -= cache[oldest].Length;
                    cache.Remove(oldest);
                }
                order.Enqueue(url);
                cache[url] = bytes;
                cached += bytes.Length;
            }
            return bytes;
        }
        finally { loading.Remove(url); }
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
            string caching = "no-store";
            if (parts.Length == 3 && parts[0] is "thumb" or "large")
            {
                // Offline rows still ask for a preview so a local cache can answer.
                var photo = catalog.RequirePreview(new Ticket(parts[1], parts[2]));
                bool small = parts[0] == "thumb";
                bytes = await Preview(url, photo, small, ct);
                mime = Path.GetExtension(photo.Path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                if (small) caching = "private, max-age=604800, immutable";
            }
            else (mime, bytes) = Static(url == "" ? "index.html" : url);
            if (!ct.IsCancellationRequested)
                e.Response = env.CreateWebResourceResponse(new MemoryStream(bytes, false), 200, "OK",
                    $"Content-Type: {mime}\r\nCache-Control: {caching}\r\n{Policy}");
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store");
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        finally { if (!ct.IsCancellationRequested) deferral.Complete(); }
    }
}
