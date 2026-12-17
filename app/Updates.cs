using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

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
    const string ChecksumAsset = "SHA256SUMS.txt";
    const long MaxDownloadBytes = 256L * 1024 * 1024;
    const int MaxChecksumBytes = 65536;
    const int MaxRedirects = 5;

    public static string Current => typeof(Updates).Assembly.GetName().Version!.ToString(3);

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

    internal static string Compare(string latest, string current) =>
        Version.Parse(latest).CompareTo(Version.Parse(current)) switch
        {
            > 0 => "available", < 0 => "ahead", _ => "current"
        };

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

    public async Task<UpdateResult> Check(CancellationToken ct)
    {
        downloadPage = Latest;
        latestTag = null;
        latestVersion = null;
        downloadedPath = null;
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
            if (!Version.TryParse(version, out var parsed) || parsed.Build < 0 || parsed.ToString(3) != version)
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
