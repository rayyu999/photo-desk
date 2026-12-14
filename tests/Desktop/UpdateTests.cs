using System.Net;
using System.Net.Http;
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
        Check(Updates.Current == typeof(Updates).Assembly.GetName().Version!.ToString(3), "version from app");
        Check(Updates.Compare("0.10.0", "0.9.9") == "available", "numeric version order");
        location = Releases + "tag/v99.1.2";
        var available = await updates.Check(default);
        Check(available == new UpdateResult("available", "99.1.2") && opened == null, "check never opens a browser");
        Check(updates.OpenRelease() && opened == location, "open specific release on request");
        location = Releases + "tag/v" + Updates.Current;
        Check((await updates.Check(default)).State == "current", "same version");
        location = Releases + "tag/0.0.1";
        Check((await updates.Check(default)).State == "ahead", "newer local build");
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
    }
}
