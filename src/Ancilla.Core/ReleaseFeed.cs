using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ancilla.Core;

/// <summary>A published release of Ancilla, as GitHub Releases lists it.</summary>
/// <param name="Page">The release's page on github.com, where the installer and its checksums are.</param>
/// <param name="Notes">The release notes as written (Markdown), or empty.</param>
public sealed record AppRelease(AppVersion Version, string Tag, string Name, Uri Page, string Notes, DateTimeOffset? Published);

/// <summary>
/// Ancilla's releases, from the public GitHub Releases API. The request carries no token, cookie or
/// anything about the user: just a generic User-Agent, which GitHub requires.
/// </summary>
public sealed class ReleaseFeed(HttpClient http)
{
    public const string Repository = "stuartmccoll/ancilla";

    /// <summary>The list of releases, newest first. Unauthenticated, it allows 60 requests an hour per address.</summary>
    public static readonly Uri Endpoint = new($"https://api.github.com/repos/{Repository}/releases?per_page=20");

    /// <summary>Where every release is listed, for a release whose own page couldn't be trusted.</summary>
    public static readonly Uri ReleasesPage = new($"https://github.com/{Repository}/releases");

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>The published releases whose tags are versions, drafts left out.</summary>
    /// <exception cref="HttpRequestException">Offline, rate-limited, or any answer other than 200.</exception>
    /// <exception cref="TaskCanceledException">It took longer than 15 seconds.</exception>
    /// <exception cref="JsonException">The answer wasn't a list of releases.</exception>
    public async Task<IReadOnlyList<AppRelease>> GetAsync(CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        using var req = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("Ancilla", null));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var res = await http.SendAsync(req, timeout.Token);
        res.EnsureSuccessStatusCode();
        var list = await res.Content.ReadFromJsonAsync<List<GitHubRelease?>>(timeout.Token)
            ?? throw new JsonException("The releases list was null.");
        return list.OfType<GitHubRelease>().Where(r => !r.Draft).Select(ToRelease).OfType<AppRelease>().ToList();
    }

    /// <summary>
    /// The newest release newer than <paramref name="installed"/>, or null. Pre-releases count only
    /// when <paramref name="includePreReleases"/> is set.
    /// </summary>
    public static AppRelease? Newest(IEnumerable<AppRelease> releases, AppVersion installed, bool includePreReleases) =>
        releases.Where(r => includePreReleases || !r.Version.IsPreRelease)
            .Where(r => r.Version > installed)
            .MaxBy(r => r.Version);

    private static AppRelease? ToRelease(GitHubRelease r)
    {
        if (!AppVersion.TryParse(r.TagName, out var version)) return null;
        // GitHub's own flag wins over the tag: a release marked pre-release is one, whatever it's called.
        if (r.PreRelease && !version.IsPreRelease) version = version with { PreRelease = "pre" };
        // The link is shown as a button, so it must be this repository's page on github.com and nothing else.
        var page = Uri.TryCreate(r.HtmlUrl, UriKind.Absolute, out var u)
                   && u.Scheme == Uri.UriSchemeHttps && u.Host == "github.com"
                   && u.AbsolutePath.StartsWith($"/{Repository}/releases/", StringComparison.Ordinal)
            ? u
            : ReleasesPage;
        return new(version, r.TagName!, string.IsNullOrWhiteSpace(r.Name) ? r.TagName! : r.Name.Trim(), page,
            r.Body?.Trim() ?? "", r.PublishedAt);
    }

    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name")] string? TagName,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("html_url")] string? HtmlUrl,
        [property: JsonPropertyName("body")] string? Body,
        [property: JsonPropertyName("draft")] bool Draft,
        [property: JsonPropertyName("prerelease")] bool PreRelease,
        [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt);
}
