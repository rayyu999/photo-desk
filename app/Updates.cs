using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PhotoDesk;

internal sealed record UpdateResult(string State, string? Latest = null, bool CanDownload = false);

internal sealed record UpdateDownloadEvent(
    string State,
    long Received = 0,
    long Total = 0,
    string? Message = null,
    string? ActionLabel = null,
    string? Detail = null);

internal sealed class Updates(
    HttpClient? client = null,
    Action<string>? launch = null,
    Func<bool>? isInstalled = null,
    Func<string>? downloadRoot = null,
    Func<string, bool>? openInstaller = null)
{
    const string Releases = "https://github.com/rayyu999/photo-desk/releases/";
    const string Latest = Releases + "latest";
    const string Tags = Releases + "tag/";
    const string Downloads = Releases + "download/";
    const string ReleasesApi = "https://api.github.com/repos/rayyu999/photo-desk/releases?per_page=30";
    const string ChecksumAsset = "SHA256SUMS.txt";
    const long MaxDownloadBytes = 256L * 1024 * 1024;
    const int MaxChecksumBytes = 65536;
    const int MaxReleasesBytes = 2 * 1024 * 1024;
    const int MaxRedirects = 5;
    static readonly string[] AssetNames = ["PhotoDesk-Windows-x64-Setup.exe", "PhotoDesk-Setup.exe", "PhotoDesk-Windows-x64.exe", "PhotoDesk.exe"];
    static readonly Regex VersionPattern = new(
        @"^(?:0|[1-9]\d{0,5})\.(?:0|[1-9]\d{0,5})\.(?:0|[1-9]\d{0,5})(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$",
        RegexOptions.CultureInvariant);

    public static string Current { get; } = ResolveCurrent();

    static string ResolveCurrent()
    {
        var info = typeof(Updates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(info))
        {
            var plus = info.IndexOf('+');
            var version = plus >= 0 ? info[..plus] : info;
            if (IsValidVersion(version)) return version;
        }
        return typeof(Updates).Assembly.GetName().Version!.ToString(3);
    }

    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    static readonly HttpClient DownloadHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(15)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    string downloadPage = Latest;
    string? latestTag;
    string? latestVersion;
    string? downloadedPath;
    bool downloadedIsInstaller;

    internal static bool IsValidVersion(string version) =>
        version.Length is > 0 and <= 64 && VersionPattern.IsMatch(version);

    static bool TrySplitVersion(string version, out int[] core, out string[]? pre)
    {
        core = [0, 0, 0];
        pre = null;
        if (!IsValidVersion(version)) return false;
        var dash = version.IndexOf('-');
        var head = dash < 0 ? version : version[..dash];
        var parts = head.Split('.');
        for (int i = 0; i < 3; i++) core[i] = int.Parse(parts[i]);
        if (dash >= 0) pre = version[(dash + 1)..].Split('.');
        return true;
    }

    static int CompareDigits(string a, string b)
    {
        a = a.TrimStart('0');
        b = b.TrimStart('0');
        if (a.Length != b.Length) return a.Length < b.Length ? -1 : 1;
        var diff = string.CompareOrdinal(a, b);
        return diff == 0 ? 0 : diff < 0 ? -1 : 1;
    }

    static int CompareIdentifiers(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            var ad = char.IsAsciiDigit(a[i]);
            var bd = char.IsAsciiDigit(b[j]);
            var ai = i;
            var bj = j;
            while (i < a.Length && char.IsAsciiDigit(a[i]) == ad) i++;
            while (j < b.Length && char.IsAsciiDigit(b[j]) == bd) j++;
            var ar = a[ai..i];
            var br = b[bj..j];
            if (ad && bd)
            {
                var diff = CompareDigits(ar, br);
                if (diff != 0) return diff;
            }
            else if (ad != bd) return ad ? -1 : 1;
            else
            {
                var diff = string.CompareOrdinal(ar, br);
                if (diff != 0) return diff < 0 ? -1 : 1;
            }
        }
        if (i == a.Length && j == b.Length) return 0;
        return i == a.Length ? -1 : 1;
    }

    internal static int CompareVersions(string left, string right)
    {
        if (!TrySplitVersion(left, out var lc, out var lp) || !TrySplitVersion(right, out var rc, out var rp))
            return string.CompareOrdinal(left, right) switch { 0 => 0, < 0 => -1, _ => 1 };
        for (int i = 0; i < 3; i++)
            if (lc[i] != rc[i]) return lc[i] < rc[i] ? -1 : 1;
        if (lp == null || rp == null)
            return lp == rp ? 0 : lp == null ? 1 : -1;
        for (int i = 0; i < Math.Min(lp.Length, rp.Length); i++)
        {
            var diff = CompareIdentifiers(lp[i], rp[i]);
            if (diff != 0) return diff;
        }
        return lp.Length == rp.Length ? 0 : lp.Length < rp.Length ? -1 : 1;
    }

    internal static string Compare(string latest, string current) =>
        CompareVersions(latest, current) switch
        {
            > 0 => "available", < 0 => "ahead", _ => "current"
        };

    static bool HasWindowsAsset(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return false;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var name = asset.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String ? nameEl.GetString() : null;
            if (name != null && Array.IndexOf(AssetNames, name) >= 0) return true;
        }
        return false;
    }

    async Task<UpdateResult> CheckReleases(CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesApi);
            request.Headers.UserAgent.ParseAdd("PhotoDesk/" + Current);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.CacheControl = new() { NoCache = true };
            using var response = await (client ?? Http).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return new("unavailable");
            if ((response.Content.Headers.ContentLength ?? 0) > MaxReleasesBytes) return new("invalid");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > MaxReleasesBytes) return new("invalid");
                buffer.Write(chunk, 0, read);
            }
            using var doc = JsonDocument.Parse(buffer.ToArray());
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return new("invalid");
            string? bestVersion = null, bestTag = null;
            foreach (var release in doc.RootElement.EnumerateArray())
            {
                if (release.ValueKind != JsonValueKind.Object) continue;
                if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
                var tag = release.TryGetProperty("tag_name", out var tagEl) && tagEl.ValueKind == JsonValueKind.String ? tagEl.GetString() : null;
                if (string.IsNullOrEmpty(tag)) continue;
                var version = tag.StartsWith('v') ? tag[1..] : tag;
                if (!IsValidVersion(version) || !HasWindowsAsset(release)) continue;
                if (bestVersion == null || CompareVersions(version, bestVersion) > 0)
                {
                    bestVersion = version;
                    bestTag = tag;
                }
            }
            if (bestVersion == null || bestTag == null) return new("invalid");
            var state = Compare(bestVersion, Current);
            if (state != "available") return new(state, bestVersion);
            downloadPage = Tags + bestTag;
            latestTag = bestTag;
            latestVersion = bestVersion;
            return new(state, bestVersion, CanDownload: true);
        }
        catch (JsonException) { return new("invalid"); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            return new("offline");
        }
    }

    internal static bool IsAllowedDownloadUri(Uri? uri)
    {
        if (uri == null || !uri.IsAbsoluteUri || !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            return false;
        var host = uri.Host.ToLowerInvariant();
        return host == "github.com"
            || (host.EndsWith(".githubusercontent.com", StringComparison.Ordinal) && host.Length > ".githubusercontent.com".Length);
    }

    internal static string? ParseSha256(string? text, string assetName)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(assetName)) return null;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length < 66) continue;
            var space = line.IndexOfAny([' ', '\t']);
            if (space != 64) continue;
            var hash = line[..64];
            if (!hash.All(Uri.IsHexDigit)) continue;
            var name = line[space..].Trim();
            if (name.StartsWith('*')) name = name[1..];
            var baseName = Path.GetFileName(name.Replace('\\', '/'));
            if (string.Equals(name, assetName, StringComparison.Ordinal) ||
                string.Equals(baseName, assetName, StringComparison.Ordinal))
                return hash.ToLowerInvariant();
        }
        return null;
    }

    bool DetectInstalled() =>
        isInstalled?.Invoke() ?? File.Exists(Path.Combine(AppContext.BaseDirectory, "Uninstall.exe"));

    string ResolveDownloadDirectory(bool installed)
    {
        if (downloadRoot != null)
        {
            var custom = downloadRoot();
            Directory.CreateDirectory(custom);
            return custom;
        }
        if (!installed)
        {
            var userDownloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (Directory.Exists(userDownloads)) return userDownloads;
        }
        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoDesk", "updates");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    public async Task<UpdateResult> Check(CancellationToken ct, bool includePrerelease = false)
    {
        downloadPage = Latest;
        latestTag = null;
        latestVersion = null;
        downloadedPath = null;
        if (includePrerelease) return await CheckReleases(ct);
        try
        {
            // GitHub's latest release page redirects to the tag.
            using var request = new HttpRequestMessage(HttpMethod.Head, Latest);
            request.Headers.UserAgent.ParseAdd("PhotoDesk/" + Current);
            request.Headers.CacheControl = new() { NoCache = true };
            using var response = await (client ?? Http).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.MovedPermanently or
                HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                return new("unavailable");
            var location = response.Headers.Location?.OriginalString;
            if (location == null || !location.StartsWith(Tags, StringComparison.Ordinal)) return new("invalid");
            var tag = location[Tags.Length..];
            var version = tag.StartsWith('v') ? tag[1..] : tag;
            if (!IsValidVersion(version) || version.Contains('-'))
                return new("invalid");
            var state = Compare(version, Current);
            if (state == "available")
            {
                downloadPage = Tags + tag;
                latestTag = tag;
                latestVersion = version;
                return new(state, version, CanDownload: true);
            }
            return new(state, version, CanDownload: false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return new("offline");
        }
    }

    async Task<HttpResponseMessage> SendAllowedGetAsync(HttpClient http, Uri initial, CancellationToken ct)
    {
        var current = initial;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!IsAllowedDownloadUri(current))
                throw new InvalidOperationException("下载地址不受信任。");
            using var req = new HttpRequestMessage(HttpMethod.Get, current);
            req.Headers.UserAgent.ParseAdd("PhotoDesk/" + Current);
            req.Headers.CacheControl = new() { NoCache = true };
            var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (res.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var next = res.Headers.Location;
                res.Dispose();
                if (next == null) throw new HttpRequestException("下载重定向无效。");
                current = next.IsAbsoluteUri ? next : new Uri(current, next);
                continue;
            }
            return res;
        }
        throw new HttpRequestException("下载重定向次数过多。");
    }

    public async Task<UpdateDownloadEvent> DownloadAsync(Action<UpdateDownloadEvent>? progress, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(latestTag) || string.IsNullOrEmpty(latestVersion))
            return new("failed", Message: "没有可下载的新版本，请先重新检查更新。");

        var installed = DetectInstalled();
        string[] candidates = installed
            ? ["PhotoDesk-Windows-x64-Setup.exe", "PhotoDesk-Setup.exe"]
            : ["PhotoDesk-Windows-x64.exe", "PhotoDesk.exe"];

        var http = client ?? DownloadHttp;
        string? matchedAsset = null;
        HttpResponseMessage? response = null;
        string? partPath = null;
        downloadedPath = null;

        try
        {
            foreach (var candidate in candidates)
            {
                ct.ThrowIfCancellationRequested();
                var uri = new Uri(Downloads + latestTag + "/" + candidate);
                var res = await SendAllowedGetAsync(http, uri, ct);
                if (res.StatusCode == HttpStatusCode.NotFound)
                {
                    res.Dispose();
                    continue;
                }
                response = res;
                matchedAsset = candidate;
                break;
            }

            if (response == null || matchedAsset == null)
                return new("failed", Message: "未找到当前平台的安装包，请前往 GitHub 手动下载。", Detail: "发布包中缺少 Windows 安装文件。");

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                    return new("failed",
                        Message: "直接下载失败，当前网络可能无法直连，可重试或前往 GitHub 手动下载。",
                        Detail: $"服务器返回 HTTP {(int)response.StatusCode}。");

                var total = response.Content.Headers.ContentLength ?? 0;
                if (total > MaxDownloadBytes)
                    return new("failed", Message: "安装包大小超出安全限制，请前往 GitHub 核对。", Detail: "文件体积超过 256 MB 限制。");

                var dir = ResolveDownloadDirectory(installed);
                var fileName = installed
                    ? $"PhotoDesk-{latestVersion}-Setup.exe"
                    : $"PhotoDesk-{latestVersion}-Windows-x64.exe";
                var finalPath = Path.Combine(dir, fileName);
                partPath = finalPath + ".part";

                progress?.Invoke(new("downloading", 0, total));

                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long received = 0;
                var watch = Stopwatch.StartNew();
                long lastReportMs = 0;

                await using (var src = await response.Content.ReadAsStreamAsync(ct))
                await using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    var buffer = new byte[65536];
                    while (true)
                    {
                        var read = await src.ReadAsync(buffer, ct);
                        if (read == 0) break;
                        received += read;
                        if (received > MaxDownloadBytes)
                            throw new InvalidOperationException("文件体积超过 256 MB 限制。");
                        sha.AppendData(buffer, 0, read);
                        await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                        var nowMs = watch.ElapsedMilliseconds;
                        if (nowMs - lastReportMs >= 150 || (total > 0 && received >= total))
                        {
                            lastReportMs = nowMs;
                            progress?.Invoke(new("downloading", received, total));
                        }
                    }
                }

                if (received == 0 || (total > 0 && received != total))
                {
                    TryDelete(partPath);
                    return new("failed", Message: "下载中断，文件不完整，可重试或前往 GitHub 手动下载。", Detail: "文件下载不完整。");
                }

                ct.ThrowIfCancellationRequested();
                progress?.Invoke(new("verifying", received, total));

                var actualHash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                using (var sumRes = await SendAllowedGetAsync(http, new Uri(Downloads + latestTag + "/" + ChecksumAsset), ct))
                {
                    if (sumRes.StatusCode == HttpStatusCode.OK)
                    {
                        var sumLen = sumRes.Content.Headers.ContentLength ?? 0;
                        if (sumLen > MaxChecksumBytes)
                            throw new InvalidOperationException("校验文件过大。");
                        var sumBytes = await sumRes.Content.ReadAsByteArrayAsync(ct);
                        if (sumBytes.Length > MaxChecksumBytes)
                            throw new InvalidOperationException("校验文件过大。");
                        var expected = ParseSha256(System.Text.Encoding.UTF8.GetString(sumBytes), matchedAsset);
                        if (expected != null && !string.Equals(expected, actualHash, StringComparison.OrdinalIgnoreCase))
                        {
                            TryDelete(partPath);
                            return new("failed",
                                Message: "安装包校验失败，请重试或前往 GitHub 手动下载。",
                                Detail: "SHA-256 校验不匹配。");
                        }
                    }
                    else if (sumRes.StatusCode != HttpStatusCode.NotFound)
                    {
                        TryDelete(partPath);
                        return new("failed",
                            Message: "无法获取校验文件，可重试或前往 GitHub 手动下载。",
                            Detail: $"校验文件返回 HTTP {(int)sumRes.StatusCode}。");
                    }
                }

                File.Move(partPath, finalPath, overwrite: true);
                partPath = null;
                downloadedPath = finalPath;
                downloadedIsInstaller = installed;

                return installed
                    ? new("ready", received, total,
                        Message: $"新版本 v{latestVersion} 安装包已下载并校验完成。",
                        ActionLabel: "立即安装")
                    : new("ready", received, total,
                        Message: $"新版本 v{latestVersion} 已下载到「下载」文件夹并校验完成。",
                        ActionLabel: "打开所在文件夹");
            }
        }
        catch (OperationCanceledException)
        {
            TryDelete(partPath);
            return new("cancelled");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
        {
            TryDelete(partPath);
            return new("failed",
                Message: "直接下载失败，当前网络可能无法直连，可重试或前往 GitHub 手动下载。",
                Detail: ex.Message);
        }
    }

    public (bool Ok, bool LaunchedInstaller, string? Error) InstallDownloaded()
    {
        if (string.IsNullOrEmpty(downloadedPath) || !File.Exists(downloadedPath))
            return (false, false, "安装包不可用，请重新下载。");
        try
        {
            if (openInstaller != null)
                return (openInstaller(downloadedPath), downloadedIsInstaller, null);
            if (downloadedIsInstaller)
            {
                Process.Start(new ProcessStartInfo(downloadedPath) { UseShellExecute = true })?.Dispose();
                return (true, true, null);
            }
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{downloadedPath}\"") { UseShellExecute = true })?.Dispose();
            return (true, false, null);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return (false, downloadedIsInstaller, "无法打开已下载的安装包，请手动前往下载目录查看。");
        }
    }

    public bool OpenRelease()
    {
        try
        {
            if (launch != null) launch(downloadPage);
            else Process.Start(new ProcessStartInfo(downloadPage) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return false; }
    }

    static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
