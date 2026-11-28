using Ancilla.Core;

namespace Ancilla.UI.Services;

/// <summary>
/// Service records side by side, one row per stat. Counts that grow with games played are per match,
/// so a player with fewer games compares fairly; a few totals are shown for context, without a best.
/// </summary>
public static class PlayerComparison
{
    /// <summary>The most players one comparison shows.</summary>
    public const int MaxPlayers = 4;

    /// <summary>Which way is better for a row, or neither (a total shown for context).</summary>
    public enum Better { Higher, Lower, Neither }

    /// <summary>
    /// One stat for every player. A value is null where that player's record didn't load or has no
    /// matches. <see cref="Best"/> lists the leaders (ties share it); empty for context rows, or when
    /// fewer than two players have a value.
    /// </summary>
    public sealed record Row(string Label, IReadOnlyList<double?> Values, Func<double, string> Format, Better Better, string? Note = null)
    {
        public IReadOnlyList<int> Best { get; } = Leaders(Values, Format, Better);
        public string Show(int i) => Values[i] is { } v ? Format(v) : "—";
    }

    private static IReadOnlyList<int> Leaders(IReadOnlyList<double?> values, Func<double, string> format, Better better)
    {
        var known = values.Select((v, i) => (v, i)).Where(x => x.v is not null).ToList();
        if (better == Better.Neither || known.Count < 2) return [];
        var top = better == Better.Higher ? known.Max(x => x.v!.Value) : known.Min(x => x.v!.Value);
        // Values are shown rounded, so a tie on screen is a tie: everyone showing the top figure leads.
        var shown = format(top);
        var leaders = known.Where(x => format(x.v!.Value) == shown).Select(x => x.i).ToList();
        return leaders.Count == known.Count ? [] : leaders;   // all level: nobody is better
    }

    public static IReadOnlyList<Row> Rows(IReadOnlyList<ServiceRecord?> records)
    {
        // A record with no matches has nothing to compare, so it counts as missing.
        var rs = records.Select(r => r is { MatchesCompleted: > 0 } ? r : null).ToList();
        double? Of(Func<ServiceRecord, double> f, int i) => rs[i] is { } r ? f(r) : null;
        IReadOnlyList<double?> All(Func<ServiceRecord, double> f) => rs.Select((_, i) => Of(f, i)).ToList();
        IReadOnlyList<double?> PerMatch(Func<CoreStats, double> f) => All(r => f(r.CoreStats) / r.MatchesCompleted);

        Func<double, string> one = v => v.ToString("0.0");
        Func<double, string> two = v => v.ToString("F2");
        Func<double, string> pct = v => Fmt.Pct(v, 1);
        Func<double, string> whole = v => Fmt.N(v);
        return
        [
            new("Matches", All(r => r.MatchesCompleted), whole, Better.Neither),
            new("Time played", All(r => IsoDuration.Parse(r.TimePlayed).TotalSeconds), v => Fmt.Duration(TimeSpan.FromSeconds(v)), Better.Neither),
            new("Win rate", All(r => 100.0 * r.Wins / r.MatchesCompleted), pct, Better.Higher),
            new("K/D", All(r => r.CoreStats.KillDeathRatio), two, Better.Higher, "Kills ÷ deaths"),
            new("KDA", All(r => r.CoreStats.AverageKDA ?? 0), v => v.ToString("+0.00;-0.00;0"), Better.Higher, "Per match"),
            new("Kills", PerMatch(c => c.Kills), one, Better.Higher, "Per match"),
            new("Deaths", PerMatch(c => c.Deaths), one, Better.Lower, "Per match; fewer is better"),
            new("Assists", PerMatch(c => c.Assists), one, Better.Higher, "Per match"),
            new("Headshots", PerMatch(c => c.HeadshotKills), one, Better.Higher, "Per match"),
            new("Accuracy", All(r => r.CoreStats.Accuracy), pct, Better.Higher),
            new("Damage dealt", PerMatch(c => c.DamageDealt), whole, Better.Higher, "Per match"),
            new("Damage ratio", All(r => r.CoreStats.DamageTaken == 0 ? 0 : (double)r.CoreStats.DamageDealt / r.CoreStats.DamageTaken), two, Better.Higher, "Dealt ÷ taken"),
            new("Personal score", PerMatch(c => c.PersonalScore), whole, Better.Higher, "Per match"),
            new("Best killing spree", All(r => r.CoreStats.MaxKillingSpree), whole, Better.Higher),
        ];
    }

    /// <summary>
    /// The XUIDs in a <c>players=</c> list, in order: duplicates and malformed IDs dropped, at most
    /// <see cref="MaxPlayers"/>. <paramref name="dropped"/> says whether anything was left out.
    /// </summary>
    public static IReadOnlyList<string> ParsePlayers(string? list, out bool dropped)
    {
        var parts = (list ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var xuids = parts.Where(HaloIds.IsXuid).Distinct().ToList();
        dropped = xuids.Count != parts.Length || xuids.Count > MaxPlayers;
        return xuids.Take(MaxPlayers).ToList();
    }

    /// <summary>The comparison page's address for these players.</summary>
    public static string Link(IEnumerable<string> xuids) => "players/compare?players=" + string.Join(",", xuids);
}
