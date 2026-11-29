using Ancilla.Core;
using Ancilla.Testing;
using Ancilla.UI.Components.Pages;
using Ancilla.UI.Components.Shared;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using static Ancilla.Testing.Spartans;

namespace Ancilla.UI.Tests.Components;

/// <summary>The Stats, Medals, Matches, Trends and Insights pages at /players/{xuid}/…, for someone else.</summary>
public sealed class OtherPlayerPageTests : ComponentTest
{
    private NavigationManager Nav => Services.GetRequiredService<NavigationManager>();

    // Kat is in some of Noble Six's games, not all, so her numbers differ from his.
    private int KatPvp => H.World.Matchmade().Count(g => g.Player(Kat.Xuid) is not null && !g.IsPve);
    // Fred plays the free-for-all games, not the team ones Kat is in, so his PvP count differs.
    private int FredPvp => H.World.Matchmade().Count(g => g.Player(Fred.Xuid) is not null && !g.IsPve);
    private int KatMatchmade => H.World.Matchmade().Count(g => g.Player(Kat.Xuid) is not null);

    private static string Tile<T>(IRenderedComponent<T> cut, string label) where T : IComponent =>
        cut.FindAll(".tile").First(t => t.QuerySelector(".label")!.TextContent.StartsWith(label)).QuerySelector(".value")!.TextContent;

    private void NothingOfKatsArchived()
    {
        Assert.Equal(0, H.Archive.CountHistory(Kat.Xuid, MatchHistoryType.Matchmaking));
        Assert.Equal(0, H.Archive.CountHistory(Kat.Xuid, MatchHistoryType.All));
        Assert.All(H.World.GamesOf(Kat.Xuid), g => Assert.False(H.Archive.HasMatch(g.Id)));
    }

    [Fact]
    public async Task Stats_show_their_service_record()
    {
        await SignInAsync();
        // The tests mean something: everyone's numbers differ.
        Assert.NotEqual(KatPvp, H.World.Matchmade().Count(g => !g.IsPve));
        Assert.NotEqual(KatPvp, FredPvp);
        Assert.NotEqual(0, FredPvp);
        var cut = Render<Stats>(p => p.Add(x => x.Xuid, Kat.Xuid));
        cut.WaitForAssertion(() => Assert.Equal(KatPvp.ToString(), Tile(cut, "Matches")), Wait);
        cut.WaitForAssertion(() => Assert.Contains("Kat B320's lifetime matchmade stats.", cut.Markup), Wait);
        Assert.True(Requests($"xuid({Kat.Xuid})/Matchmade/servicerecord") > 0);
        Assert.Equal(0, Requests($"xuid({NobleSix.Xuid})/Matchmade/servicerecord"));
        cut.WaitForAssertion(() => Assert.Contains($"href=\"players/{Kat.Xuid}/stats/medals\"", cut.Markup), Wait);
    }

    [Fact]
    public async Task Medals_show_theirs()
    {
        await SignInAsync();
        var cut = Render<Medals>(p => p.Add(x => x.Xuid, Kat.Xuid));
        cut.WaitForAssertion(() => Assert.Contains("medals earned", cut.Markup), Wait);
        Assert.True(Requests($"xuid({Kat.Xuid})/Matchmade/servicerecord") > 0);
        Assert.Equal(0, Requests($"xuid({NobleSix.Xuid})/Matchmade/servicerecord"));
    }

    [Fact]
    public async Task Matches_list_their_games()
    {
        await SignInAsync();
        var cut = Render<Matches>(p => p.Add(x => x.Xuid, Kat.Xuid));
        cut.WaitForAssertion(() => Assert.Equal(KatMatchmade, cut.FindAll("a.match").Count), Wait);
        cut.WaitForAssertion(() => Assert.Contains("Kat B320's recent games.", cut.Markup), Wait);
        Assert.Empty(Session.Mine.Matches.Rows);   // your own list is untouched
        NothingOfKatsArchived();
    }

    [Fact]
    public async Task Trends_use_their_games_and_keep_nothing()
    {
        await SignInAsync();
        var cut = Render<Trends>(p => p.Add(x => x.Xuid, Kat.Xuid));
        cut.WaitForAssertion(() => Assert.Equal(KatPvp.ToString(), Tile(cut, "PvP games")), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading skill data…", cut.Markup), Wait);
        Assert.Contains("The line is their K/D", cut.Markup);
        Assert.True(Requests($"players=xuid({Kat.Xuid})") > 0);   // her skill results, not yours
        Assert.Equal(0, Requests($"players=xuid({NobleSix.Xuid})"));
        NothingOfKatsArchived();
    }

    [Fact]
    public async Task Insights_use_their_games_and_keep_nothing()
    {
        await SignInAsync();
        var cut = Render<Insights>(p => p.Add(x => x.Xuid, Kat.Xuid));
        cut.WaitForAssertion(() => Assert.Contains("Where they do best", cut.Markup), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading skill data…", cut.Markup), Wait);
        Assert.Contains("Where Kat B320 does well", cut.Markup);
        NothingOfKatsArchived();
    }

    // ---- Their Home ----------------------------------------------------------------------

    [Fact]
    public async Task Home_is_their_overview_without_progress()
    {
        await SignInAsync();
        var cut = Render<Home>(p => p.Add(x => x.Xuid, Kat.Xuid));
        cut.WaitForAssertion(() => Assert.Equal("Kat B320", cut.Find("h1").TextContent.Trim()), Wait);
        cut.WaitForAssertion(() => Assert.Contains("Kat B320's most earned medals.", cut.Markup), Wait);
        cut.WaitForAssertion(() => Assert.Contains("Seen most in their last", cut.Markup), Wait);
        Assert.Equal(["Stats", "Matches", "Players"], cut.FindAll("section.card h2").Select(h => h.TextContent));
        Assert.Empty(cut.FindAll("img.rank"));
        Assert.Empty(cut.FindAll(".stag"));
        // Progress, rank and service tags need their own sign-in, so nothing asks the economy service about them.
        Assert.DoesNotContain(H.Halo.Requests, r => r.Uri.Host.StartsWith("economy.") && r.Uri.ToString().Contains(Kat.Xuid));

        var links = cut.FindAll("a").Select(a => a.GetAttribute("href")).ToList();
        Assert.Contains($"players/{Kat.Xuid}/stats", links);
        Assert.Contains($"players/{Kat.Xuid}/matches/trends", links);
        Assert.Contains(links, l => l!.StartsWith($"players/{Kat.Xuid}/matches/{HaloWorld.Ids.Match(0)[..8]}"));
        Assert.DoesNotContain("matches/players", links);   // the Players page is yours only
        NothingOfKatsArchived();
    }

    [Fact]
    public async Task Their_players_link_to_those_players_pages()
    {
        await SignInAsync();
        var cut = Render<Home>(p => p.Add(x => x.Xuid, Kat.Xuid));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".people a")), Wait);
        var links = cut.FindAll(".people a").Select(a => a.GetAttribute("href")).ToList();
        Assert.Contains($"players/{Emile.Xuid}", links);   // their pages, not a head-to-head with you
        Assert.DoesNotContain(links, l => l!.EndsWith("/versus"));
    }

    // ---- Their match pages --------------------------------------------------------------

    [Fact]
    public async Task A_match_from_their_history_is_from_their_side()
    {
        await SignInAsync();
        var game = H.World.Matchmade().First(g => g.Player(Kat.Xuid) is not null && !g.IsPve && g.Stats.MatchInfo.TeamsEnabled);
        var cut = Render<MatchDetail>(p => p.Add(x => x.Xuid, Kat.Xuid).Add(x => x.MatchId, game.Id));
        cut.WaitForAssertion(() => Assert.Contains("Kat B320's medals", cut.Markup), Wait);
        Assert.Contains("Kat B320", cut.Find("tr.me").TextContent);
        Assert.Single(cut.FindAll("tr.me"));
        var kat = game.Player(Kat.Xuid)!.Stats!.CoreStats;
        Assert.Contains($"{kat.Kills} / {kat.Deaths} / {kat.Assists}", cut.Markup);
        Assert.Contains("Kat B320's mode stats", cut.Markup);
        cut.WaitForAssertion(() => Assert.Contains("Against expectations", cut.Markup), Wait);
        Assert.Contains("their team first", cut.Markup);
        Assert.True(Requests($"players=xuid({Kat.Xuid})") > 0);
        Assert.Equal(0, Requests($"players=xuid({NobleSix.Xuid})"));

        Assert.Equal($"players/{Kat.Xuid}/matches", cut.Find("p.back a").GetAttribute("href"));
        Assert.Equal($"players/{Kat.Xuid}/matches/{game.Id}/timeline", cut.Find(".timeline-link a").GetAttribute("href"));
        Assert.Equal("", cut.FindAll("a.name").Single(a => a.TextContent == "Noble Six").GetAttribute("href"));   // you go to your own Home
        Assert.Equal($"players/{Emile.Xuid}", cut.FindAll("a.name").Single(a => a.TextContent == "Emile A239").GetAttribute("href"));
    }

    [Fact]
    public async Task Your_match_page_still_highlights_you()
    {
        await SignInAsync();
        var game = H.World.Matchmade().First(g => g.Player(Kat.Xuid) is not null && !g.IsPve && g.Stats.MatchInfo.TeamsEnabled);
        var cut = Render<MatchDetail>(p => p.Add(x => x.MatchId, game.Id));
        cut.WaitForAssertion(() => Assert.Contains("Your medals", cut.Markup), Wait);
        Assert.Contains("Noble Six", cut.Find("tr.me").TextContent);
        Assert.Equal($"players/{Kat.Xuid}", cut.FindAll("a.name").Single(a => a.TextContent == "Kat B320").GetAttribute("href"));
    }

    [Fact]
    public async Task Moving_to_another_match_reloads_it()
    {
        await SignInAsync();
        var games = H.World.Matchmade().Where(g => g.Player(Kat.Xuid) is not null).Take(2).ToList();
        var cut = Render<MatchDetail>(p => p.Add(x => x.Xuid, Kat.Xuid).Add(x => x.MatchId, games[0].Id));
        cut.WaitForAssertion(() => Assert.Contains("Kat B320's medals", cut.Markup), Wait);
        OnRenderer(cut, () => cut.Render(p => p.Add(x => x.Xuid, Kat.Xuid).Add(x => x.MatchId, games[1].Id)));
        cut.WaitForAssertion(() => Assert.Equal(1, Requests($"/matches/{games[1].Id}/stats")), Wait);
        cut.WaitForAssertion(() => Assert.Contains("Kat B320's medals", cut.Markup), Wait);
    }

    [Fact]
    public async Task A_bad_match_link_for_them_still_says_so()
    {
        await SignInAsync();
        var cut = Render<MatchDetail>(p => p.Add(x => x.Xuid, Kat.Xuid).Add(x => x.MatchId, "halo-3"));
        cut.WaitForAssertion(() => Assert.Equal("That isn't a valid match link.", cut.Find("p.error").TextContent), Wait);
        var bad = Render<MatchDetail>(p => p.Add(x => x.Xuid, "arbiter").Add(x => x.MatchId, H.World.Games[0].Id));
        Assert.Equal("That isn't a valid player link.", bad.Find("p.error").TextContent);
    }

    [Fact]
    public async Task Their_timeline_starts_on_them()
    {
        await SignInAsync();
        var game = H.World.Films.Keys.Select(H.World.GameById).First(g => g.Player(Fred.Xuid) is not null);
        var cut = Render<MatchTimelinePage>(p => p.Add(x => x.Xuid, Fred.Xuid).Add(x => x.MatchId, game.Id));
        Click(cut, "section.intro button", "Load the timeline");
        cut.WaitForAssertion(() => Assert.Contains("Kill feed", cut.Markup), Wait);
        Assert.Contains("Fred 104", cut.Find("tr.me").TextContent);
        Assert.Equal($"players/{Fred.Xuid}/matches/{game.Id}", cut.Find("p.back a").GetAttribute("href"));
    }

    // ---- Moving between players ----------------------------------------------------------

    [Fact]
    public async Task Moving_to_another_player_reloads_the_page()
    {
        await SignInAsync();
        var cut = Render<Stats>(p => p.Add(x => x.Xuid, Kat.Xuid));
        cut.WaitForAssertion(() => Assert.Equal(KatPvp.ToString(), Tile(cut, "Matches")), Wait);

        OnRenderer(cut, () => cut.Render(p => p.Add(x => x.Xuid, Fred.Xuid)));
        cut.WaitForAssertion(() => Assert.Equal(FredPvp.ToString(), Tile(cut, "Matches")), Wait);
        cut.WaitForAssertion(() => Assert.Contains("Fred 104's lifetime", cut.Markup), Wait);
    }

    [Fact]
    public async Task Trends_moving_to_another_player_mid_load_ends_on_the_new_one()
    {
        await SignInAsync();
        H.Halo.Latency = TimeSpan.FromMilliseconds(20);
        var cut = Render<Trends>(p => p.Add(x => x.Xuid, Kat.Xuid));
        OnRenderer(cut, () => cut.Render(p => p.Add(x => x.Xuid, Fred.Xuid)));
        cut.WaitForAssertion(() => Assert.Equal(FredPvp.ToString(), Tile(cut, "PvP games")), Wait);
    }

    [Theory]
    [InlineData("arbiter")]
    [InlineData("-1")]
    [InlineData("1e9")]
    public async Task Bad_player_links_say_so(string xuid)
    {
        await SignInAsync();
        Assert.Equal("That isn't a valid player link.", Render<Stats>(p => p.Add(x => x.Xuid, xuid)).Find("p.error").TextContent);
        Assert.Equal("That isn't a valid player link.", Render<Medals>(p => p.Add(x => x.Xuid, xuid)).Find("p.error").TextContent);
        Assert.Equal("That isn't a valid player link.", Render<Matches>(p => p.Add(x => x.Xuid, xuid)).Find("p.error").TextContent);
        Assert.Equal("That isn't a valid player link.", Render<Trends>(p => p.Add(x => x.Xuid, xuid)).Find("p.error").TextContent);
        Assert.Equal("That isn't a valid player link.", Render<Insights>(p => p.Add(x => x.Xuid, xuid)).Find("p.error").TextContent);
        Assert.Equal(0, Requests("halostats"));
    }

    [Fact]
    public async Task A_player_who_doesnt_exist_gets_a_plain_message()
    {
        await SignInAsync();
        const string message = "Halo Waypoint has no stats for this player.";
        var stats = Render<Stats>(p => p.Add(x => x.Xuid, MissingInAction));
        stats.WaitForAssertion(() => Assert.StartsWith(message, stats.Find("p.error").TextContent), Wait);
        var matches = Render<Matches>(p => p.Add(x => x.Xuid, MissingInAction));
        matches.WaitForAssertion(() => Assert.StartsWith(message, matches.Find("p.error").TextContent), Wait);
        var trends = Render<Trends>(p => p.Add(x => x.Xuid, MissingInAction));
        trends.WaitForAssertion(() => Assert.StartsWith(message, trends.Find("p.error").TextContent), Wait);
        var insights = Render<Insights>(p => p.Add(x => x.Xuid, MissingInAction));
        insights.WaitForAssertion(() => Assert.StartsWith(message, insights.Find("p.error").TextContent), Wait);

        // The error doesn't show the request URL, which has their XUID in it.
        Assert.All(new[] { stats.Markup, matches.Markup, trends.Markup, insights.Markup },
            m => Assert.DoesNotContain(MissingInAction, m));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("/stats", "stats")]
    [InlineData("/matches/trends?x=1", "matches/trends?x=1")]
    public async Task Your_own_xuid_goes_to_your_own_page(string page, string yours)
    {
        await SignInAsync();
        Nav.NavigateTo($"players/{NobleSix.Xuid}{page}");
        if (page.StartsWith("/matches/trends")) Render<Trends>(p => p.Add(x => x.Xuid, NobleSix.Xuid));
        else if (page == "") Render<Home>(p => p.Add(x => x.Xuid, NobleSix.Xuid));
        else Render<Stats>(p => p.Add(x => x.Xuid, NobleSix.Xuid));
        Assert.Equal(yours, Nav.ToBaseRelativePath(Nav.Uri));
    }

    [Theory]
    [InlineData("players/1001", "")]
    [InlineData("players/1001/", "")]
    [InlineData("players/1001/matches/000ba771-0000-4000-8000-000000000001", "matches/000ba771-0000-4000-8000-000000000001")]
    [InlineData("players/1001/stats/medals", "stats/medals")]
    [InlineData("players/1001/matches/insights?range=50", "matches/insights?range=50")]
    [InlineData("players/1001/versus?range=10", "matches/players?range=10")]
    [InlineData("stats", "stats")]
    public void Own_paths(string path, string own) => Assert.Equal(own, PlayerPage.OwnPath(path));
}
