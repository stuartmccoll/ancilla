using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ancilla.Core;
using Microsoft.Data.Sqlite;

namespace Ancilla.Data;

/// <summary>What the archive holds for one player.</summary>
public sealed record ArchiveSummary(
    int Matches, int WithScoreboard, int WithSkill, DateTimeOffset? Oldest, DateTimeOffset? Newest,
    long SizeBytes, int SchemaVersion);

/// <summary>
/// A player you've found by gamertag or marked as a favourite. Their gamertag is the one they had
/// when last seen, for showing before it can be checked again.
/// </summary>
public sealed record SavedPlayer(string Xuid, string Gamertag, DateTimeOffset? FavouriteAt, DateTimeOffset? SearchedAt)
{
    public bool IsFavourite => FavouriteAt is not null;
    public bool IsRecentSearch => SearchedAt is not null;
}

/// <summary>
/// The local archive: every match you've loaded, kept in a SQLite file so it survives restarts and
/// isn't capped at what the API lists. History entries, skill results and snapshots are keyed by
/// XUID, so one player's data never mixes with another's; scoreboards and UGC are the same for
/// everyone, so they're stored once. The file holds other players' XUIDs (from scoreboards), so it
/// stays on this machine and out of the repo.
/// </summary>
public sealed class ArchiveStore : IDisposable
{
    // Named literals ("Infinity", "NaN") so a number that isn't finite is stored, not thrown on.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };
    private readonly string _connectionString;
    private readonly string _path;
    private readonly Lock _setup = new();
    // False until the file exists with the current schema, and again after Erase, so the file is
    // only made again when something is next stored or read.
    private volatile bool _ready;

    /// <summary>Opens the archive at <paramref name="path"/>, creating it and running any migrations it needs.</summary>
    public ArchiveStore(string path)
    {
        _path = path;
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
        Open().Dispose();
    }

    public string FilePath => _path;
    public string DisplayPath => SnapshotStore.HomeRelative(_path);

    /// <summary>Next to the snapshots file, in the same folder.</summary>
    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(SnapshotStore.DefaultPath)!, "archive.db");

    // ---- Scoreboards (the same for everyone) -------------------------------------------

    public MatchStats? GetMatch(string matchId)
    {
        using var c = Open();
        var json = Scalar<string>(c, "SELECT json FROM matches WHERE match_id = $id", ("$id", Key(matchId)));
        return json is null ? null : JsonSerializer.Deserialize<MatchStats>(json, Json);
    }

    public bool HasMatch(string matchId)
    {
        using var c = Open();
        return Scalar<long?>(c, "SELECT 1 FROM matches WHERE match_id = $id", ("$id", Key(matchId))) is not null;
    }

    public void PutMatch(MatchStats match)
    {
        using var c = Open();
        Exec(c, "INSERT OR REPLACE INTO matches (match_id, start_time, json) VALUES ($id, $t, $j)",
            ("$id", Key(match.MatchId)), ("$t", Time(match.MatchInfo.StartTime)), ("$j", JsonSerializer.Serialize(match, Json)));
    }

    // ---- Match history (per player) ----------------------------------------------------

    /// <summary>How many matches of <paramref name="type"/> are stored for the player.</summary>
    public int CountHistory(string xuid, MatchHistoryType type)
    {
        using var c = Open();
        return (int)Scalar<long>(c, "SELECT COUNT(*) FROM history_types WHERE xuid = $x AND type = $t",
            ("$x", xuid), ("$t", type.ToString()));
    }

    /// <summary>The newest <paramref name="limit"/> entries of <paramref name="type"/>, newest first.</summary>
    public IReadOnlyList<MatchHistoryEntry> GetHistory(string xuid, MatchHistoryType type, int limit = int.MaxValue)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT h.json FROM history_types t
            JOIN history_entries h ON h.xuid = t.xuid AND h.match_id = t.match_id
            WHERE t.xuid = $x AND t.type = $t
            ORDER BY h.start_time DESC, h.match_id
            LIMIT $n
            """;
        cmd.Parameters.AddWithValue("$x", xuid);
        cmd.Parameters.AddWithValue("$t", type.ToString());
        cmd.Parameters.AddWithValue("$n", limit);
        var list = new List<MatchHistoryEntry>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            if (JsonSerializer.Deserialize<MatchHistoryEntry>(r.GetString(0), Json) is { } e) list.Add(e);
        return list;
    }

    public bool HasHistory(string xuid, MatchHistoryType type, string matchId)
    {
        using var c = Open();
        return Scalar<long?>(c, "SELECT 1 FROM history_types WHERE xuid = $x AND type = $t AND match_id = $m",
            ("$x", xuid), ("$t", type.ToString()), ("$m", Key(matchId))) is not null;
    }

    /// <summary>Stores history entries; returns how many weren't in the <paramref name="type"/> list already.</summary>
    public int PutHistory(string xuid, MatchHistoryType type, IEnumerable<MatchHistoryEntry> entries)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var added = 0;
        foreach (var e in entries)
        {
            var id = Key(e.MatchId);
            Exec(c, "INSERT OR REPLACE INTO history_entries (xuid, match_id, start_time, json) VALUES ($x, $m, $s, $j)",
                tx, ("$x", xuid), ("$m", id), ("$s", Time(e.MatchInfo.StartTime)), ("$j", JsonSerializer.Serialize(e, Json)));
            added += Exec(c, "INSERT OR IGNORE INTO history_types (xuid, type, match_id) VALUES ($x, $t, $m)",
                tx, ("$x", xuid), ("$t", type.ToString()), ("$m", id));
        }
        tx.Commit();
        return added;
    }

    /// <summary>Whether the API has been paged to the end of this player's history of <paramref name="type"/>.</summary>
    public bool IsComplete(string xuid, MatchHistoryType type)
    {
        using var c = Open();
        return Scalar<long?>(c, "SELECT complete FROM sync_state WHERE xuid = $x AND type = $t",
            ("$x", xuid), ("$t", type.ToString())) == 1;
    }

    public void SetComplete(string xuid, MatchHistoryType type, bool complete)
    {
        using var c = Open();
        Exec(c, "INSERT OR REPLACE INTO sync_state (xuid, type, complete) VALUES ($x, $t, $c)",
            ("$x", xuid), ("$t", type.ToString()), ("$c", complete ? 1 : 0));
    }

    // ---- Skill results (per player) ----------------------------------------------------

    /// <summary>
    /// Whether the player's skill result for the match is stored. <paramref name="skill"/> is null
    /// for matches the service has no skill data for (such as custom games), which are remembered
    /// so they aren't asked about again.
    /// </summary>
    public bool TryGetSkill(string xuid, string matchId, out MatchSkill? skill)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM skills WHERE xuid = $x AND match_id = $m";
        cmd.Parameters.AddWithValue("$x", xuid);
        cmd.Parameters.AddWithValue("$m", Key(matchId));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) { skill = null; return false; }
        skill = r.IsDBNull(0) ? null : JsonSerializer.Deserialize<MatchSkill>(r.GetString(0), Json);
        return true;
    }

    public void PutSkill(string xuid, string matchId, MatchSkill? skill)
    {
        using var c = Open();
        Exec(c, "INSERT OR REPLACE INTO skills (xuid, match_id, json) VALUES ($x, $m, $j)",
            ("$x", xuid), ("$m", Key(matchId)), ("$j", skill is null ? null : JsonSerializer.Serialize(skill, Json)));
    }

    // ---- Versioned UGC (maps, modes, playlists) -----------------------------------------

    public UgcAsset? GetUgc(string kind, AssetRef a)
    {
        using var c = Open();
        var json = Scalar<string>(c, "SELECT json FROM ugc WHERE kind = $k AND asset_id = $a AND version_id = $v",
            ("$k", kind), ("$a", Key(a.AssetId)), ("$v", Key(a.VersionId)));
        return json is null ? null : JsonSerializer.Deserialize<UgcAsset>(json, Json);
    }

    public void PutUgc(string kind, UgcAsset asset)
    {
        using var c = Open();
        Exec(c, "INSERT OR REPLACE INTO ugc (kind, asset_id, version_id, json) VALUES ($k, $a, $v, $j)",
            ("$k", kind), ("$a", Key(asset.AssetId)), ("$v", Key(asset.VersionId)), ("$j", JsonSerializer.Serialize(asset, Json)));
    }

    // ---- Progress snapshots (per player) ------------------------------------------------

    /// <summary>The player's progress snapshots, as a store <c>ProgressService</c> can use.</summary>
    public ISnapshotStore SnapshotsFor(string xuid) => new ArchiveSnapshots(this, xuid);

    /// <summary>
    /// Copies the snapshots from the old JSON file into the archive for <paramref name="xuid"/>, once
    /// only: later calls (and other players) do nothing, so the file's snapshots go to the first
    /// player to sign in and aren't duplicated. The file is left where it is.
    /// </summary>
    public async Task<int> ImportSnapshotsAsync(SnapshotStore file, string xuid, CancellationToken ct = default)
    {
        const string flag = "snapshots-json-imported";
        using (var c = Open())
            if (Scalar<string>(c, "SELECT value FROM meta WHERE key = $k", ("$k", flag)) is not null) return 0;

        var snapshots = await file.LoadAsync(ct);
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        foreach (var s in snapshots) InsertSnapshot(conn, tx, xuid, s);
        Exec(conn, "INSERT OR REPLACE INTO meta (key, value) VALUES ($k, $v)", tx, ("$k", flag), ("$v", Time(DateTimeOffset.UtcNow)));
        tx.Commit();
        return snapshots.Count;
    }

    internal IReadOnlyList<ProgressSnapshot> LoadSnapshots(string xuid)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT taken_at, matches_completed, career_xp, active_pass, active_pass_xp
            FROM snapshots WHERE xuid = $x ORDER BY taken_at
            """;
        cmd.Parameters.AddWithValue("$x", xuid);
        var list = new List<ProgressSnapshot>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new ProgressSnapshot(
                DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                r.GetInt32(1), r.GetInt64(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetInt64(4)));
        return list;
    }

    internal void AddSnapshot(string xuid, ProgressSnapshot s)
    {
        using var c = Open();
        InsertSnapshot(c, null, xuid, s);
    }

    private static void InsertSnapshot(SqliteConnection c, SqliteTransaction? tx, string xuid, ProgressSnapshot s) =>
        Exec(c, """
            INSERT OR IGNORE INTO snapshots (xuid, taken_at, matches_completed, career_xp, active_pass, active_pass_xp)
            VALUES ($x, $t, $m, $c, $p, $px)
            """, tx, ("$x", xuid), ("$t", Time(s.TakenAt)), ("$m", s.MatchesCompleted), ("$c", s.CareerXpEarned),
            ("$p", s.ActivePass), ("$px", s.ActivePassXpEarned));

    // ---- Saved players (per owner) -------------------------------------------------------

    /// <summary>How many recent searches are kept for each owner; older ones are forgotten.</summary>
    public const int RecentSearchesKept = 10;

    /// <summary>
    /// The players <paramref name="owner"/> has found by gamertag or marked as favourites. Only
    /// their XUID, gamertag and when: nothing about when they play.
    /// </summary>
    public IReadOnlyList<SavedPlayer> SavedPlayers(string owner)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT xuid, gamertag, favourite_at, searched_at FROM saved_players
            WHERE owner = $o ORDER BY gamertag COLLATE NOCASE, xuid
            """;
        cmd.Parameters.AddWithValue("$o", owner);
        var list = new List<SavedPlayer>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new SavedPlayer(r.GetString(0), r.GetString(1),
                r.IsDBNull(2) ? null : ParseTime(r.GetString(2)), r.IsDBNull(3) ? null : ParseTime(r.GetString(3))));
        return list;
    }

    /// <summary>
    /// Remembers that <paramref name="owner"/> found the player by gamertag at <paramref name="at"/>.
    /// Only the <see cref="RecentSearchesKept"/> latest searches are kept.
    /// </summary>
    public void SaveSearch(string owner, string xuid, string gamertag, DateTimeOffset at)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Exec(c, """
            INSERT INTO saved_players (owner, xuid, gamertag, searched_at) VALUES ($o, $x, $g, $t)
            ON CONFLICT (owner, xuid) DO UPDATE SET gamertag = excluded.gamertag, searched_at = excluded.searched_at
            """, tx, ("$o", owner), ("$x", xuid), ("$g", gamertag), ("$t", Time(at)));
        Exec(c, """
            UPDATE saved_players SET searched_at = NULL
            WHERE owner = $o AND searched_at IS NOT NULL AND xuid NOT IN (
                SELECT xuid FROM saved_players WHERE owner = $o AND searched_at IS NOT NULL
                ORDER BY searched_at DESC, xuid LIMIT $n)
            """, tx, ("$o", owner), ("$n", RecentSearchesKept));
        DeleteUnused(c, tx, owner);
        tx.Commit();
    }

    /// <summary>Marks the player as one of <paramref name="owner"/>'s favourites, or stops it being one.</summary>
    public void SetFavourite(string owner, string xuid, string gamertag, bool favourite, DateTimeOffset at)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        if (favourite)
            Exec(c, """
                INSERT INTO saved_players (owner, xuid, gamertag, favourite_at) VALUES ($o, $x, $g, $t)
                ON CONFLICT (owner, xuid) DO UPDATE SET gamertag = excluded.gamertag,
                    favourite_at = COALESCE(saved_players.favourite_at, excluded.favourite_at)
                """, tx, ("$o", owner), ("$x", xuid), ("$g", gamertag), ("$t", Time(at)));
        else
            Exec(c, "UPDATE saved_players SET favourite_at = NULL WHERE owner = $o AND xuid = $x", tx, ("$o", owner), ("$x", xuid));
        DeleteUnused(c, tx, owner);
        tx.Commit();
    }

    /// <summary>Changes the gamertag kept for a saved player, after they've changed it.</summary>
    public void RenameSaved(string owner, string xuid, string gamertag)
    {
        using var c = Open();
        Exec(c, "UPDATE saved_players SET gamertag = $g WHERE owner = $o AND xuid = $x",
            ("$o", owner), ("$x", xuid), ("$g", gamertag));
    }

    /// <summary>Forgets <paramref name="owner"/>'s recent searches. Favourites stay.</summary>
    public void ForgetSearches(string owner)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Exec(c, "UPDATE saved_players SET searched_at = NULL WHERE owner = $o", tx, ("$o", owner));
        DeleteUnused(c, tx, owner);
        tx.Commit();
    }

    // A player who is neither a favourite nor a recent search isn't kept at all.
    private static void DeleteUnused(SqliteConnection c, SqliteTransaction tx, string owner) =>
        Exec(c, "DELETE FROM saved_players WHERE owner = $o AND favourite_at IS NULL AND searched_at IS NULL", tx, ("$o", owner));

    // ---- Goals (per owner) ---------------------------------------------------------------

    /// <summary>The goals <paramref name="owner"/> has set, oldest first.</summary>
    public IReadOnlyList<Goal> Goals(string owner)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, metric, target, period, created_at FROM goals WHERE owner = $o ORDER BY id";
        cmd.Parameters.AddWithValue("$o", owner);
        var list = new List<Goal>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            // A row this version can't read (written by a newer one) is skipped, not fatal.
            if (!Enum.TryParse<GoalMetric>(r.GetString(1), out var metric) || !Enum.TryParse<GoalPeriod>(r.GetString(3), out var period)) continue;
            list.Add(new Goal(r.GetInt64(0), metric, r.GetDouble(2), period, ParseTime(r.GetString(4))));
        }
        return list;
    }

    /// <summary>Adds a goal for <paramref name="owner"/> and returns it.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The target isn't a finite number, or isn't above zero for a metric that can't be negative.</exception>
    public Goal AddGoal(string owner, GoalMetric metric, double target, GoalPeriod period, DateTimeOffset at)
    {
        if (!double.IsFinite(target) || (metric != GoalMetric.Csr && target <= 0))
            throw new ArgumentOutOfRangeException(nameof(target), "The target must be a number above zero.");
        using var c = Open();
        using var tx = c.BeginTransaction();
        var id = (Scalar<long?>(c, "SELECT MAX(id) FROM goals WHERE owner = $o", ("$o", owner)) ?? 0) + 1;
        Exec(c, "INSERT INTO goals (owner, id, metric, target, period, created_at) VALUES ($o, $i, $m, $t, $p, $c)", tx,
            ("$o", owner), ("$i", id), ("$m", metric.ToString()), ("$t", target), ("$p", period.ToString()), ("$c", Time(at)));
        tx.Commit();
        return new Goal(id, metric, target, period, at.ToUniversalTime());
    }

    /// <summary>Removes one of <paramref name="owner"/>'s goals.</summary>
    public void DeleteGoal(string owner, long id)
    {
        using var c = Open();
        Exec(c, "DELETE FROM goals WHERE owner = $o AND id = $i", ("$o", owner), ("$i", id));
    }

    // ---- Summary and export -------------------------------------------------------------

    public ArchiveSummary Summary(string xuid)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*), MIN(h.start_time), MAX(h.start_time),
                   SUM(CASE WHEN m.match_id IS NOT NULL THEN 1 ELSE 0 END),
                   SUM(CASE WHEN s.json IS NOT NULL THEN 1 ELSE 0 END)
            FROM history_entries h
            LEFT JOIN matches m ON m.match_id = h.match_id
            LEFT JOIN skills s ON s.xuid = h.xuid AND s.match_id = h.match_id
            WHERE h.xuid = $x
            """;
        cmd.Parameters.AddWithValue("$x", xuid);
        using var r = cmd.ExecuteReader();
        r.Read();
        var size = new[] { _path, _path + "-wal" }.Where(File.Exists).Sum(f => new FileInfo(f).Length);
        return new ArchiveSummary(
            (int)r.GetInt64(0), r.IsDBNull(3) ? 0 : (int)r.GetInt64(3), r.IsDBNull(4) ? 0 : (int)r.GetInt64(4),
            r.IsDBNull(1) ? null : ParseTime(r.GetString(1)), r.IsDBNull(2) ? null : ParseTime(r.GetString(2)),
            size, ArchiveSchema.VersionOf(c));
    }

    /// <summary>One row per stored match for the player, oldest first, ready to write out as CSV or JSON.</summary>
    public IReadOnlyList<ArchiveRow> Rows(string xuid)
    {
        var names = new Dictionary<(string, string, string), string?>();
        string? Name(string kind, AssetRef? a)
        {
            if (a is null) return null;
            var key = (kind, a.AssetId, a.VersionId);
            if (!names.TryGetValue(key, out var n)) names[key] = n = GetUgc(kind, a)?.PublicName;
            return n;
        }

        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT h.json, m.json, s.json
            FROM history_entries h
            LEFT JOIN matches m ON m.match_id = h.match_id
            LEFT JOIN skills s ON s.xuid = h.xuid AND s.match_id = h.match_id
            WHERE h.xuid = $x ORDER BY h.start_time, h.match_id
            """;
        cmd.Parameters.AddWithValue("$x", xuid);
        var entries = new List<(MatchHistoryEntry, MatchStats?, MatchSkill?)>();
        using (var r = cmd.ExecuteReader())
            while (r.Read())
                entries.Add((JsonSerializer.Deserialize<MatchHistoryEntry>(r.GetString(0), Json)!,
                    r.IsDBNull(1) ? null : JsonSerializer.Deserialize<MatchStats>(r.GetString(1), Json),
                    r.IsDBNull(2) ? null : JsonSerializer.Deserialize<MatchSkill>(r.GetString(2), Json)));

        return entries.Select(x =>
        {
            var (e, match, skill) = x;
            var core = match?.Players.FirstOrDefault(p => p.Xuid == xuid)?.Stats?.CoreStats;
            return new ArchiveRow(
                e.MatchId, e.MatchInfo.StartTime, e.MatchInfo.EndTime, e.MatchInfo.Duration, e.Outcome.ToString(), e.Rank,
                Name("playlist", e.MatchInfo.Playlist), Name("mode", e.MatchInfo.UgcGameVariant), Name("map", e.MatchInfo.MapVariant),
                match?.IsPve(xuid), core?.Kills, core?.Deaths, core?.Assists, core?.KDA, core?.Score, core?.Accuracy,
                core?.DamageDealt, core?.DamageTaken, core?.Medals.Sum(m => m.Count),
                skill?.RankRecap?.PreMatchCsr is { IsRanked: true } pre ? pre.Value : null,
                skill?.RankRecap?.PostMatchCsr is { IsRanked: true } post ? post.Value : null,
                skill?.StatPerformances?.GetValueOrDefault("Kills")?.Expected,
                skill?.StatPerformances?.GetValueOrDefault("Deaths")?.Expected);
        }).ToList();
    }

    public void Dispose() => SqliteConnection.ClearPool(new SqliteConnection(_connectionString));

    /// <summary>
    /// Deletes the archive file and its SQLite side files, for every player. Nothing is made again
    /// until something is next stored or read.
    /// </summary>
    /// <exception cref="IOException">A file is in use and couldn't be deleted.</exception>
    public void Erase()
    {
        lock (_setup)
        {
            _ready = false;
            // Pooled connections keep the file open, which stops Windows deleting it.
            SqliteConnection.ClearPool(new SqliteConnection(_connectionString));
            foreach (var f in Files) File.Delete(f);
        }
    }

    /// <summary>The archive file, the SQLite side files next to it and its backup, those that exist now.</summary>
    public IEnumerable<string> Files =>
        new[] { _path, _path + "-wal", _path + "-shm", _path + "-journal" }.Where(File.Exists).Concat(Backups);

    /// <summary>
    /// The copy made before the last schema upgrade, named after the version it was copied at
    /// (<c>archive.db.v2.bak</c>). Only the newest is kept. It's an ordinary SQLite file, so an
    /// earlier version of Ancilla can open it if you rename it back.
    /// </summary>
    public IEnumerable<string> Backups
    {
        get
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(_path))!;
            if (!Directory.Exists(dir)) return [];
            var name = Path.GetFileName(_path);
            return Directory.EnumerateFiles(dir, name + ".v*.bak")
                .Where(f => int.TryParse(Path.GetFileName(f)[(name.Length + 2)..^4], NumberStyles.None, CultureInfo.InvariantCulture, out _))
                .ToList();
        }
    }

    private string BackupPath(int version) => $"{_path}.v{version}.bak";

    /// <summary>
    /// Copies the archive as it is before a migration changes it, through SQLite's backup API, so
    /// the copy is consistent and includes what's still in the WAL file. Written to a temporary name
    /// first, so a copy cut short is never taken for a good one; then older backups are removed. If
    /// the copy can't be made, the exception stops the upgrade and the archive is left untouched.
    /// </summary>
    private void BackUp(SqliteConnection source, int version)
    {
        var target = BackupPath(version);
        var partial = target + ".partial";
        if (File.Exists(partial)) File.Delete(partial);
        var builder = new SqliteConnectionStringBuilder { DataSource = partial, Pooling = false };
        using (var copy = new SqliteConnection(builder.ToString()))
        {
            copy.Open();
            source.BackupDatabase(copy);
        }
        File.Move(partial, target, overwrite: true);
        foreach (var old in Backups.Where(f => !string.Equals(Path.GetFullPath(f), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)))
            File.Delete(old);
    }

    // ---- Plumbing -----------------------------------------------------------------------

    private SqliteConnection Open()
    {
        if (!_ready)
        {
            lock (_setup)
            {
                if (!_ready)
                {
                    var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    using var setup = new SqliteConnection(_connectionString);
                    setup.Open();
                    Exec(setup, "PRAGMA journal_mode = WAL");
                    var version = ArchiveSchema.VersionOf(setup);
                    if (version is > 0 && version < ArchiveSchema.Latest) BackUp(setup, version);
                    ArchiveSchema.Upgrade(setup);
                    _ready = true;
                }
            }
        }
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    // IDs are GUIDs, which the API sends in lower case.
    private static string Key(string id) => id.ToLowerInvariant();
    private static string Time(DateTimeOffset t) => t.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseTime(string s) =>
        DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static int Exec(SqliteConnection c, string sql, params (string, object?)[] args) => Exec(c, sql, null, args);

    private static int Exec(SqliteConnection c, string sql, SqliteTransaction? tx, params (string, object?)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    private static T? Scalar<T>(SqliteConnection c, string sql, params (string, object?)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var v = cmd.ExecuteScalar();
        if (v is null or DBNull) return default;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(v, target, CultureInfo.InvariantCulture);
    }

    private sealed class ArchiveSnapshots(ArchiveStore store, string xuid) : ISnapshotStore
    {
        public Task<IReadOnlyList<ProgressSnapshot>> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(store.LoadSnapshots(xuid));

        public Task<IReadOnlyList<ProgressSnapshot>> AppendAsync(ProgressSnapshot snapshot, CancellationToken ct = default)
        {
            var all = store.LoadSnapshots(xuid);
            if (!ISnapshotStore.IsNew(all.LastOrDefault(), snapshot)) return Task.FromResult(all);
            store.AddSnapshot(xuid, snapshot);
            return Task.FromResult(store.LoadSnapshots(xuid));
        }
    }
}
