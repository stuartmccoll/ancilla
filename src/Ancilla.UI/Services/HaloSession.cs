using System.Collections.Concurrent;
using Ancilla.Core;
using Ancilla.Data;
using Ancilla.Theater;
using Microsoft.Extensions.Configuration;

namespace Ancilla.UI.Services;

public sealed record MedalBook(MedalMetadata Meta, MedalSprite Sprite, string SheetUrl, IReadOnlyDictionary<long, MedalDefinition> ById)
{
    public string TypeOf(MedalDefinition m) => m.TypeIndex >= 0 && m.TypeIndex < Meta.Types.Count ? Meta.Types[m.TypeIndex] : "";
    public string DifficultyOf(MedalDefinition m) =>
        m.DifficultyIndex >= 0 && m.DifficultyIndex < Meta.Difficulties.Count ? Meta.Difficulties[m.DifficultyIndex] : "";
}

public sealed record ModeRecord(int Category, ServiceRecord Record);

public sealed record RankedPlaylist(string PlaylistId, string Name, PlaylistCsr Csr);

/// <summary>A history entry with its full scoreboard.</summary>
public sealed record RecentMatch(MatchHistoryEntry Entry, MatchStats Stats)
{
    /// <summary>Firefight and other games against AI only (kills there aren't comparable to PvP).</summary>
    public bool IsPve(string xuid) => Stats.IsPve(xuid);
}

/// <summary>A row in the match list, filled in progressively as its details arrive.</summary>
public sealed class MatchRow(MatchHistoryEntry entry)
{
    public MatchHistoryEntry Entry { get; } = entry;
    public UgcAsset? Map { get; set; }
    public UgcAsset? Mode { get; set; }
    public UgcAsset? Playlist { get; set; }
    public CoreStats? Mine { get; set; }
    public string? ScoreLine { get; set; }
    public bool Loaded { get; set; }
}

public sealed class MatchListState
{
    public MatchHistoryType Type { get; init; } = MatchHistoryType.Matchmaking;
    public List<MatchRow> Rows { get; } = [];
    public int NextStart { get; set; }
    public bool HasMore { get; set; } = true;
    public bool Loading { get; set; }
    /// <summary>Why the last page didn't load, or null. Pages explain it; the message can hold the request URL.</summary>
    public Exception? Failure { get; set; }
}

/// <summary>
/// Per-browser-session state (Blazor Server scopes services to the circuit): the signed-in
/// player's client, and through <see cref="Player"/> the data of any player looked at, theirs
/// included (<see cref="Mine"/>). Things only the signed-in player can see (progress, snapshots,
/// backfill and export) stay here, on the session. Data that's the same for everyone and never changes
/// (finished matches, maps, medals) goes through the shared <see cref="HaloCache"/>.
/// The token lives only inside the client object, in server memory.
/// </summary>
public sealed class HaloSession(IHttpClientFactory httpFactory, HaloCache cache, AssetCache assets, FilmCache films, IConfiguration config, HaloDiagnostics diagnostics,
    ArchiveStore archive, SnapshotStore legacySnapshots, IWaypointSignIn waypoint, LocalSettings settings)
{
    private readonly ConcurrentDictionary<string, Task<MatchTimeline>> _timelines = new();
    // The ranked-playlist list isn't discoverable by name without a version ID, so seed the common one.
    internal static readonly Dictionary<string, string> KnownPlaylists = new()
    {
        ["edfef3ac-9cbe-4fa2-b949-8f29deafd483"] = "Ranked Arena",
    };

    private readonly ConcurrentDictionary<string, UserProfile> _users = new();
    private readonly ConcurrentDictionary<string, string> _playlistNames = new(KnownPlaylists);
    private const int MaxParallel = 8;
    private readonly SemaphoreSlim _throttle = new(MaxParallel);
    private int _waiting;
    // Players looked at this session, the signed-in one included, with when each was last asked for.
    private readonly Dictionary<string, (PlayerData Data, long Used)> _players = [];
    private readonly Lock _playersGate = new();
    private long _playerTick;
    /// <summary>How many other players' data is kept; past that, the least recently viewed is dropped.</summary>
    public const int KeptPlayers = 10;
    private HaloWaypointClient? _client;
    private ISpartanTokenSource? _source;
    public const string UnnamedPlaylist = "Ranked playlist";

    public UserProfile? Me { get; private set; }
    public string? ServiceTag { get; private set; }
    /// <summary>How the token was got. Null when signed out.</summary>
    public SignInMethod? Method { get; private set; }
    public bool FromEnvironment => Method == SignInMethod.Environment;
    public bool IsSignedIn => Me is not null;
    /// <summary>
    /// The token ran out and no new one could be got without you. The player's data is kept, and
    /// signing in again as the same player carries on where it left off.
    /// </summary>
    public bool Expired { get; private set; }
    /// <summary>A message for the sign-in page after signing out, such as "everything was deleted". Cleared on sign-in.</summary>
    public string? Notice { get; private set; }

    public ProgressReport? Report { get; set; }
    /// <summary>The Stats page's filter, kept for this session.</summary>
    public StatsFilter StatsFilter { get; set; } = new();
    /// <summary>The Medals page's own filter, kept for this session.</summary>
    public StatsFilter MedalsFilter { get; set; } = new();
    /// <summary>The XP-per-match window picked on the Progress page, kept for this session.</summary>
    public XpAverageWindow XpAverage { get; set; } = XpAverageWindow.Default;
    /// <summary>A manual XP-per-match figure, which overrides <see cref="XpAverage"/> when set.</summary>
    public double? XpOverride { get; set; }

    /// <summary>Pass as the count to <see cref="PlayerData.GetRecentMatchesAsync"/> for everything in the archive, with no API paging.</summary>
    public const int AllStored = int.MaxValue;
    /// <summary>How 429 answers are backed off. Tests turn the waits down.</summary>
    public RetryPolicy Retry { get; set; } = RetryPolicy.Default;
    /// <summary>The signed-in player's progress snapshots, kept in the archive.</summary>
    public ISnapshotStore Snapshots => archive.SnapshotsFor(Xuid);

    /// <summary>Raised on sign-in/out.</summary>
    public event Action? Changed;
    /// <summary>Raised (possibly off the UI thread) whenever match rows load or fill in, for any player.</summary>
    public event Action? MatchesChanged;
    internal void RaiseMatchesChanged() => MatchesChanged?.Invoke();

    /// <summary>Requests waiting for one of the 8 slots, for the Diagnostics page.</summary>
    public int QueueLength => Volatile.Read(ref _waiting);
    /// <summary>Requests running right now.</summary>
    public int InFlight => MaxParallel - _throttle.CurrentCount;

    private async Task EnterThrottleAsync()
    {
        Interlocked.Increment(ref _waiting);
        try { await _throttle.WaitAsync(); }
        finally { Interlocked.Decrement(ref _waiting); }
    }

    /// <summary>Runs <paramref name="work"/> in one of the throttle's slots.</summary>
    internal async Task<T> ThrottledAsync<T>(Func<Task<T>> work)
    {
        await EnterThrottleAsync();
        try { return await work(); }
        finally { _throttle.Release(); }
    }

    internal HaloCache Cache => cache;

    public HaloWaypointClient Client => _client ?? throw new InvalidOperationException("Not signed in.");
    /// <summary>The signed-in player's XUID.</summary>
    public string Xuid => Me?.Xuid ?? throw new InvalidOperationException("Not signed in.");

    /// <summary>
    /// A player's data, the signed-in player's or anyone else's, kept until sign-out. Only the
    /// <see cref="KeptPlayers"/> most recently viewed other players are kept, so viewing lots of
    /// players doesn't keep growing memory; one dropped is fetched afresh when viewed again.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="xuid"/> isn't an XUID.</exception>
    public PlayerData Player(string xuid)
    {
        HaloIds.RequireXuid(xuid);
        var me = Xuid;
        lock (_playersGate)
        {
            var data = _players.TryGetValue(xuid, out var kept) ? kept.Data : new PlayerData(this, archive, xuid, isMine: xuid == me);
            _players[xuid] = (data, ++_playerTick);
            if (_players.Count - (_players.ContainsKey(me) ? 1 : 0) > KeptPlayers)
            {
                var oldest = _players.Where(p => p.Key != me).MinBy(p => p.Value.Used).Key;
                _players.Remove(oldest);
            }
            return data;
        }
    }

    /// <summary>The signed-in player's data.</summary>
    public PlayerData Mine => Player(Xuid);

    /// <summary>Every player's most recent background check for new matches, for erasing to wait on.</summary>
    internal IReadOnlyList<Task> BackgroundSyncs
    {
        get { lock (_playersGate) return [.. _players.Values.Select(p => p.Data.BackgroundSync).OfType<Task>()]; }
    }

    // ---- Sign-in -------------------------------------------------------------------

    /// <summary>
    /// Signs in without asking: <c>HALO_SPARTAN_TOKEN</c> first, then, in the desktop app with
    /// "Stay signed in", a hidden halowaypoint.com sign-in. False when neither has a token.
    /// </summary>
    /// <exception cref="HttpRequestException">The environment variable's token was refused.</exception>
    public async Task<bool> TrySignInAutomaticallyAsync()
    {
        if (await SignInAsync(new EnvironmentToken(config))) return true;
        if (!waypoint.IsAvailable || !waypoint.StaySignedIn) return false;
        try { return await SignInAsync(new WaypointToken(waypoint, interactive: false)); }
        catch (HttpRequestException)
        {
            diagnostics.Info("Signing in with the kept sign-in failed");
            return false;   // the sign-in page is shown, as if there were nothing kept
        }
    }

    /// <summary>Signs in with a pasted token.</summary>
    public Task SignInAsync(string token) => SignInAsync(new PastedToken(token));

    /// <summary>
    /// Signs in with the source's token. False, and nothing changes, when the source has none.
    /// After a session ran out (<see cref="Expired"/>), the same player keeps their data.
    /// </summary>
    /// <exception cref="HttpRequestException">Halo Waypoint refused the token.</exception>
    public async Task<bool> SignInAsync(ISpartanTokenSource source)
    {
        if (await source.GetTokenAsync() is not { } token) return false;
        var client = new HaloWaypointClient(httpFactory.CreateClient(), token, diagnostics, RefreshTokenAsync);
        var me = await client.GetMeAsync();   // validates the token

        if (Expired && _client is not null && Me?.Xuid == me.Xuid)
        {
            // Background work holds the old client, so give it the new token rather than replacing it.
            _client.UseToken(token);
            _source = source;
            Method = source.Method;
            Expired = false;
            diagnostics.Info($"Signed in again ({source.Method})");
            Changed?.Invoke();
            return true;
        }

        Reset();
        Notice = null;
        _client = client;
        _source = source;
        Method = source.Method;
        Me = me;
        diagnostics.Redactor.Register(me.Gamertag);
        diagnostics.Redactor.Register(me.Xuid);
        diagnostics.Info($"Signed in ({source.Method})");
        try { await archive.ImportSnapshotsAsync(legacySnapshots, me.Xuid); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            diagnostics.Info("Couldn't import the old snapshots file");   // it stays where it was; the next sign-in tries again
        }
        try { ServiceTag = (await client.GetAppearanceAsync(me.Xuid)).Appearance?.ServiceTag; }
        catch (HttpRequestException) { /* cosmetic only */ }
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// The client's refresh callback, after the API refused the token. Asks the current source for
    /// a new one; when it has none, marks the session <see cref="Expired"/> so the sign-in page shows.
    /// </summary>
    private async Task<string?> RefreshTokenAsync(CancellationToken ct)
    {
        if (_source is not { } source) return null;
        string? token = null;
        try { token = await source.RefreshAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            diagnostics.Info($"Getting a new token failed ({ex.GetType().Name})");
        }
        if (token is not null)
        {
            diagnostics.Info("Got a new token");
            return token;
        }
        if (_source == source && IsSignedIn && !Expired)
        {
            Expired = true;
            diagnostics.Info("The sign-in ran out");
            Changed?.Invoke();
        }
        return null;
    }

    /// <summary>Signs out, and in the desktop app removes everything its sign-in browser kept.</summary>
    public async Task SignOutAsync()
    {
        Reset();
        Notice = null;
        Changed?.Invoke();
        if (waypoint.IsAvailable)
        {
            try { await waypoint.SignOutAsync(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                diagnostics.Info($"Clearing the sign-in browser failed ({ex.GetType().Name})");
            }
        }
    }

    /// <summary>Shows <paramref name="notice"/> on the sign-in page, while signed out.</summary>
    public void ShowNotice(string notice)
    {
        Notice = notice;
        Changed?.Invoke();
    }

    private void Reset()
    {
        _client = null;
        _source = null;
        Me = null;
        ServiceTag = null;
        Method = null;
        Expired = false;
        Report = null;
        lock (_playersGate) _players.Clear();
    }

    // ---- Backfill (the signed-in player's whole history) ------------------------------

    /// <summary>What <see cref="BackfillAsync"/> found.</summary>
    public sealed record BackfillResult(int Matches, int Added, int ScoreboardsFetched);

    /// <summary>
    /// Pages the whole match history into the archive, then fetches the scoreboard (and, for matchmade
    /// games, the skill result) of every stored match that lacks one. Safe to run again: it only
    /// fetches what's missing. <paramref name="progress"/> describes what it's doing now.
    /// </summary>
    public async Task<BackfillResult> BackfillAsync(Action<string>? progress = null, CancellationToken ct = default)
    {
        var xuid = Xuid;
        var mine = Mine;
        var before = archive.CountHistory(xuid, MatchHistoryType.All);
        foreach (var type in new[] { MatchHistoryType.Matchmaking, MatchHistoryType.All })
            await mine.GetHistoryAsync(type, AllStored, storedOnly: false,
                n => progress?.Invoke($"Found {n:N0} {(type == MatchHistoryType.All ? "matches" : "matchmade matches")}…"), ct);

        var missing = archive.GetHistory(xuid, MatchHistoryType.All).Where(e => !archive.HasMatch(e.MatchId)).ToList();
        var done = 0;
        var fetched = 0;
        await Task.WhenAll(missing.Select(async e =>
        {
            await EnterThrottleAsync();
            try
            {
                ct.ThrowIfCancellationRequested();
                await GetMatchAsync(e.MatchId);
                Interlocked.Increment(ref fetched);
            }
            catch (HttpRequestException) { /* gone from the service; skip it */ }
            finally
            {
                _throttle.Release();
                progress?.Invoke($"Loaded {Interlocked.Increment(ref done):N0} of {missing.Count:N0} scoreboards…");
            }
        }));

        var ranked = archive.GetHistory(xuid, MatchHistoryType.Matchmaking).Select(e => e.MatchId)
            .Where(id => !archive.TryGetSkill(xuid, id, out _)).ToList();
        done = 0;
        await Task.WhenAll(ranked.Select(async id =>
        {
            await EnterThrottleAsync();
            try { ct.ThrowIfCancellationRequested(); await mine.GetSkillAsync(id); }
            finally
            {
                _throttle.Release();
                progress?.Invoke($"Loaded {Interlocked.Increment(ref done):N0} of {ranked.Count:N0} skill results…");
            }
        }));

        var after = archive.CountHistory(xuid, MatchHistoryType.All);
        return new BackfillResult(after, after - before, fetched);
    }

    // ---- The archive ----------------------------------------------------------------------

    /// <summary>What's stored for the signed-in player.</summary>
    public ArchiveSummary ArchiveSummary() => archive.Summary(Xuid);

    /// <summary>Where the archive file is, with the home folder shown as ~.</summary>
    public string ArchiveFile => archive.DisplayPath;

    /// <summary>The player's stored matches as flat rows, for export.</summary>
    public IReadOnlyList<ArchiveRow> ExportRows() => archive.Rows(Xuid);

    // ---- Favourites and recent searches (yours, kept in the archive) --------------------

    /// <summary>Raised when a favourite or recent search is added or removed.</summary>
    public event Action? SavedPlayersChanged;

    /// <summary>
    /// The players you've found by gamertag or marked as favourites, kept on this device under your
    /// XUID. Their gamertags are added to the log's redactor, as any gamertag shown is.
    /// </summary>
    public IReadOnlyList<SavedPlayer> SavedPlayers()
    {
        var saved = archive.SavedPlayers(Xuid);
        foreach (var p in saved)
        {
            diagnostics.Redactor.Register(p.Gamertag);
            diagnostics.Redactor.Register(p.Xuid);
        }
        return saved;
    }

    /// <summary>Your favourites, by gamertag.</summary>
    public IReadOnlyList<SavedPlayer> Favourites() => [.. SavedPlayers().Where(p => p.IsFavourite)];

    /// <summary>Your recent searches, newest first.</summary>
    public IReadOnlyList<SavedPlayer> RecentSearches() =>
        [.. SavedPlayers().Where(p => p.IsRecentSearch).OrderByDescending(p => p.SearchedAt)];

    public bool IsFavourite(string xuid) => SavedPlayers().Any(p => p.Xuid == xuid && p.IsFavourite);

    /// <summary>Marks another player as a favourite, or stops them being one. Not you.</summary>
    /// <exception cref="ArgumentException"><paramref name="xuid"/> isn't an XUID.</exception>
    public void SetFavourite(string xuid, string gamertag, bool favourite)
    {
        HaloIds.RequireXuid(xuid);
        if (xuid == Xuid) return;
        archive.SetFavourite(Xuid, xuid, gamertag, favourite, DateTimeOffset.UtcNow);
        SavedPlayersChanged?.Invoke();
    }

    /// <summary>Remembers a player found by gamertag, as a recent search. Finding yourself isn't kept.</summary>
    public void RememberSearch(UserProfile player)
    {
        if (!HaloIds.IsXuid(player.Xuid) || player.Xuid == Xuid) return;
        archive.SaveSearch(Xuid, player.Xuid, player.Gamertag, DateTimeOffset.UtcNow);
        SavedPlayersChanged?.Invoke();
    }

    /// <summary>Forgets your recent searches. Favourites stay.</summary>
    public void ForgetSearches()
    {
        archive.ForgetSearches(Xuid);
        SavedPlayersChanged?.Invoke();
    }

    /// <summary>
    /// Checks saved players' gamertags against Halo Waypoint, and keeps the new one for anyone who
    /// has changed theirs. True when anyone had. A failed lookup changes nothing.
    /// </summary>
    public async Task<bool> RefreshSavedNamesAsync()
    {
        var owner = Xuid;
        var saved = SavedPlayers();
        if (saved.Count == 0) return false;
        var users = await GetUsersAsync(saved.Select(p => p.Xuid));
        var renamed = false;
        foreach (var p in saved)
            if (users.GetValueOrDefault(p.Xuid)?.Gamertag is { Length: > 0 } now && now != p.Gamertag)
            {
                archive.RenameSaved(owner, p.Xuid, now);
                renamed = true;
            }
        if (renamed) SavedPlayersChanged?.Invoke();
        return renamed;
    }

    // ---- Goals (yours, kept in the archive) ----------------------------------------------

    /// <summary>Raised when a goal is added or removed.</summary>
    public event Action? GoalsChanged;

    /// <summary>The goals you've set, oldest first.</summary>
    public IReadOnlyList<Goal> Goals() => archive.Goals(Xuid);

    /// <inheritdoc cref="ArchiveStore.AddGoal"/>
    public Goal AddGoal(GoalMetric metric, double target, GoalPeriod period)
    {
        var goal = archive.AddGoal(Xuid, metric, target, period, DateTimeOffset.UtcNow);
        GoalsChanged?.Invoke();
        return goal;
    }

    public void DeleteGoal(long id)
    {
        archive.DeleteGoal(Xuid, id);
        GoalsChanged?.Invoke();
    }

    /// <summary>"50–43" (your team first) for team games, "3rd" for free-for-all.</summary>
    public static string? ScoreLine(MatchStats m, MatchPlayer? me)
    {
        if (m.MatchInfo.TeamsEnabled && m.Teams.Count >= 2)
        {
            var mine = me?.LastTeamId;
            return string.Join("–", m.Teams.OrderBy(t => t.TeamId == mine ? 0 : 1).ThenBy(t => t.TeamId)
                .Select(t => t.Stats.CoreStats.Score.ToString("N0")));
        }
        return me is null ? null : Fmt.Ordinal(me.Rank);
    }

    // ---- Theater films ------------------------------------------------------------------

    /// <summary>Whether this match's film is already on disk, so its timeline needs no download.</summary>
    public bool IsFilmCached(string matchId) => films.HasFilm(matchId);

    /// <summary>Where films are cached, with the home folder shown as ~.</summary>
    public string FilmFolder => films.DisplayRoot;

    /// <summary>
    /// The most the film cache may hold before the oldest films are deleted: the limit picked on the
    /// Settings page, else <see cref="DefaultFilmLimitMb"/>.
    /// </summary>
    public long FilmLimitBytes => (long)(settings.FilmCacheLimitMb ?? DefaultFilmLimitMb) << 20;

    /// <summary>The film cache limit, in MB, when none is picked: the <c>FilmCacheLimitMb</c> setting, else 2 GB.</summary>
    public int DefaultFilmLimitMb => int.TryParse(config["FilmCacheLimitMb"], out var mb) && mb > 0 ? mb : 2048;

    /// <summary>Changes the film cache's size limit (null: back to the default), and trims the cache to it now.</summary>
    /// <exception cref="IOException">The setting couldn't be saved.</exception>
    public int SetFilmLimit(int? mb)
    {
        settings.FilmCacheLimitMb = mb == DefaultFilmLimitMb ? null : mb;
        _timelines.Clear();
        return films.Trim(FilmLimitBytes);
    }

    /// <summary>Bytes the cached films take up.</summary>
    public long FilmBytes() => films.TotalBytes();

    /// <summary>Deletes every cached film (they download again when a timeline is opened). Returns how many.</summary>
    public int ClearFilms()
    {
        _timelines.Clear();
        return films.Clear();
    }

    /// <summary>
    /// The match's timeline from its Theater film, downloading the film first if it isn't cached.
    /// The manifest needs the token (it goes through the client); chunks are public blobs and are
    /// fetched without it. A failed load isn't kept, so it can be retried.
    /// </summary>
    public Task<MatchTimeline> GetTimelineAsync(string matchId, Action<int, int>? progress = null)
    {
        var task = _timelines.GetOrAdd(matchId, id => LoadTimelineAsync(id, progress));
        _ = task.ContinueWith(t => _timelines.TryRemove(new(matchId, t)), TaskContinuationOptions.NotOnRanToCompletion);
        return task;
    }

    private async Task<MatchTimeline> LoadTimelineAsync(string matchId, Action<int, int>? progress)
    {
        var board = await GetMatchAsync(matchId);
        if (!films.HasFilm(matchId))
        {
            var raw = await Client.GetFilmManifestJsonAsync(matchId);
            var manifest = FilmSource.ParseManifest(raw);
            // Without a summary there's no timeline, so don't download the rest of the film.
            if (!manifest.CustomData.HasSummary) throw new UnfinishedFilmException();
            films.SaveManifest(matchId, raw);
            films.SaveScoreboard(matchId, board);
            var source = new FilmSource(httpFactory.CreateClient());
            var chunks = manifest.CustomData.Chunks;
            var done = 0;
            await Task.WhenAll(chunks.Select(async c =>
            {
                if (!films.HasChunk(matchId, c))
                {
                    await EnterThrottleAsync();
                    try { films.SaveChunk(matchId, c, await source.GetChunkAsync(manifest, c)); }
                    finally { _throttle.Release(); }
                }
                progress?.Invoke(Interlocked.Increment(ref done), chunks.Count);
            }));
            films.Trim(FilmLimitBytes, matchId);
        }
        var navMesh = await GetNavMeshAsync(board.MatchInfo.MapVariant);
        // Decoding reads every chunk (a few seconds for a long match), so keep it off the circuit's thread.
        return await Task.Run(() => MatchTimeline.Build(films, matchId, board, navMesh: navMesh));
    }

    // ---- Shared, immutable data (cached for everyone) ---------------------------------

    /// <summary>A scoreboard: from memory, else the archive, else the API (and then kept in both).</summary>
    public Task<MatchStats> GetMatchAsync(string matchId) => GetMatchAsync(matchId, keep: true);

    /// <summary>
    /// A scoreboard, from memory, else the archive, else the API. It goes into the archive only when
    /// <paramref name="keep"/> is true: another player's history shouldn't leave a record on disk.
    /// </summary>
    internal async Task<MatchStats> GetMatchAsync(string matchId, bool keep)
    {
        var client = Client;
        var archived = false;
        var match = await cache.GetOrAddAsync($"match:{matchId}", async () =>
        {
            if (archive.GetMatch(matchId) is { } stored) { archived = true; return stored; }
            return await Retry.RunAsync(() => client.GetMatchStatsAsync(matchId));
        });
        // It may have come from memory, fetched for someone else's history, so check before keeping it.
        if (keep && !archived && !archive.HasMatch(matchId)) archive.PutMatch(match);
        return match;
    }

    public Task<UgcAsset?> GetMapAsync(AssetRef? a) => GetUgcAsync("map", a, Client.GetMapAsync);
    public Task<UgcAsset?> GetModeAsync(AssetRef? a) => GetUgcAsync("mode", a, Client.GetGameVariantAsync);

    /// <summary>
    /// A Forge map's navmesh (its walkable floor), or null when the map has none (343-built maps) or
    /// it can't be fetched or read. The blob host is public, so the request carries no token.
    /// </summary>
    public async Task<NavMesh?> GetNavMeshAsync(AssetRef? a)
    {
        if (await GetMapAsync(a) is not { } map || map.BlobFileUri(UgcAsset.NavMeshFile) is not { } uri) return null;
        try
        {
            return await cache.GetOrAddAsync($"navmesh:{map.AssetId}:{map.VersionId}", async () =>
            {
                await EnterThrottleAsync();
                try
                {
                    using var http = httpFactory.CreateClient();
                    http.MaxResponseContentBufferSize = 32 << 20;
                    return NavMesh.Parse(await http.GetByteArrayAsync(uri));
                }
                finally { _throttle.Release(); }
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or TaskCanceledException) { return null; }
    }

    internal string PlaylistName(string playlistId) => _playlistNames.GetValueOrDefault(playlistId, UnnamedPlaylist);

    public async Task<UgcAsset?> GetPlaylistAsync(AssetRef? a)
    {
        var p = await GetUgcAsync("playlist", a, Client.GetPlaylistAsync);
        if (p?.PublicName is { } name) _playlistNames[p.AssetId] = name;
        return p;
    }

    private async Task<UgcAsset?> GetUgcAsync(string kind, AssetRef? a, Func<AssetRef, CancellationToken, Task<UgcAsset>> fetch)
    {
        if (a is null || !HaloIds.IsGuid(a.AssetId) || !HaloIds.IsGuid(a.VersionId) || a.AssetId == Guid.Empty.ToString()) return null;
        try
        {
            return await cache.GetOrAddAsync($"ugc:{kind}:{a.AssetId}:{a.VersionId}", async () =>
            {
                if (archive.GetUgc(kind, a) is { } stored) return stored;
                var asset = await Retry.RunAsync(() => fetch(a, CancellationToken.None));
                archive.PutUgc(kind, asset);
                return asset;
            });
        }
        catch (HttpRequestException) { return null; }   // deleted or private UGC
    }

    public Task<MedalBook> GetMedalBookAsync() =>
        cache.GetOrAddAsync("medalbook", async () =>
        {
            var client = Client;
            var meta = await client.GetMedalMetadataAsync();
            var sprite = meta.Sprites.GetValueOrDefault("medium") ?? meta.Sprites.Values.First();
            var url = await assets.EnsureAsync("waypoint/" + sprite.Path, () => client.GetWaypointFileAsync(sprite.Path));
            return new MedalBook(meta, sprite, url, meta.Medals.DistinctBy(m => m.NameId).ToDictionary(m => m.NameId));
        });

    /// <summary>A URL for a CMS image (e.g. a rank icon), or null if it can't be fetched.</summary>
    public async Task<string?> GetCmsImageUrlAsync(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var client = Client;
        try { return await assets.EnsureAsync("cms/" + path, () => client.GetCmsImageAsync(path)); }
        catch (HttpRequestException) { return null; }
    }

    public async Task<IReadOnlyDictionary<string, UserProfile>> GetUsersAsync(IEnumerable<string> xuids)
    {
        var missing = xuids.Distinct().Where(x => HaloIds.IsXuid(x) && !_users.ContainsKey(x)).ToList();
        foreach (var chunk in missing.Chunk(100))
        {
            try
            {
                foreach (var u in await Client.GetUsersAsync(chunk))
                {
                    _users[u.Xuid] = u;
                    diagnostics.Redactor.Register(u.Gamertag);
                }
            }
            catch (HttpRequestException) { /* fall back to showing no gamertag */ }
        }
        return _users;
    }

    /// <summary>
    /// Looks a player up by gamertag, ignoring case and spaces at either end. Null when nobody has
    /// it or it can't be a gamertag. Other failures throw <see cref="HttpRequestException"/>, whose
    /// message holds the gamertag: show your own message, not that one.
    /// </summary>
    public async Task<UserProfile?> FindPlayerAsync(string gamertag)
    {
        var wanted = gamertag.Trim();
        if (!HaloIds.IsGamertag(wanted)) return null;
        var classic = HaloIds.ClassicGamertag(wanted);
        var known = _users.Values.FirstOrDefault(u => string.Equals(u.Gamertag, wanted, StringComparison.OrdinalIgnoreCase)
                                                      || string.Equals(u.Gamertag, classic, StringComparison.OrdinalIgnoreCase));
        if (known is not null) return known;

        // The log never sees what was searched for: endpoint names drop it, and URLs are cut to the host.
        UserProfile found;
        try { found = await ThrottledAsync(() => Client.GetUserByGamertagAsync(wanted)); }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
        if (!HaloIds.IsXuid(found.Xuid)) return null;
        _users[found.Xuid] = found;
        diagnostics.Redactor.Register(found.Gamertag);
        return found;
    }
}
