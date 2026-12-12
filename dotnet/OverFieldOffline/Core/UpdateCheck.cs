using System.Reflection;
using System.Text.Json;

namespace OverFieldOffline.Core;

/// <summary>
/// New version notice: at start the tool asks GitHub for the latest release of this project
/// (GET api.github.com/repos/{Repo}/releases/latest, no account data sent; a fixed User-Agent) and compares its tag
/// (v0.4.5) with the running build. Off with config CheckUpdate = false; no network -> nothing happens.
/// </summary>
public static class UpdateCheck
{
    public const string Repo = "KAZU-Gamer/OverField-offline-archive";
    public const string ReleasesUrl = "https://github.com/" + Repo + "/releases";

    public sealed record Release(Version Version, string Tag, string Url);

    /// <summary>The running build (csproj Version, e.g. 0.4.5).</summary>
    public static Version Current { get; } = Norm(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0));
    static readonly Version Raw = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
    /// <summary>The version as shown: 0.5 for 0.5.0, 0.4.9 for 0.4.9, 0.5.0.1 for a local build 0.5.0.1 (compared as 0.5.0).</summary>
    public static string Label => Raw.Revision > 0 ? Raw.ToString(4) : Current.Build == 0 ? Current.ToString(2) : Current.ToString(3);

    static Version Norm(Version v) => new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));

    /// <summary>"v0.4.5" / "0.4" -> 0.4.5 / 0.4.0; null when the tag is not a version.</summary>
    public static Version? ParseTag(string? tag)
    {
        var t = (tag ?? "").Trim().TrimStart('v', 'V');
        var core = new string(t.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        if (core.Count(c => c == '.') == 0) core += ".0";
        return Version.TryParse(core, out var v) ? Norm(v) : null;
    }

    /// <summary>The latest release when it is newer than this build, else null (also on any error / timeout).</summary>
    public static async Task<Release?> NewerAsync(string? apiUrl = null, CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("OverFieldOfflineToolkit");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var url = apiUrl ?? Environment.GetEnvironmentVariable("OF_UPDATE_URL") ?? $"https://api.github.com/repos/{Repo}/releases/latest";
            using var doc = JsonDocument.Parse(await http.GetStringAsync(url, ct));
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var tg) ? tg.GetString() : null;
            var page = root.TryGetProperty("html_url", out var h) ? h.GetString() : null;
            if (ParseTag(tag) is not { } v || v <= Current) return null;
            return new Release(v, tag!, string.IsNullOrEmpty(page) ? ReleasesUrl : page!);
        }
        catch { return null; }
    }
}
