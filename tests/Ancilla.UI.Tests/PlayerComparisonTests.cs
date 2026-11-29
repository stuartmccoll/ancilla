using Ancilla.Core;
using Ancilla.UI.Services;
using static Ancilla.Testing.Spartans;
using static Ancilla.UI.Services.PlayerComparison;

namespace Ancilla.UI.Tests;

public sealed class PlayerComparisonTests
{
    private static ServiceRecord Record(int matches, int wins, int kills, int deaths, int assists = 0, long damage = 0, double accuracy = 50) => new()
    {
        MatchesCompleted = matches,
        Wins = wins,
        Losses = matches - wins,
        TimePlayed = $"PT{matches * 10}M",
        CoreStats = new CoreStats { Kills = kills, Deaths = deaths, Assists = assists, DamageDealt = damage, DamageTaken = 1000, Accuracy = accuracy },
    };

    private static Row Find(IReadOnlyList<Row> rows, string label) => rows.Single(r => r.Label == label);

    [Fact]
    public void Counts_are_per_match_so_more_games_dont_win()
    {
        // Noble Six has twice the kills but twice the games too: per match it's a tie with Kat.
        var rows = Rows([Record(20, 10, 200, 100), Record(10, 5, 100, 50)]);
        var kills = Find(rows, "Kills");
        Assert.Equal([10.0, 10.0], kills.Values);
        Assert.Empty(kills.Best);   // everyone level: nobody is marked
        Assert.Equal("10.0", kills.Show(0));
    }

    [Fact]
    public void Higher_is_better_except_for_deaths()
    {
        var rows = Rows([Record(10, 7, 150, 100), Record(10, 4, 100, 60), Record(10, 5, 120, 90)]);
        Assert.Equal([0], Find(rows, "Win rate").Best);
        Assert.Equal([0], Find(rows, "Kills").Best);
        Assert.Equal([1], Find(rows, "Deaths").Best);        // fewest deaths
        Assert.Equal([1], Find(rows, "K/D").Best);           // 1.67 beats 1.50 and 1.33
        Assert.Equal("70.0%", Find(rows, "Win rate").Show(0));
        Assert.Equal("1.67", Find(rows, "K/D").Show(1));
    }

    [Fact]
    public void Ties_on_screen_share_the_best()
    {
        // 1.004 and 1.0 both show as 1.00, so they're level, and both beat 0.90.
        var rows = Rows([Record(10, 5, 1004, 1000), Record(10, 5, 100, 100), Record(10, 5, 90, 100)]);
        Assert.Equal([0, 1], Find(rows, "K/D").Best);
    }

    [Fact]
    public void Context_rows_have_no_best()
    {
        var rows = Rows([Record(30, 10, 10, 10), Record(10, 5, 10, 10)]);
        Assert.Empty(Find(rows, "Matches").Best);
        Assert.Empty(Find(rows, "Time played").Best);
        Assert.Equal("30", Find(rows, "Matches").Show(0));
        Assert.Equal("5h 0m", Find(rows, "Time played").Show(0));
    }

    [Fact]
    public void Missing_or_empty_records_show_a_dash_and_dont_lead()
    {
        var rows = Rows([Record(10, 5, 100, 100), null, Record(0, 0, 0, 0)]);
        var kd = Find(rows, "K/D");
        Assert.Equal([1.0, null, null], kd.Values);
        Assert.Equal("—", kd.Show(1));
        Assert.Equal("—", kd.Show(2));
        Assert.Empty(kd.Best);   // one player with a figure has nobody to beat
    }

    [Fact]
    public void Every_row_has_one_value_per_player()
    {
        var rows = Rows([Record(10, 5, 100, 100), Record(10, 5, 100, 100), null, Record(1, 1, 1, 0)]);
        Assert.All(rows, r => Assert.Equal(4, r.Values.Count));
        Assert.Equal(1.0, Find(rows, "K/D").Values[3]);   // no deaths: K/D is just kills
    }

    [Theory]
    [InlineData("", 0, false)]
    [InlineData("312", 1, false)]
    [InlineData("312,320", 2, false)]
    [InlineData("312,312,320", 2, true)]
    [InlineData("312,arbiter,320", 2, true)]
    [InlineData("1,2,3,4,5", 4, true)]
    [InlineData(" 312 , 320 ", 2, false)]
    public void The_player_list_is_checked(string list, int count, bool dropped)
    {
        var xuids = ParsePlayers(list, out var wasDropped);
        Assert.Equal(count, xuids.Count);
        Assert.Equal(dropped, wasDropped);
        Assert.All(xuids, x => Assert.True(Ancilla.Core.HaloIds.IsXuid(x)));
    }

    [Fact]
    public void Links_list_the_players_in_order() =>
        Assert.Equal($"players/compare?players={NobleSix.Xuid},{Kat.Xuid}", Link([NobleSix.Xuid, Kat.Xuid]));
}
