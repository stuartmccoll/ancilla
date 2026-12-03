namespace Ancilla.Core;

/// <summary>One finished PvP game, boiled down to what sessions and goals need.</summary>
public sealed record SessionGame(
    string MatchId, DateTimeOffset Start, DateTimeOffset End, MatchOutcome Outcome,
    int Kills, int Deaths, double Accuracy, int? CsrBefore = null, int? CsrAfter = null)
{
    /// <summary>Kills minus deaths: how far ahead of the lobby you were, used to pick the best and worst game.</summary>
    public int Net => Kills - Deaths;

    public double KD => Deaths == 0 ? Kills : (double)Kills / Deaths;

    /// <summary>How much this game moved your CSR; null unless it was ranked and both ratings are known.</summary>
    public int? CsrChange => CsrBefore is { } b && CsrAfter is { } a ? a - b : null;
}

/// <summary>A run of games with no gap of <see cref="PlaySessions.Gap"/> or more between them, oldest game first.</summary>
public sealed record PlaySession(IReadOnlyList<SessionGame> Games)
{
    public DateTimeOffset Start => Games[0].Start;
    public DateTimeOffset End => Games.Max(g => g.End);
    public SessionSummary Summary => SessionSummary.Of(Games);
}

/// <summary>The totals for a set of games. Rates are null when there is nothing to divide by.</summary>
public sealed record SessionSummary(
    int Games, int Wins, int Losses, int Others, int Kills, int Deaths, double? Accuracy, int? CsrChange,
    SessionGame? Best, SessionGame? Worst)
{
    public double? WinRate => Games == 0 ? null : 100.0 * Wins / Games;

    public double? KD => Games == 0 ? null : Deaths == 0 ? Kills : (double)Kills / Deaths;

    public static SessionSummary Of(IReadOnlyList<SessionGame> games)
    {
        var wins = games.Count(g => g.Outcome == MatchOutcome.Win);
        var losses = games.Count(g => g.Outcome == MatchOutcome.Loss);
        // Best and worst by kills minus deaths; ties go to the better K/D, then the earlier game.
        var ordered = games.OrderByDescending(g => g.Net).ThenByDescending(g => g.KD).ThenBy(g => g.Start).ToList();
        return new SessionSummary(
            games.Count, wins, losses, games.Count - wins - losses,
            games.Sum(g => g.Kills), games.Sum(g => g.Deaths),
            games.Count == 0 ? null : games.Average(g => g.Accuracy),
            GoalMath.CsrChange(games),
            ordered.FirstOrDefault(), ordered.Count > 1 ? ordered[^1] : null);
    }
}

public static class PlaySessions
{
    /// <summary>A gap this long or longer between one game ending and the next starting begins a new session.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Groups games into sessions, oldest first. A game joins the current session unless it started
    /// <see cref="Gap"/> or more after the latest end so far (so overlapping games stay together).
    /// </summary>
    public static IReadOnlyList<PlaySession> Group(IEnumerable<SessionGame> games)
    {
        var sessions = new List<PlaySession>();
        List<SessionGame>? current = null;
        var latestEnd = DateTimeOffset.MinValue;
        foreach (var g in games.OrderBy(g => g.Start).ThenBy(g => g.MatchId, StringComparer.Ordinal))
        {
            if (current is null || g.Start - latestEnd >= Gap)
            {
                current = [];
                sessions.Add(new PlaySession(current));
                latestEnd = g.End;
            }
            else if (g.End > latestEnd) latestEnd = g.End;
            current.Add(g);
        }
        return sessions;
    }
}

public enum GoalMetric { KD, WinRate, Accuracy, Csr }

public enum GoalPeriod { Session, Week }

/// <summary>
/// A target for one metric over one period. It's a plain metric, target and period so other features
/// (such as coaching drills) can create goals of their own. Rates are in percent. A goal is met when the
/// value reaches the target; for <see cref="GoalMetric.Csr"/> the value is the change in CSR.
/// </summary>
public sealed record Goal(long Id, GoalMetric Metric, double Target, GoalPeriod Period, DateTimeOffset CreatedAt)
{
    public string MetricName => Metric switch
    {
        GoalMetric.KD => "K/D",
        GoalMetric.WinRate => "Win rate",
        GoalMetric.Accuracy => "Accuracy",
        _ => "CSR change",
    };

    public string PeriodName => Period == GoalPeriod.Session ? "per session" : "per week";
}

/// <summary>How one session or week went against a goal. <see cref="Value"/> is null when the games had nothing to measure.</summary>
public sealed record GoalResult(DateTimeOffset Start, string Label, int Games, double? Value, bool Met);

public static class GoalMath
{
    /// <summary>The value of <paramref name="metric"/> over the games, or null when they can't say (none, or no ranked games for CSR).</summary>
    public static double? Value(GoalMetric metric, IReadOnlyList<SessionGame> games)
    {
        if (games.Count == 0) return null;
        switch (metric)
        {
            case GoalMetric.KD:
                var deaths = games.Sum(g => g.Deaths);
                return deaths == 0 ? games.Sum(g => g.Kills) : (double)games.Sum(g => g.Kills) / deaths;
            case GoalMetric.WinRate:
                return 100.0 * games.Count(g => g.Outcome == MatchOutcome.Win) / games.Count;
            case GoalMetric.Accuracy:
                return games.Average(g => g.Accuracy);
            default:
                return CsrChange(games);
        }
    }

    /// <summary>The sum of each ranked game's CSR change, or null if none had both ratings.</summary>
    public static int? CsrChange(IEnumerable<SessionGame> games)
    {
        var changes = games.Select(g => g.CsrChange).OfType<int>().ToList();
        return changes.Count == 0 ? null : changes.Sum();
    }

    public static bool IsMet(Goal goal, double? value) => value is { } v && v >= goal.Target;

    /// <summary>The Monday (midnight, in <paramref name="zone"/>) of the week the time falls in.</summary>
    public static DateTimeOffset WeekStart(DateTimeOffset when, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(when, zone);
        var back = ((int)local.DayOfWeek + 6) % 7;   // Monday = 0
        var monday = local.Date.AddDays(-back);
        return new DateTimeOffset(monday, zone.GetUtcOffset(monday));
    }

    /// <summary>
    /// How each session (or week, by when its games started) went against the goal, oldest first.
    /// Games from before the goal was set still count, so a new goal has history to show.
    /// </summary>
    public static IReadOnlyList<GoalResult> Progress(Goal goal, IReadOnlyList<SessionGame> games, TimeZoneInfo zone)
    {
        IEnumerable<(DateTimeOffset Start, string Label, IReadOnlyList<SessionGame> Games)> buckets =
            goal.Period == GoalPeriod.Session
                ? PlaySessions.Group(games).Select(s => (s.Start, Label(s.Start, zone), s.Games))
                : games.GroupBy(g => WeekStart(g.Start, zone)).OrderBy(w => w.Key)
                    .Select(w => (w.Key, "Week of " + Label(w.Key, zone), (IReadOnlyList<SessionGame>)w.OrderBy(g => g.Start).ToList()));

        return buckets.Select(b =>
        {
            var value = Value(goal.Metric, b.Games);
            return new GoalResult(b.Start, b.Label, b.Games.Count, value, IsMet(goal, value));
        }).ToList();
    }

    private static string Label(DateTimeOffset when, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(when, zone).ToString("d MMM", System.Globalization.CultureInfo.CurrentCulture);
}
