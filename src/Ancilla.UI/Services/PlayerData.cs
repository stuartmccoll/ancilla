using Ancilla.Core;
using Ancilla.Data;

namespace Ancilla.UI.Services;

/// <summary>
/// One player's data for this session: their service records, ranked CSR, match history and skill
/// results. <see cref="HaloSession.Player"/> hands out one per XUID, the signed-in player's included
/// (<see cref="HaloSession.Mine"/>), so the same pages can show anyone. It lives until sign-out.
/// Everything it fetches goes through the session's client and throttle. Only the signed-in player's
/// history, skill results and scoreboards go into the archive; anyone else's stay in memory.
/// </summary>
public sealed class PlayerData
{
    private readonly HaloSession _session;
    private readonly ArchiveStore _archive;
    private readonly IPlayerHistory _history;
    private readonly SemaphoreSlim _historyLock = new(1);
    // History lists come from the archive. _fresh: lists already checked for new matches this session.
    // _refresh: lists the user asked to re-check (see ForgetHistory).
    private readonly HashSet<MatchHistoryType> _fresh = [];
    private readonly HashSet<MatchHistoryType> _refresh = [];
    private readonly Lock _gate = new();
    private Task<ServiceRecord>? _serviceRecord;
    // Filtered service records, keyed by (category, isRanked) for raw API calls.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int?, bool?), Task<ServiceRecord>> _filteredRecords = new();
    private Task<IReadOnlyList<RankedPlaylist>>? _ranked;

    internal PlayerData(HaloSession session, ArchiveStore archive, string xuid, bool isMine)
    {
        _session = session;
        _archive = archive;
        Xuid = xuid;
        IsMine = isMine;
        _history = isMine ? new ArchivedHistory(archive, xuid) : new MemoryHistory();
    }

    public string Xuid { get; }

    /// <summary>Whether this is the signed-in player, whose data is kept in the archive.</summary>
    public bool IsMine { get; }

    /// <summary>A scoreboard, kept in the archive only when it's from the signed-in player's history.</summary>
    private Task<MatchStats> GetMatchAsync(string matchId) => _session.GetMatchAsync(matchId, keep: IsMine);

    /// <summary>When the service record was last fetched.</summary>
    public DateTimeOffset? ServiceRecordFetchedAt { get; private set; }

    /// <summary>The paged list on the Matches page.</summary>
    public MatchListState Matches { get; private set; } = new();

    /// <summary>The background check for new matches that most recently started, for tests to wait on.</summary>
    public Task? BackgroundSync { get; private set; }

    private HaloWaypointClient Client => _session.Client;

    // ---- Service record ---------------------------------------------------------------

    public Task<ServiceRecord> GetServiceRecordAsync(bool refresh = false)
    {
        lock (_gate)
        {
            if (refresh || _serviceRecord is null || _serviceRecord.IsFaulted)
            {
                _serviceRecord = Client.GetServiceRecordAsync(Xuid);
                ServiceRecordFetchedAt = DateTimeOffset.Now;
                _ranked = null;
            }
            return _serviceRecord;
        }
    }

    /// <summary>
    /// The service record narrowed by <paramref name="filter"/>. PvP is everything minus Firefight,
    /// because the API can filter to one mode category but not exclude one.
    /// </summary>
    public async Task<ServiceRecord> GetServiceRecordAsync(StatsFilter filter, bool refresh = false)
    {
        if (refresh)
        {
            _filteredRecords.Clear();
            _ = GetServiceRecordAsync(true);   // also refreshes ranked CSR, which hangs off the full record
        }
        if (filter == StatsFilter.Everything) return await GetServiceRecordAsync();
        var ranked = filter.IsRanked;
        return filter.Scope switch
        {
            StatsScope.All => await RawRecord(null, ranked),
            StatsScope.Firefight => await RawRecord(GameVariantCategories.Firefight, ranked),
            _ => ServiceRecordMath.Subtract(
                ranked is null ? await GetServiceRecordAsync() : await RawRecord(null, ranked),
                await RawRecord(GameVariantCategories.Firefight, ranked),
                "PveStats"),
        };
    }

    /// <summary>
    /// One record per game mode in <paramref name="filter"/>, for modes with matches. Cached with
    /// the other filtered records, so <see cref="GetServiceRecordAsync(StatsFilter, bool)"/> with
    /// refresh clears them too.
    /// </summary>
    public async Task<IReadOnlyList<ModeRecord>> GetModeRecordsAsync(StatsFilter filter)
    {
        IEnumerable<int> categories = filter.Scope switch
        {
            StatsScope.Firefight => [GameVariantCategories.Firefight],
            StatsScope.PvP => GameVariantCategories.PvP,
            _ => [.. GameVariantCategories.PvP, GameVariantCategories.Firefight],
        };
        var results = await Task.WhenAll(categories.Select(c => _session.ThrottledAsync(async () =>
        {
            try { return new ModeRecord(c, await RawRecord(c, filter.IsRanked)); }
            catch (HttpRequestException) { return null; }   // one missing mode shouldn't hide the rest
        })));
        return results.OfType<ModeRecord>().Where(m => m.Record.MatchesCompleted > 0).ToList();
    }

    private Task<ServiceRecord> RawRecord(int? category, bool? isRanked)
    {
        var key = (category, isRanked);
        if (_filteredRecords.TryGetValue(key, out var t) && !t.IsFaulted) return t;
        return _filteredRecords[key] = Client.GetServiceRecordAsync(Xuid, category, isRanked);
    }

    /// <summary>CSR for every playlist in the service record that turns out to be ranked.</summary>
    public Task<IReadOnlyList<RankedPlaylist>> GetRankedAsync()
    {
        lock (_gate)
        {
            if (_ranked is null || _ranked.IsFaulted) _ranked = LoadRankedAsync();
            return _ranked;
        }
    }

    private async Task<IReadOnlyList<RankedPlaylist>> LoadRankedAsync()
    {
        var sr = await GetServiceRecordAsync();
        var ids = (sr.Subqueries?.PlaylistAssetIds ?? []).Concat(HaloSession.KnownPlaylists.Keys).Where(HaloIds.IsGuid).Distinct().ToList();
        var client = Client;
        var results = await Task.WhenAll(ids.Select(id => _session.ThrottledAsync(async () =>
        {
            try
            {
                var r = await client.GetPlaylistCsrAsync(id, Xuid);
                var csr = r.Value.FirstOrDefault(v => v.ResultCode == 0)?.Result;
                return csr is null ? null : new RankedPlaylist(id, _session.PlaylistName(id), csr);
            }
            catch (HttpRequestException) { return null; }   // unranked playlists answer 400/404
        })));
        var ranked = results.OfType<RankedPlaylist>().ToList();

        // Playlist names can only be looked up with a version ID, which comes from match history.
        // Check the most recent matchmade games (pages the Matches section shares) for unnamed ones.
        var unnamed = ranked.Where(r => r.Name == HaloSession.UnnamedPlaylist).Select(r => r.PlaylistId).ToHashSet();
        if (unnamed.Count > 0)
        {
            try
            {
                var refs = (await GetHistoryAsync(MatchHistoryType.Matchmaking, 100))
                    .Select(e => e.MatchInfo.Playlist)
                    .Where(p => p is not null && unnamed.Contains(p.AssetId))
                    .DistinctBy(p => p!.AssetId);
                await Task.WhenAll(refs.Select(p => _session.GetPlaylistAsync(p)));
                ranked = ranked.Select(r => r with { Name = _session.PlaylistName(r.PlaylistId) }).ToList();
            }
            catch (HttpRequestException) { }   // names are a nicety
        }
        return ranked;
    }

    // ---- Match history ------------------------------------------------------------------

    /// <summary>
    /// The most recent <paramref name="count"/> matches with their scoreboards, newest first. They come
    /// from the local archive, and only what it's missing is fetched: after a restart, matches already
    /// stored need no API calls (new ones are looked for in the background; call
    /// <see cref="ForgetHistory"/> to wait for that instead). <see cref="HaloSession.AllStored"/> returns
    /// everything stored, using the API only to fill an empty archive. <paramref name="progress"/> gets (done, total).
    /// </summary>
    public async Task<IReadOnlyList<RecentMatch>> GetRecentMatchesAsync(MatchHistoryType type, int count, Action<int, int>? progress = null)
    {
        var storedOnly = count == HaloSession.AllStored;
        var entries = await GetHistoryAsync(type, count, storedOnly);
        var done = 0;
        var results = await Task.WhenAll(entries.Select(e => _session.ThrottledAsync(async () =>
        {
            try { return new RecentMatch(e, await GetMatchAsync(e.MatchId)); }
            catch (HttpRequestException) { return null; }
            finally { progress?.Invoke(Interlocked.Increment(ref done), entries.Count); }
        })));
        return results.OfType<RecentMatch>().ToList();
    }

    /// <summary>Makes the next load check the API for new matches and wait for the answer, rather than doing it in the background.</summary>
    public void ForgetHistory()
    {
        lock (_gate)
        {
            _fresh.Clear();
            _refresh.UnionWith(Enum.GetValues<MatchHistoryType>());
        }
    }

    private const int PageSize = 25;

    /// <summary>
    /// The newest <paramref name="count"/> history entries from the archive. Anything the archive lacks is
    /// paged in from the API first: new matches (found by paging from the top until a known one turns up),
    /// then older ones, which is also how <see cref="HaloSession.BackfillAsync"/> reaches past the first 200.
    /// <paramref name="storedOnly"/> never pages older matches, so it can't walk the whole history.
    /// </summary>
    internal async Task<List<MatchHistoryEntry>> GetHistoryAsync(MatchHistoryType type, int count, bool storedOnly = false,
        Action<int>? progress = null, CancellationToken ct = default)
    {
        var xuid = Xuid;
        var client = Client;
        await _historyLock.WaitAsync(ct);   // two pages loading at once mustn't interleave pages
        try
        {
            var stored = _history.Count(type);
            bool check, mustWait = false;
            lock (_gate)
            {
                check = _fresh.Add(type);
                if (check)
                {
                    mustWait = _refresh.Remove(type) || stored == 0 || (!storedOnly && stored < count && !_history.IsComplete(type));
                }
            }
            if (check)
            {
                if (mustWait) await SyncNewAsync(client, type, storedOnly ? PageSize : count, ct);
                else BackgroundSync = Task.Run(() => SyncInBackgroundAsync(client, type), CancellationToken.None);
            }
            while (!storedOnly && !_history.IsComplete(type) && (stored = _history.Count(type)) < count)
            {
                ct.ThrowIfCancellationRequested();
                var page = await _session.Retry.RunAsync(() => client.GetMatchHistoryAsync(xuid, stored, PageSize, type, ct), ct);
                _history.Put(type, page.Results);
                if (page.ResultCount < PageSize) _history.SetComplete(type);
                progress?.Invoke(_history.Count(type));
                if (page.ResultCount == 0) break;
            }
            return _history.Get(type, count).ToList();
        }
        finally
        {
            _historyLock.Release();
        }
    }

    /// <summary>
    /// Pages from the newest match until one the archive already has turns up, or the end of history. An
    /// empty archive stops once <paramref name="limit"/> matches are in, so a first load isn't the whole history.
    /// </summary>
    private async Task SyncNewAsync(HaloWaypointClient client, MatchHistoryType type, int limit, CancellationToken ct)
    {
        var xuid = Xuid;
        var wasEmpty = _history.Count(type) == 0;
        var fetched = 0;
        for (var start = 0; ; start += PageSize)
        {
            var page = await _session.Retry.RunAsync(() => client.GetMatchHistoryAsync(xuid, start, PageSize, type, ct), ct);
            var known = page.Results.Any(e => _history.Has(type, e.MatchId));
            _history.Put(type, page.Results);
            fetched += page.Results.Count;
            if (page.ResultCount < PageSize) { _history.SetComplete(type); return; }
            if (known || (wasEmpty && fetched >= limit)) return;
        }
    }

    private async Task SyncInBackgroundAsync(HaloWaypointClient client, MatchHistoryType type)
    {
        try
        {
            await _historyLock.WaitAsync();
            try { await SyncNewAsync(client, type, PageSize, CancellationToken.None); }
            finally { _historyLock.Release(); }

            // Scoreboards for what turned up, so the next load has them. The newest few are enough: older
            // gaps are what Backfill is for.
            var missing = _history.Get(type, 50).Where(e => !_archive.HasMatch(e.MatchId)).ToList();
            await Task.WhenAll(missing.Select(e => _session.ThrottledAsync(async () =>
            {
                try { await GetMatchAsync(e.MatchId); }
                catch (Exception) { /* fetched when it's asked for */ }
                return 0;
            })));
        }
        catch (Exception) { /* a background check that fails (offline, signed out) just tries again next session */ }
        finally { _session.RaiseMatchesChanged(); }
    }

    // ---- Skill results ------------------------------------------------------------------

    /// <summary>This player's skill result (expected kills/deaths, CSR) in one match, or null when there's none.</summary>
    public async Task<MatchSkill?> GetSkillAsync(string matchId)
    {
        var xuid = Xuid;
        try
        {
            var client = Client;
            return await _session.Cache.GetOrAddAsync($"skill:{matchId}:{xuid}", async () =>
            {
                if (_history.TryGetSkill(matchId, out var stored)) return stored;   // null: known to have none
                MatchSkill? skill;
                try
                {
                    skill = (await _session.Retry.RunAsync(() => client.GetMatchSkillAsync(matchId, [xuid]))).Value
                        .FirstOrDefault(v => v.ResultCode == 0)?.Result;
                }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { skill = null; }   // no skill data for this match
                // Matches without a result (Firefight, custom games) are remembered so they aren't asked about
                // again, unless the match is recent: it may just not have one yet.
                if (skill is not null || _archive.GetMatch(matchId) is { } m && m.MatchInfo.EndTime < DateTimeOffset.UtcNow.AddHours(-2))
                    _history.PutSkill(matchId, skill);
                return skill;
            });
        }
        catch (HttpRequestException) { return null; }   // e.g. custom games have no skill data
    }

    /// <summary>Skill results for several matches, keyed by match ID.</summary>
    public async Task<IReadOnlyDictionary<string, MatchSkill>> GetSkillsAsync(IEnumerable<string> matchIds)
    {
        var pairs = await Task.WhenAll(matchIds.Distinct().Select(id =>
            _session.ThrottledAsync(async () => (id, skill: await GetSkillAsync(id)))));
        return pairs.Where(p => p.skill is not null).ToDictionary(p => p.id, p => p.skill!);
    }

    // ---- The Matches page's list --------------------------------------------------------

    public void SetMatchType(MatchHistoryType type)
    {
        Matches = new MatchListState { Type = type };
        _session.RaiseMatchesChanged();
    }

    public async Task LoadMoreMatchesAsync()
    {
        var s = Matches;
        if (s.Loading || !s.HasMore) return;
        s.Loading = true;
        s.Error = null;
        _session.RaiseMatchesChanged();
        try
        {
            var page = await Client.GetMatchHistoryAsync(Xuid, s.NextStart, PageSize, s.Type);
            var rows = page.Results.Select(e => new MatchRow(e)).ToList();
            s.Rows.AddRange(rows);
            s.NextStart += page.ResultCount;
            s.HasMore = page.ResultCount == PageSize;
            foreach (var row in rows) _ = FillRowAsync(row);
        }
        catch (Exception ex)
        {
            s.Error = ex.Message;
        }
        finally
        {
            s.Loading = false;
            _session.RaiseMatchesChanged();
        }
    }

    private async Task FillRowAsync(MatchRow row)
    {
        try
        {
            await _session.ThrottledAsync(async () =>
            {
                var info = row.Entry.MatchInfo;
                var map = _session.GetMapAsync(info.MapVariant);
                var mode = _session.GetModeAsync(info.UgcGameVariant);
                var playlist = _session.GetPlaylistAsync(info.Playlist);
                var stats = GetMatchAsync(row.Entry.MatchId);
                row.Map = await map;
                row.Mode = await mode;
                row.Playlist = await playlist;
                var m = await stats;
                var player = m.Players.FirstOrDefault(p => p.Xuid == Xuid);
                row.Mine = player?.Stats?.CoreStats;
                row.ScoreLine = HaloSession.ScoreLine(m, player);
                return 0;
            });
        }
        catch (Exception) { /* the row just stays without details */ }
        finally
        {
            row.Loaded = true;
            _session.RaiseMatchesChanged();
        }
    }
}
