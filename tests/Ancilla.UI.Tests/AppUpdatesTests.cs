using System.Net;
using Ancilla.Core;
using Ancilla.Testing;
using Ancilla.UI.Services;

namespace Ancilla.UI.Tests;

public sealed class AppUpdatesTests : IDisposable
{
    private readonly Harness _h = new();
    private readonly FakeReleases _releases = new();
    private readonly ManualClock _clock = new();
    private readonly Installed _installed = new() { Version = AppVersion.ParseOrNull("1.1.0") };

    private sealed class Installed : IInstalledRelease
    {
        public AppVersion? Version { get; set; }
    }

    private AppUpdates Updates() => new(_releases.Factory, _h.Settings, _installed, _h.Diagnostics, _clock);

    public void Dispose() => _h.Dispose();

    [Fact]
    public async Task A_newer_release_is_offered()
    {
        _releases.Add("v1.2.0").Add("v1.1.0");
        var updates = Updates();
        await updates.CheckAsync();
        Assert.Equal("v1.2.0", updates.Offered?.Tag);
        Assert.Equal(_clock.Now, updates.LastChecked);
        Assert.False(updates.LastCheckFailed);
    }

    [Fact]
    public async Task Nothing_is_offered_when_this_is_the_newest()
    {
        _releases.Add("v1.1.0").Add("v1.0.0");
        var updates = Updates();
        await updates.CheckAsync();
        Assert.Null(updates.Offered);
        Assert.Null(updates.Newest);
        Assert.NotNull(updates.LastChecked);
    }

    [Fact]
    public async Task It_checks_at_most_once_a_day_and_remembers_the_answer_between_runs()
    {
        _releases.Add("v1.2.0");
        await Updates().CheckAsync();
        Assert.Single(_releases.Requests);

        // The next launch, an hour later: no request, and the banner still shows.
        _clock.Advance(TimeSpan.FromHours(1));
        var next = Updates();
        await next.CheckAsync();
        Assert.Single(_releases.Requests);
        Assert.Equal("v1.2.0", next.Offered?.Tag);

        _clock.Advance(TimeSpan.FromDays(1));
        await Updates().CheckAsync();
        Assert.Equal(2, _releases.Requests.Count);
    }

    [Fact]
    public async Task Check_now_ignores_the_day()
    {
        _releases.Add("v1.1.0");
        var updates = Updates();
        await updates.CheckAsync();
        _releases.Add("v1.2.0");
        await updates.CheckAsync(now: true);
        Assert.Equal(2, _releases.Requests.Count);
        Assert.Equal("v1.2.0", updates.Offered?.Tag);
    }

    [Fact]
    public async Task A_clock_that_went_backwards_does_not_stop_checks()
    {
        _releases.Add("v1.1.0");
        await Updates().CheckAsync();
        _clock.Advance(TimeSpan.FromDays(-3));
        await Updates().CheckAsync();
        Assert.Equal(2, _releases.Requests.Count);
    }

    [Fact]
    public async Task Pre_releases_are_offered_only_when_opted_in()
    {
        _releases.Add("v1.2.0-beta.1", preRelease: true).Add("v1.1.0");
        var updates = Updates();
        await updates.CheckAsync();
        Assert.Null(updates.Offered);

        updates.PreReleases = true;
        Assert.Null(updates.LastChecked);   // forgotten, so the next check reads the list again
        await updates.CheckAsync();
        Assert.Equal("v1.2.0-beta.1", updates.Offered?.Tag);

        updates.PreReleases = false;
        Assert.Null(updates.Offered);
    }

    [Fact]
    public async Task Dismissing_hides_that_release_until_a_newer_one()
    {
        _releases.Add("v1.2.0");
        var updates = Updates();
        await updates.CheckAsync();
        updates.Dismiss(updates.Offered!);
        Assert.Null(updates.Offered);
        Assert.Equal("v1.2.0", updates.Newest?.Tag);   // Settings still says it's there

        _releases.Releases.Insert(0, new("v1.3.0"));
        await Updates().CheckAsync(now: true);
        Assert.Equal("v1.3.0", Updates().Offered?.Tag);
    }

    [Fact]
    public async Task Turned_off_it_never_asks_and_offers_nothing()
    {
        _releases.Add("v1.2.0");
        var updates = Updates();
        await updates.CheckAsync();
        updates.Enabled = false;
        Assert.Null(updates.Offered);
        Assert.False(_h.Settings.CheckForUpdates);

        _clock.Advance(TimeSpan.FromDays(2));
        await Updates().CheckAsync();
        Assert.Single(_releases.Requests);
    }

    [Fact]
    public async Task A_build_that_is_not_a_release_never_asks()
    {
        _installed.Version = null;
        _releases.Add("v1.2.0");
        var updates = Updates();
        await updates.CheckAsync();
        await updates.CheckAsync(now: true);
        Assert.False(updates.IsAvailable);
        Assert.Empty(_releases.Requests);
        Assert.Null(updates.Offered);
    }

    [Fact]
    public async Task After_updating_the_old_answer_offers_nothing()
    {
        _releases.Add("v1.2.0");
        await Updates().CheckAsync();
        _installed.Version = AppVersion.ParseOrNull("1.2.0");
        Assert.Null(Updates().Offered);
    }

    public static TheoryData<string> Failures() => ["offline", "403", "429", "500", "not json", "not a list"];

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_failed_check_is_quiet_and_tried_again_next_time(string how)
    {
        switch (how)
        {
            case "offline": _releases.Offline = true; break;
            case "not json": _releases.Body = "<html>Unicorn!</html>"; break;
            case "not a list": _releases.Body = "{\"message\":\"API rate limit exceeded\"}"; break;
            default: _releases.Status = (HttpStatusCode)int.Parse(how); break;
        }
        var updates = Updates();
        var changed = 0;
        updates.Changed += () => changed++;

        await updates.CheckAsync();   // doesn't throw

        Assert.True(updates.LastCheckFailed);
        Assert.Null(updates.LastChecked);
        Assert.Null(updates.Offered);
        Assert.Equal(1, changed);
        Assert.Contains("Update check failed", File.ReadAllText(Directory.GetFiles(_h.Log.Folder).Single()));

        // Not remembered as a check, so the next launch tries again.
        _releases.Offline = false;
        _releases.Status = null;
        _releases.Body = null;
        _releases.Add("v1.2.0");
        await updates.CheckAsync();
        Assert.False(updates.LastCheckFailed);
        Assert.Equal("v1.2.0", updates.Offered?.Tag);
    }

    [Fact]
    public async Task One_check_runs_at_a_time()
    {
        _releases.Add("v1.2.0");
        _releases.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = Updates();
        var first = updates.CheckAsync();
        var second = updates.CheckAsync(now: true);
        Assert.True(updates.Checking);
        Assert.Same(first, second);
        _releases.Hold.SetResult();
        await first;
        Assert.False(updates.Checking);
        Assert.Single(_releases.Requests);
    }

    [Fact]
    public async Task Long_release_notes_are_cut()
    {
        _releases.Add("v1.2.0", notes: new string('x', AppUpdates.NotesLimit * 2));
        var updates = Updates();
        await updates.CheckAsync();
        Assert.Equal(AppUpdates.NotesLimit + 1, updates.Offered!.Notes.Length);
        Assert.EndsWith("…", updates.Offered.Notes);
    }
}
