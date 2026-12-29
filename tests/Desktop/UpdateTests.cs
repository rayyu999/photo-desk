using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using PhotoDesk;

internal static class UpdateTests
{
    internal const string Releases = "https://github.com/rayyu999/photo-desk/releases/";
    internal sealed class Stub(Func<CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (request.Method != HttpMethod.Head || request.RequestUri?.AbsoluteUri != Releases + "latest" ||
                request.Headers.Authorization != null || request.Content != null)
                throw new Exception("Unexpected update request");
            return respond(ct);
        }
    }

    sealed class RouterStub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            respond(request, ct);
    }

    internal static HttpResponseMessage Redirect(string location) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } };

    public static async Task Run()
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            Console.WriteLine("PASS update " + label);
        }
        string? opened = null;
        string location = Releases + "tag/v0.10.0";
        using var client = new HttpClient(new Stub(_ => Task.FromResult(Redirect(location))));
        var updates = new Updates(client, url => opened = url);
        var info = typeof(Updates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        Check(info != null && Updates.Current == info, "version from app");
        Check(Updates.Compare("0.10.0", "0.9.9") == "available", "numeric version order");
        Check(Updates.Compare("0.19.0-rc2", "0.19.0-rc1") == "available", "prerelease order");
        Check(Updates.Compare("0.19.0-rc10", "0.19.0-rc2") == "available", "prerelease numeric order");
        Check(Updates.Compare("0.19.0", "0.19.0-rc2") == "available", "stable above prerelease");
        Check(Updates.Compare("0.19.0-rc2", "0.19.0") == "ahead", "prerelease below stable");
        Check(Updates.Compare("0.19.0-rc2", "0.18.1") == "available", "prerelease above older stable");
        location = Releases + "tag/v99.1.2";
        var available = await updates.Check(default);
        Check(available == new UpdateResult("available", "99.1.2", true) && opened == null, "check never opens a browser");
        Check(updates.OpenRelease() && opened == location, "open specific release on request");
        location = Releases + "tag/v" + Updates.Current.Split('-')[0];
        var sameBase = await updates.Check(default);
        if (Updates.Current.Contains('-'))
            Check(sameBase == new UpdateResult("available", Updates.Current.Split('-')[0], true), "stable release available over prerelease");
        else
            Check(sameBase == new UpdateResult("current", Updates.Current, false), "same version");
        location = Releases + "tag/0.0.1";
        Check((await updates.Check(default)) == new UpdateResult("ahead", "0.0.1", false), "newer local build");
        foreach (var bad in new[] { "v9.2.3-rc.1", "9.0", "9.0.1.0", "v9.0.1/other", "v1.2.3?x", "01.2.3", "v999999999999.0.1" })
        {
            location = Releases + "tag/" + bad;
            Check((await updates.Check(default)).State == "invalid", "reject " + bad);
        }
        location = "https://github.com/other/photo-desk/releases/tag/v99.1.2";
        Check((await updates.Check(default)).State == "invalid" && updates.OpenRelease() &&
              opened == Releases + "latest", "no arbitrary redirects or stale link");
        using var failed = new HttpClient(new Stub(_ => throw new HttpRequestException()));
        var offline = new Updates(failed, _ => throw new System.ComponentModel.Win32Exception());
        Check((await offline.Check(default)).State == "offline" && !offline.OpenRelease(), "offline and browser unavailable");
        using var slow = new HttpClient(new Stub(_ => throw new TaskCanceledException()));
        Check((await new Updates(slow).Check(default)).State == "offline", "timeout");
        using var error = new HttpClient(new Stub(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden))));
        Check((await new Updates(error).Check(default)).State == "unavailable", "HTTP failure");

        // Release list including pre-releases
        const string api = "https://api.github.com/repos/rayyu999/photo-desk/releases?per_page=30";
        const string releasesJson = """
        [
          {"tag_name":"v99.1.1","draft":false,"prerelease":false,"assets":[{"name":"PhotoDesk-Windows-x64.exe"}]},
          {"tag_name":"v99.1.2-rc2","draft":false,"prerelease":true,"assets":[{"name":"PhotoDesk-Windows-x64-Setup.exe"}]},
          {"tag_name":"v99.1.2-rc10","draft":false,"prerelease":true,"assets":[{"name":"PhotoDesk-Windows-x64.exe"}]},
          {"tag_name":"v99.1.9-rc1","draft":false,"prerelease":true,"assets":[{"name":"Other.dmg"}]},
          {"tag_name":"v99.9.0","draft":true,"prerelease":false,"assets":[{"name":"PhotoDesk-Windows-x64.exe"}]}
        ]
        """;
        string? preOpened = null;
        using var preClient = new HttpClient(new RouterStub((req, _) =>
        {
            var u = req.RequestUri!.AbsoluteUri;
            if (req.Method == HttpMethod.Head && u == Releases + "latest")
                return Task.FromResult(Redirect(Releases + "tag/v99.1.1"));
            if (req.Method == HttpMethod.Get && u == api)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(releasesJson) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));
        var preUpdates = new Updates(preClient, url => preOpened = url);
        var stableOnly = await preUpdates.Check(default);
        Check(stableOnly == new UpdateResult("available", "99.1.1", true), "stable check ignores prereleases");
        var latestPre = await preUpdates.Check(default, includePrerelease: true);
        Check(latestPre == new UpdateResult("available", "99.1.2-rc10", true), "prerelease list picks highest with asset");
        Check(preUpdates.OpenRelease() && preOpened == Releases + "tag/v99.1.2-rc10", "prerelease release page");
        using var badApi = new HttpClient(new RouterStub((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") })));
        Check((await new Updates(badApi).Check(default, includePrerelease: true)).State == "invalid", "reject malformed release list");

        // URL allowlist and SHA-256 parsing
        Check(Updates.IsAllowedDownloadUri(new Uri("https://github.com/rayyu999/photo-desk/releases/download/v99.1.2/PhotoDesk-Windows-x64-Setup.exe")), "allow github.com");
        Check(Updates.IsAllowedDownloadUri(new Uri("https://objects.githubusercontent.com/abc")), "allow objects.githubusercontent.com");
        Check(!Updates.IsAllowedDownloadUri(new Uri("http://github.com/abc")), "reject http");
        Check(!Updates.IsAllowedDownloadUri(new Uri("https://evil.example/abc")), "reject untrusted host");
        Check(!Updates.IsAllowedDownloadUri(new Uri("https://githubusercontent.com/abc")), "reject bare githubusercontent");

        var payload = Encoding.UTF8.GetBytes("fake-installer-binary-payload-v99.1.2");
        var payloadSha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var sumsBody = $"{payloadSha}  PhotoDesk-Windows-x64-Setup.exe\n{payloadSha} *PhotoDesk-Windows-x64.exe\n";
        Check(Updates.ParseSha256(sumsBody, "PhotoDesk-Windows-x64-Setup.exe") == payloadSha, "parse sha256");

        var tempDir = Path.Combine(Path.GetTempPath(), "photodesk-update-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string? launchedPath = null;
            using var dlClient = new HttpClient(new RouterStub((req, _) =>
            {
                var u = req.RequestUri!.AbsoluteUri;
                if (req.Method == HttpMethod.Head && u == Releases + "latest")
                    return Task.FromResult(Redirect(Releases + "tag/v99.1.2"));
                if (u == Releases + "download/v99.1.2/PhotoDesk-Windows-x64-Setup.exe")
                    return Task.FromResult(Redirect("https://objects.githubusercontent.com/release/setup.exe"));
                if (u == "https://objects.githubusercontent.com/release/setup.exe")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
                if (u == Releases + "download/v99.1.2/SHA256SUMS.txt")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sumsBody) });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }));
            var installerUpdates = new Updates(dlClient, isInstalled: () => true, downloadRoot: () => tempDir,
                openInstaller: path => { launchedPath = path; return true; });
            Check((await installerUpdates.Check(default)).CanDownload, "check marks downloadable");
            var events = new List<string>();
            var ready = await installerUpdates.DownloadAsync(ev => events.Add(ev.State), default);
            Check(ready.State == "ready" && ready.ActionLabel == "立即安装" && events.Contains("downloading") && events.Contains("verifying"), "direct download + sha256 ok");
            var (ok, launchedInst, _) = installerUpdates.InstallDownloaded();
            Check(ok && launchedInst && launchedPath != null && File.Exists(launchedPath), "install downloaded setup");

            // Checksum mismatch deletes file and fails
            using var badHashClient = new HttpClient(new RouterStub((req, _) =>
            {
                var u = req.RequestUri!.AbsoluteUri;
                if (req.Method == HttpMethod.Head && u == Releases + "latest")
                    return Task.FromResult(Redirect(Releases + "tag/v99.1.2"));
                if (u == Releases + "download/v99.1.2/PhotoDesk-Windows-x64.exe")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
                if (u == Releases + "download/v99.1.2/SHA256SUMS.txt")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('0', 64) + "  PhotoDesk-Windows-x64.exe\n") });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }));
            var badHashUpdates = new Updates(badHashClient, isInstalled: () => false, downloadRoot: () => tempDir);
            await badHashUpdates.Check(default);
            var badRes = await badHashUpdates.DownloadAsync(null, default);
            Check(badRes.State == "failed" && (badRes.Detail?.Contains("SHA-256") ?? false), "reject sha256 mismatch");

            // Untrusted redirect rejected
            using var evilClient = new HttpClient(new RouterStub((req, _) =>
            {
                var u = req.RequestUri!.AbsoluteUri;
                if (req.Method == HttpMethod.Head && u == Releases + "latest")
                    return Task.FromResult(Redirect(Releases + "tag/v99.1.2"));
                return Task.FromResult(Redirect("https://evil.example/malware.exe"));
            }));
            var evilUpdates = new Updates(evilClient, isInstalled: () => false, downloadRoot: () => tempDir);
            await evilUpdates.Check(default);
            var evilRes = await evilUpdates.DownloadAsync(null, default);
            Check(evilRes.State == "failed", "reject untrusted redirect");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
