using System.Text.Json;
using Ancilla.Core;

namespace Ancilla.UI.Services;

/// <summary>
/// Looks for a newer version of Ancilla on GitHub Releases, at most once a day, and offers it.
/// It never downloads or installs anything: the banner links to the release's page. The request
/// carries nothing about the user (see <see cref="ReleaseFeed"/>), and a check that fails (offline,
/// rate-limited, an answer it doesn't understand) is only written to the log. Only a released build
/// checks (<see cref="IInstalledRelease"/>), and only while <see cref="LocalSettings.CheckForUpdates"/> is on.
/// </summary>
public sealed class AppUpdates(IHttpClientFactory httpFactory, LocalSettings settings, IInstalledRelease installed,
    HaloDiagnostics diagnostics, TimeProvider? clock = null)
{
    /// <summary>How long a check's answer is used before the releases list is read again.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    /// <summary>Release notes are cut to this many characters for the banner; the release page has the rest.</summary>
    public const int NotesLimit = 4000;

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private Task? _running;

    /// <summary>False on the web dev host and local builds, which never check.</summary>
    public bool IsAvailable => installed.Version is not null;

    public AppVersion? Installed => installed.Version;

    /// <summary>Raised when a check finishes, or the offer is dismissed.</summary>
    public event Action? Changed;

    public bool Enabled
    {
        get => settings.CheckForUpdates;
        set
        {
            settings.CheckForUpdates = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Pre-releases count as updates. Changing it forgets the last check, so the next one reads the list again.</summary>
    public bool PreReleases
    {
        get => settings.PreReleases;
        set
        {
            if (settings.PreReleases == value) return;
            settings.PreReleases = value;
            settings.ForgetUpdateCheck();
            Changed?.Invoke();
        }
    }

    /// <summary>When the releases list was last read successfully.</summary>
    public DateTimeOffset? LastChecked => settings.LastUpdateCheck?.At;

    /// <summary>Whether the last check this run failed. Cleared by the next one that works.</summary>
    public bool LastCheckFailed { get; private set; }

    public bool Checking => _checking;
    private volatile bool _checking;

    /// <summary>The newest release newer than this version, from the last check, dismissed or not.</summary>
    public AppRelease? Newest =>
        installed.Version is { } v && settings.LastUpdateCheck?.Newest is { } r && r.Version > v
        && (settings.PreReleases || !r.Version.IsPreRelease)
            ? r
            : null;

    /// <summary>What the banner offers: <see cref="Newest"/>, unless checks are off or it was dismissed.</summary>
    public AppRelease? Offered =>
        settings.CheckForUpdates && Newest is { } r && r.Tag != settings.SkippedRelease ? r : null;

    /// <summary>Hides the banner for <paramref name="release"/>. A newer release shows it again.</summary>
    public void Dismiss(AppRelease release)
    {
        settings.SkippedRelease = release.Tag;
        Changed?.Invoke();
    }

    /// <summary>
    /// Reads the releases list, unless this build isn't a release, checks are off, or the last one
    /// was under a day ago. <paramref name="now"/> ("Check now") skips the last two. Never throws,
    /// and one check runs at a time.
    /// </summary>
    public Task CheckAsync(bool now = false)
    {
        if (installed.Version is null) return Task.CompletedTask;
        if (!now && !settings.CheckForUpdates) return Task.CompletedTask;
        if (!now && settings.LastUpdateCheck is { } last && _clock.GetUtcNow() - last.At < Interval && last.At <= _clock.GetUtcNow())
            return Task.CompletedTask;
        lock (_gate)
        {
            if (_running is { IsCompleted: false } running) return running;
            _checking = true;
            return _running = RunAsync(installed.Version);
        }
    }

    private async Task RunAsync(AppVersion version)
    {
        await Task.Yield();   // the caller (a page starting up) carries on straight away
        try
        {
            using var http = httpFactory.CreateClient();
            var releases = await new ReleaseFeed(http).GetAsync();
            var newest = ReleaseFeed.Newest(releases, version, settings.PreReleases);
            if (newest is not null && newest.Notes.Length > NotesLimit)
                newest = newest with { Notes = newest.Notes[..NotesLimit].TrimEnd() + "…" };
            settings.SaveUpdateCheck(_clock.GetUtcNow(), newest);
            LastCheckFailed = false;
            diagnostics.Info(newest is null
                ? $"Update check: {version} is the newest release"
                : $"Update check: {newest.Version} is available (this is {version})");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException
                                       or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            // Offline, rate-limited (GitHub answers 403 or 429), or a settings file that can't be written.
            LastCheckFailed = true;
            diagnostics.Info($"Update check failed: {ex.GetType().Name}" +
                             (ex is HttpRequestException { StatusCode: { } status } ? $" ({(int)status})" : ""));
        }
        _checking = false;
        Changed?.Invoke();
    }
}
