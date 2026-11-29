using System.Net;
using System.Text.Json;
using Ancilla.Testing;

namespace Ancilla.Core.Tests;

public class AppVersionTests
{
    [Theory]
    [InlineData("1.2.3", 1, 2, 3, null)]
    [InlineData("v1.2.3", 1, 2, 3, null)]
    [InlineData("1.2.3-beta.1", 1, 2, 3, "beta.1")]
    [InlineData("1.2.3+abc123", 1, 2, 3, null)]
    [InlineData("1.2.3-rc.2+abc123", 1, 2, 3, "rc.2")]
    [InlineData("10.0.117", 10, 0, 117, null)]
    public void Tags_and_build_versions_parse(string text, int major, int minor, int patch, string? pre)
    {
        Assert.True(AppVersion.TryParse(text, out var v));
        Assert.Equal(new AppVersion(major, minor, patch, pre), v);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("1.2.x")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3-beta..1")]
    [InlineData("1.-2.3")]
    [InlineData("unknown")]
    [InlineData("1.2.99999999999")]
    public void Anything_else_does_not(string? text) => Assert.False(AppVersion.TryParse(text, out _));

    [Theory]
    // Each is older than the next, as Semantic Versioning orders them.
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1")]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta")]
    [InlineData("1.0.0-alpha.beta", "1.0.0-beta")]
    [InlineData("1.0.0-beta", "1.0.0-beta.2")]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11")]
    [InlineData("1.0.0-beta.11", "1.0.0-rc.1")]
    [InlineData("1.0.0-rc.1", "1.0.0")]
    [InlineData("1.0.0", "1.0.1")]
    [InlineData("1.0.9", "1.1.0")]
    [InlineData("1.9.0", "1.10.0")]
    [InlineData("1.10.0", "2.0.0")]
    public void Versions_are_ordered_numerically_with_pre_releases_first(string older, string newer)
    {
        var a = AppVersion.ParseOrNull(older)!;
        var b = AppVersion.ParseOrNull(newer)!;
        Assert.True(a < b);
        Assert.True(b > a);
        Assert.Equal(-1, Math.Sign(a.CompareTo(b)));
    }

    [Fact]
    public void Build_metadata_does_not_make_a_version_newer()
    {
        Assert.Equal(0, AppVersion.ParseOrNull("1.2.0+one")!.CompareTo(AppVersion.ParseOrNull("v1.2.0+two")));
        Assert.Equal("1.2.0-beta.1", AppVersion.ParseOrNull("v1.2.0-beta.1+sha")!.ToString());
    }
}

public class ReleaseFeedTests
{
    private static readonly AppVersion Installed = AppVersion.ParseOrNull("1.1.0")!;

    private static AppRelease R(string tag) => new(AppVersion.ParseOrNull(tag)!, tag, tag, ReleaseFeed.ReleasesPage, "", null);

    [Fact]
    public void The_newest_newer_release_is_offered()
    {
        var newest = ReleaseFeed.Newest([R("v1.0.0"), R("v1.2.0"), R("v1.1.1"), R("v1.1.0")], Installed, includePreReleases: false);
        Assert.Equal("v1.2.0", newest?.Tag);
    }

    [Fact]
    public void Nothing_is_offered_when_this_is_the_newest()
    {
        Assert.Null(ReleaseFeed.Newest([R("v1.0.0"), R("v1.1.0")], Installed, includePreReleases: false));
        Assert.Null(ReleaseFeed.Newest([], Installed, includePreReleases: false));
    }

    [Fact]
    public void Pre_releases_are_ignored_unless_opted_in()
    {
        AppRelease[] releases = [R("v1.3.0-beta.1"), R("v1.2.0")];
        Assert.Equal("v1.2.0", ReleaseFeed.Newest(releases, Installed, includePreReleases: false)?.Tag);
        Assert.Equal("v1.3.0-beta.1", ReleaseFeed.Newest(releases, Installed, includePreReleases: true)?.Tag);
        // A pre-release of the version you have is older than it.
        Assert.Null(ReleaseFeed.Newest([R("v1.1.0-rc.1")], Installed, includePreReleases: true));
    }

    [Fact]
    public void A_pre_release_build_is_offered_its_release()
    {
        var beta = AppVersion.ParseOrNull("1.2.0-beta.2")!;
        Assert.Equal("v1.2.0", ReleaseFeed.Newest([R("v1.2.0"), R("v1.2.0-beta.3")], beta, includePreReleases: false)?.Tag);
    }

    [Fact]
    public async Task The_list_is_read_without_anything_about_the_user()
    {
        var fake = new FakeReleases().Add("v1.2.0", notes: "Noble Team's favourite release.").Add("v1.1.0");
        var releases = await new ReleaseFeed(fake.CreateClient()).GetAsync();

        Assert.Equal(["v1.2.0", "v1.1.0"], releases.Select(r => r.Tag));
        Assert.Equal("Ancilla 1.2.0", releases[0].Name);
        Assert.Equal("Noble Team's favourite release.", releases[0].Notes);
        Assert.Equal(new Uri("https://github.com/stuartmccoll/ancilla/releases/tag/v1.2.0"), releases[0].Page);

        var req = Assert.Single(fake.Requests);
        Assert.Equal(ReleaseFeed.Endpoint, req.RequestUri);
        Assert.Equal("Ancilla", req.Headers.UserAgent.ToString());
        Assert.Null(req.Headers.Authorization);
        Assert.False(req.Headers.Contains("Cookie"));
        Assert.False(req.Headers.Contains("x-343-authorization-spartan"));
        Assert.Equal(["Accept", "User-Agent", "X-GitHub-Api-Version"], req.Headers.Select(h => h.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Drafts_and_tags_that_are_not_versions_are_left_out()
    {
        var fake = new FakeReleases();
        fake.Releases.Add(new("v9.0.0", Draft: true));
        fake.Releases.Add(new("nightly"));
        fake.Releases.Add(new("v1.2.0"));
        var releases = await new ReleaseFeed(fake.CreateClient()).GetAsync();
        Assert.Equal(["v1.2.0"], releases.Select(r => r.Tag));
    }

    [Fact]
    public async Task A_release_marked_as_a_pre_release_is_one_whatever_its_tag()
    {
        var fake = new FakeReleases().Add("v1.2.0", preRelease: true);
        var release = Assert.Single(await new ReleaseFeed(fake.CreateClient()).GetAsync());
        Assert.True(release.Version.IsPreRelease);
        Assert.Null(ReleaseFeed.Newest([release], Installed, includePreReleases: false));
    }

    [Theory]
    [InlineData("https://example.com/stuartmccoll/ancilla/releases/tag/v1.2.0")]
    [InlineData("http://github.com/stuartmccoll/ancilla/releases/tag/v1.2.0")]
    [InlineData("https://github.com/someone-else/ancilla/releases/tag/v1.2.0")]
    [InlineData("javascript:alert(1)")]
    [InlineData("not a url")]
    public async Task A_link_anywhere_but_the_repositorys_releases_becomes_the_releases_page(string page)
    {
        var fake = new FakeReleases();
        fake.Releases.Add(new("v1.2.0", Page: page));
        var release = Assert.Single(await new ReleaseFeed(fake.CreateClient()).GetAsync());
        Assert.Equal(ReleaseFeed.ReleasesPage, release.Page);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]          // GitHub's unauthenticated rate limit
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task A_refusal_is_an_http_request_exception(HttpStatusCode status)
    {
        var fake = new FakeReleases { Status = status };
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => new ReleaseFeed(fake.CreateClient()).GetAsync());
        Assert.Equal(status, ex.StatusCode);
    }

    [Theory]
    [InlineData("{\"message\": \"Not Found\"}")]
    [InlineData("null")]
    [InlineData("<html>")]
    public async Task An_answer_that_is_not_a_list_is_a_json_exception(string body)
    {
        var fake = new FakeReleases { Body = body };
        await Assert.ThrowsAsync<JsonException>(() => new ReleaseFeed(fake.CreateClient()).GetAsync());
    }
}
