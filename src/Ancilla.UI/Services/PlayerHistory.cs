using Ancilla.Core;
using Ancilla.Data;

namespace Ancilla.UI.Services;

/// <summary>
/// Where one player's match history and skill results are kept: the archive for the signed-in
/// player (<see cref="ArchivedHistory"/>), memory for anyone else (<see cref="MemoryHistory"/>), so
/// looking someone up leaves no record on disk of when they play.
/// </summary>
internal interface IPlayerHistory
{
    int Count(MatchHistoryType type);
    /// <summary>The newest <paramref name="limit"/> entries, newest first.</summary>
    IReadOnlyList<MatchHistoryEntry> Get(MatchHistoryType type, int limit = int.MaxValue);
    bool Has(MatchHistoryType type, string matchId);
    void Put(MatchHistoryType type, IEnumerable<MatchHistoryEntry> entries);
    /// <summary>Whether the API has been paged to the end of this list.</summary>
    bool IsComplete(MatchHistoryType type);
    void SetComplete(MatchHistoryType type);
    /// <summary>Whether a skill result is known; <paramref name="skill"/> is null for matches known to have none.</summary>
    bool TryGetSkill(string matchId, out MatchSkill? skill);
    void PutSkill(string matchId, MatchSkill? skill);
}

/// <summary>The signed-in player's history, in the archive.</summary>
internal sealed class ArchivedHistory(ArchiveStore archive, string xuid) : IPlayerHistory
{
    public int Count(MatchHistoryType type) => archive.CountHistory(xuid, type);
    public IReadOnlyList<MatchHistoryEntry> Get(MatchHistoryType type, int limit = int.MaxValue) => archive.GetHistory(xuid, type, limit);
    public bool Has(MatchHistoryType type, string matchId) => archive.HasHistory(xuid, type, matchId);
    public void Put(MatchHistoryType type, IEnumerable<MatchHistoryEntry> entries) => archive.PutHistory(xuid, type, entries);
    public bool IsComplete(MatchHistoryType type) => archive.IsComplete(xuid, type);
    public void SetComplete(MatchHistoryType type) => archive.SetComplete(xuid, type, true);
    public bool TryGetSkill(string matchId, out MatchSkill? skill) => archive.TryGetSkill(xuid, matchId, out skill);
    public void PutSkill(string matchId, MatchSkill? skill) => archive.PutSkill(xuid, matchId, skill);
}

/// <summary>Another player's history, in memory until sign-out.</summary>
internal sealed class MemoryHistory : IPlayerHistory
{
    private readonly Lock _gate = new();
    private readonly Dictionary<MatchHistoryType, Dictionary<string, MatchHistoryEntry>> _lists = [];
    private readonly HashSet<MatchHistoryType> _complete = [];
    private readonly Dictionary<string, MatchSkill?> _skills = new(StringComparer.OrdinalIgnoreCase);

    private Dictionary<string, MatchHistoryEntry> List(MatchHistoryType type)
    {
        if (!_lists.TryGetValue(type, out var list))
            _lists[type] = list = new(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    public int Count(MatchHistoryType type)
    {
        lock (_gate) return List(type).Count;
    }

    public IReadOnlyList<MatchHistoryEntry> Get(MatchHistoryType type, int limit = int.MaxValue)
    {
        // The archive's order: newest first, ties broken by match ID.
        lock (_gate)
            return List(type).Values
                .OrderByDescending(e => e.MatchInfo.StartTime)
                .ThenBy(e => e.MatchId.ToLowerInvariant(), StringComparer.Ordinal)
                .Take(limit).ToList();
    }

    public bool Has(MatchHistoryType type, string matchId)
    {
        lock (_gate) return List(type).ContainsKey(matchId);
    }

    public void Put(MatchHistoryType type, IEnumerable<MatchHistoryEntry> entries)
    {
        lock (_gate)
        {
            var list = List(type);
            foreach (var e in entries) list[e.MatchId] = e;
        }
    }

    public bool IsComplete(MatchHistoryType type)
    {
        lock (_gate) return _complete.Contains(type);
    }

    public void SetComplete(MatchHistoryType type)
    {
        lock (_gate) _complete.Add(type);
    }

    public bool TryGetSkill(string matchId, out MatchSkill? skill)
    {
        lock (_gate) return _skills.TryGetValue(matchId, out skill);
    }

    public void PutSkill(string matchId, MatchSkill? skill)
    {
        lock (_gate) _skills[matchId] = skill;
    }
}
