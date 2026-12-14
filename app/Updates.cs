using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http;

namespace PhotoDesk;

internal sealed record UpdateResult(string State, string? Latest = null);

internal sealed class Updates(HttpClient? client = null, Action<string>? launch = null)
{
    const string Releases = "https://github.com/rayyu999/photo-desk/releases/";
    const string Latest = Releases + "latest";
    const string Tags = Releases + "tag/";
    public static string Current => typeof(Updates).Assembly.GetName().Version!.ToString(3);
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(10)
    };
    string downloadPage = Latest;

    internal static string Compare(string latest, string current) =>
        Version.Parse(latest).CompareTo(Version.Parse(current)) switch
        {
            > 0 => "available", < 0 => "ahead", _ => "current"
        };

    public async Task<UpdateResult> Check(CancellationToken ct)
    {
        downloadPage = Latest;
        try
        {
            // GitHub's latest release page redirects to the tag. Read just the
            // headers, never follow a server-provided URL or download a binary.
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
            if (state == "available") downloadPage = Tags + tag;
            return new(state, version);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return new("offline");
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
}
