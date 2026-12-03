namespace Ancilla.Core.Tests;

public class PlaySessionTests
{
    private static readonly DateTimeOffset T0 = new(2552, 8, 30, 12, 0, 0, TimeSpan.Zero);

    private static SessionGame Game(string id, DateTimeOffset start, int minutes = 10, MatchOutcome outcome = MatchOutcome.Win,
        int kills = 10, int deaths = 5, double accuracy = 50, int? before = null, int? after = null) =>
        new(id, start, start.AddMinutes(minutes), outcome, kills, deaths, accuracy, before, after);

    // ---- Grouping -----------------------------------------------------------------------

    [Fact]
    public void No_games_means_no_sessions() => Assert.Empty(PlaySessions.Group([]));

    [Fact]
    public void A_gap_under_thirty_minutes_keeps_one_session()
    {
        var a = Game("a", T0);                               // ends 12:10
        var b = Game("b", T0.AddMinutes(10 + 29).AddSeconds(59));
        var s = Assert.Single(PlaySessions.Group([a, b]));
        Assert.Equal(2, s.Games.Count);
    }

    [Fact]
    public void A_gap_of_exactly_thirty_minutes_starts_a_new_session()
    {
        var a = Game("a", T0);
        var b = Game("b", T0.AddMinutes(10 + 30));
        var sessions = PlaySessions.Group([a, b]);
        Assert.Equal(2, sessions.Count);
        Assert.Equal(["a"], sessions[0].Games.Select(g => g.MatchId));
        Assert.Equal(["b"], sessions[1].Games.Select(g => g.MatchId));
    }

    [Fact]
    public void The_gap_runs_from_the_end_of_a_game_not_its_start()
    {
        // 40 minutes between starts, but the first game ran 20, so only 20 minutes pass between them.
        var s = PlaySessions.Group([Game("a", T0, minutes: 20), Game("b", T0.AddMinutes(40))]);
        Assert.Single(s);
    }

    [Fact]
    public void Overlapping_games_stay_together_and_a_long_game_holds_the_session_open()
    {
        var long1 = Game("a", T0, minutes: 90);
        var short1 = Game("b", T0.AddMinutes(5), minutes: 5);
        var next = Game("c", T0.AddMinutes(90 + 29));        // 29 minutes after the long game ended
        var sessions = PlaySessions.Group([next, short1, long1]);   // out of order on purpose
        var one = Assert.Single(sessions);
        Assert.Equal(["a", "b", "c"], one.Games.Select(g => g.MatchId));
        Assert.Equal(T0.AddMinutes(90 + 29 + 10), one.End);
    }

    [Fact]
    public void Games_are_sorted_oldest_first_before_grouping()
    {
        var sessions = PlaySessions.Group([Game("late", T0.AddHours(5)), Game("early", T0)]);
        Assert.Equal(["early", "late"], sessions.Select(s => s.Games[0].MatchId));
    }

    // ---- Summary ------------------------------------------------------------------------

    [Fact]
    public void A_summary_totals_the_games_and_picks_the_best_and_worst()
    {
        var games = new[]
        {
            Game("a", T0, outcome: MatchOutcome.Win, kills: 20, deaths: 10, accuracy: 60, before: 1000, after: 1010),
            Game("b", T0.AddMinutes(15), outcome: MatchOutcome.Loss, kills: 5, deaths: 15, accuracy: 40, before: 1010, after: 1002),
            Game("c", T0.AddMinutes(30), outcome: MatchOutcome.Tie, kills: 10, deaths: 10, accuracy: 50),
        };
        var s = SessionSummary.Of(games);
        Assert.Equal(3, s.Games);
        Assert.Equal((1, 1, 1), (s.Wins, s.Losses, s.Others));
        Assert.Equal(35, s.Kills);
        Assert.Equal(35, s.Deaths);
        Assert.Equal(1.0, s.KD);
        Assert.Equal(100.0 / 3, s.WinRate!.Value, 9);
        Assert.Equal(50, s.Accuracy);
        Assert.Equal(2, s.CsrChange);   // +10 and -8; the unranked game has no change
        Assert.Equal("a", s.Best!.MatchId);
        Assert.Equal("b", s.Worst!.MatchId);
    }

    [Fact]
    public void A_one_game_session_has_a_best_and_no_worst_and_no_deaths_means_kills_for_kd()
    {
        var s = SessionSummary.Of([Game("a", T0, kills: 7, deaths: 0)]);
        Assert.Equal("a", s.Best!.MatchId);
        Assert.Null(s.Worst);
        Assert.Equal(7, s.KD);
        Assert.Null(s.CsrChange);
    }

    [Fact]
    public void An_empty_summary_has_nothing_to_divide()
    {
        var s = SessionSummary.Of([]);
        Assert.Null(s.KD);
        Assert.Null(s.WinRate);
        Assert.Null(s.Accuracy);
        Assert.Null(s.Best);
    }

    // ---- Goals --------------------------------------------------------------------------

    private static Goal G(GoalMetric m, double target, GoalPeriod p = GoalPeriod.Session) => new(1, m, target, p, T0);

    [Fact]
    public void Each_metric_is_worked_out_from_the_games()
    {
        var games = new[]
        {
            Game("a", T0, outcome: MatchOutcome.Win, kills: 12, deaths: 4, accuracy: 60, before: 1000, after: 1015),
            Game("b", T0.AddMinutes(15), outcome: MatchOutcome.Loss, kills: 6, deaths: 8, accuracy: 40, before: 1015, after: 1010),
        };
        Assert.Equal(1.5, GoalMath.Value(GoalMetric.KD, games));
        Assert.Equal(50, GoalMath.Value(GoalMetric.WinRate, games));
        Assert.Equal(50, GoalMath.Value(GoalMetric.Accuracy, games));
        Assert.Equal(10, GoalMath.Value(GoalMetric.Csr, games));
    }

    [Fact]
    public void There_is_no_value_without_games_and_csr_needs_a_ranked_game()
    {
        Assert.Null(GoalMath.Value(GoalMetric.KD, []));
        Assert.Null(GoalMath.Value(GoalMetric.Csr, [Game("a", T0)]));
    }

    [Fact]
    public void A_goal_is_met_when_the_value_reaches_the_target_exactly()
    {
        var goal = G(GoalMetric.KD, 1.5);
        Assert.True(GoalMath.IsMet(goal, 1.5));
        Assert.False(GoalMath.IsMet(goal, 1.49));
        Assert.False(GoalMath.IsMet(goal, null));
    }

    [Fact]
    public void A_session_goal_gives_one_result_per_session()
    {
        var games = new[]
        {
            Game("a", T0, kills: 20, deaths: 10),
            Game("b", T0.AddMinutes(15), kills: 10, deaths: 10),   // session 1: 30/20 = 1.5
            Game("c", T0.AddHours(3), kills: 5, deaths: 10),       // session 2: 0.5
        };
        var results = GoalMath.Progress(G(GoalMetric.KD, 1.5), games, TimeZoneInfo.Utc);
        Assert.Equal([2, 1], results.Select(r => r.Games));
        Assert.Equal([1.5, 0.5], results.Select(r => r.Value!.Value));
        Assert.Equal([true, false], results.Select(r => r.Met));
    }

    [Fact]
    public void Weeks_start_on_monday_in_the_given_zone()
    {
        var sunday = new DateTimeOffset(2026, 11, 22, 23, 30, 0, TimeSpan.Zero);
        var monday = sunday.AddMinutes(30);
        Assert.Equal(DayOfWeek.Sunday, sunday.DayOfWeek);
        Assert.Equal(new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero), GoalMath.WeekStart(sunday, TimeZoneInfo.Utc));
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero), GoalMath.WeekStart(monday, TimeZoneInfo.Utc));
        // An hour ahead of UTC, 23:30 on Sunday is already Monday.
        var ahead = TimeZoneInfo.CreateCustomTimeZone("ahead", TimeSpan.FromHours(1), "ahead", "ahead");
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.FromHours(1)), GoalMath.WeekStart(sunday, ahead));
    }

    [Fact]
    public void A_week_goal_gives_one_result_per_week_across_sessions()
    {
        var mon = new DateTimeOffset(2026, 11, 16, 18, 0, 0, TimeSpan.Zero);
        var games = new[]
        {
            Game("a", mon, outcome: MatchOutcome.Win),
            Game("b", mon.AddDays(2), outcome: MatchOutcome.Loss),   // same week, another session
            Game("c", mon.AddDays(7), outcome: MatchOutcome.Win),
        };
        var results = GoalMath.Progress(G(GoalMetric.WinRate, 50, GoalPeriod.Week), games, TimeZoneInfo.Utc);
        Assert.Equal([2, 1], results.Select(r => r.Games));
        Assert.Equal([50.0, 100.0], results.Select(r => r.Value!.Value));
        Assert.All(results, r => Assert.True(r.Met));
    }

    [Fact]
    public void A_csr_goal_with_no_ranked_games_is_not_met_and_has_no_value()
    {
        var results = GoalMath.Progress(G(GoalMetric.Csr, 10), [Game("a", T0)], TimeZoneInfo.Utc);
        var r = Assert.Single(results);
        Assert.Null(r.Value);
        Assert.False(r.Met);
    }
}
