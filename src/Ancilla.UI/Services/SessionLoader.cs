using Ancilla.Core;

namespace Ancilla.UI.Services;

/// <summary>Loads a player's PvP games as <see cref="SessionGame"/>s, for the Sessions and Goals pages.</summary>
public static class SessionLoader
{
    /// <summary>The game's start, end and your stats, plus the skill result for ranked CSR. Firefight is left out, as in Trends.</summary>
    public sealed record Loaded(IReadOnlyList<SessionGame> Games, IReadOnlyDictionary<string, string> Names, int PveSkipped);

    public static async Task<Loaded> LoadAsync(PlayerData player, HaloSession session, int range, Action<int, int>? progress = null)
    {
        var xuid = player.Xuid;
        var recent = await player.GetRecentMatchesAsync(MatchHistoryType.Matchmaking, range, progress);
        var pve = 0;
        var picked = new List<(RecentMatch M, CoreStats S)>();
        foreach (var m in recent)
        {
            if (m.IsPve(xuid)) { pve++; continue; }
            if (m.Stats.Players.FirstOrDefault(p => p.Xuid == xuid)?.Stats?.CoreStats is { } s) picked.Add((m, s));
        }

        var skills = await player.GetSkillsAsync(picked.Select(p => p.M.Entry.MatchId));
        var names = new Dictionary<string, string>();
        var games = new List<SessionGame>();
        foreach (var (m, s) in picked)
        {
            var info = m.Entry.MatchInfo;
            var recap = skills.GetValueOrDefault(m.Entry.MatchId)?.RankRecap;
            int? before = recap?.PreMatchCsr is { IsRanked: true } pre ? pre.Value : null;
            int? after = recap?.PostMatchCsr is { IsRanked: true } post ? post.Value : null;
            games.Add(new SessionGame(m.Entry.MatchId, info.StartTime, info.EndTime, m.Entry.Outcome, s.Kills, s.Deaths, s.Accuracy, before, after));

            var mode = await session.GetModeAsync(info.UgcGameVariant);
            var map = await session.GetMapAsync(info.MapVariant);
            names[m.Entry.MatchId] = $"{mode?.PublicName ?? "Unknown mode"} on {map?.PublicName ?? "unknown map"}";
        }
        return new Loaded(games, names, pve);
    }
}
