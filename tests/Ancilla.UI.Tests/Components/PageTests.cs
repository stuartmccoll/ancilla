using Ancilla.Core;
using Ancilla.Testing;
using Ancilla.UI.Components.Pages;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using static Ancilla.Testing.Spartans;

namespace Ancilla.UI.Tests.Components;

public sealed class HomePageTests : ComponentTest
{
    [Fact]
    public async Task Shows_the_player_and_each_overview()
    {
        await SignInAsync();
        var cut = Render<Home>();
        cut.WaitForAssertion(() => Assert.Contains("matchmade games", cut.Find("header.profile").TextContent), Wait);
        Assert.StartsWith("Noble Six", cut.Find("h1").TextContent.Trim());
        Assert.Equal("B312", cut.Find("h1 .stag").TextContent);
        Assert.Equal(["Progress", "Stats", "Matches", "Players"], cut.FindAll("h2").Select(h => h.TextContent).Take(4));
        cut.WaitForAssertion(() => Assert.NotNull(Session.Report), Wait);
        Assert.Single(await Session.Snapshots.LoadAsync());   // opening the home page records a snapshot, in the archive
    }
}

public sealed class ProgressPageTests : ComponentTest
{
    [Fact]
    public async Task Shows_career_rank_and_owned_unfinished_passes()
    {
        await SignInAsync();
        var cut = Render<Progress>();
        cut.WaitForAssertion(() => Assert.Contains("Career rank", cut.Markup), Wait);
        Assert.Equal("Corporal Bronze 1", cut.Find(".rank-title").TextContent);
        Assert.Equal($"12 / {HaloWorld.CareerRanks} ranks done", cut.Find(".ranks-done").TextContent);
        Assert.Contains("Operation: Fall of Reach", cut.Markup);
        Assert.DoesNotContain("Operation: First Strike", cut.Markup);   // free track only
        Assert.DoesNotContain("Operation: Sacred Icon", cut.Markup);    // finished
    }

    [Fact]
    public async Task Toggles_show_unowned_and_completed_passes()
    {
        await SignInAsync();
        var cut = Render<Progress>();
        cut.WaitForAssertion(() => Assert.Contains("Battle passes", cut.Markup), Wait);
        Click(cut, "button.chip", "Free-track-only passes");
        Click(cut, "button.chip", "Completed passes");
        Assert.Contains("Operation: First Strike", cut.Markup);
        Assert.Contains("Operation: Sacred Icon", cut.Markup);
        Assert.Equal(2, cut.FindAll("button.chip[aria-pressed=true]").Count(b => b.TextContent.Contains("passes")));
    }

    [Fact]
    public async Task A_failure_is_shown_not_thrown()
    {
        H.Halo.Fail("careerrank1", System.Net.HttpStatusCode.ServiceUnavailable);
        await SignInAsync();
        var cut = Render<Progress>();
        cut.WaitForAssertion(() => Assert.StartsWith("503", cut.Find("p.error[role=alert]").TextContent), Wait);
    }
}

public sealed class ProgressForecastTests : ComponentTest
{
    [Fact]
    public async Task Snapshots_days_apart_give_a_Hero_date()
    {
        await H.Snapshots.AppendAsync(new ProgressSnapshot(DateTimeOffset.UtcNow.AddDays(-10), 0, 0));
        await SignInAsync();
        var cut = Render<Progress>();
        cut.WaitForAssertion(() => Assert.Contains("In about", cut.Markup), Wait);
        Assert.DoesNotContain("Needs snapshots at least a day apart", cut.Markup);
    }

    [Fact]
    public async Task A_figure_entered_by_hand_replaces_the_measured_one()
    {
        await SignInAsync();
        var cut = Render<Progress>();
        cut.WaitForAssertion(() => cut.Find(".xp-tile select"), Wait);
        OnRenderer(cut, () => cut.Find(".xp-tile select").Change("manual"));
        OnRenderer(cut, () => cut.Find(".xp-tile input[type=number]").Change("750"));
        Assert.Equal(750, Session.XpOverride);
        Assert.Equal("750", cut.Find(".xp-tile .value").TextContent);

        // Going back to a measured window drops the hand-entered figure.
        OnRenderer(cut, () => cut.Find(".xp-tile select").Change(XpAverageWindow.All[0].Key));
        Assert.Null(Session.XpOverride);
        Assert.Empty(cut.FindAll(".xp-tile input[type=number]"));
    }

    [Fact]
    public async Task Pass_columns_sort_up_then_down_then_back()
    {
        await SignInAsync();
        var cut = Render<Progress>();
        cut.WaitForAssertion(() => cut.Find("table.passes"), Wait);
        string Sort() => cut.FindAll("table.passes th")[0].GetAttribute("aria-sort")!;
        void Header() => OnRenderer(cut, () => cut.FindAll("table.passes th button.sort")[0].Click());

        Assert.Equal("none", Sort());
        Header(); Assert.Equal("ascending", Sort());
        Header(); Assert.Equal("descending", Sort());
        Header(); Assert.Equal("none", Sort());
    }
}

public sealed class StatsPageTests : ComponentTest
{
    private static string Tile(IRenderedComponent<Stats> cut, string label) =>
        cut.FindAll(".tile").First(t => t.QuerySelector(".label")!.TextContent == label).QuerySelector(".value")!.TextContent;

    [Fact]
    public async Task Pvp_by_default_with_ranked_csr()
    {
        await SignInAsync();
        var cut = Render<Stats>();
        var pvp = H.World.Matchmade().Count(g => !g.IsPve);
        cut.WaitForAssertion(() => Assert.Equal(pvp.ToString(), Tile(cut, "Matches")), Wait);
        cut.WaitForAssertion(() => Assert.Contains("Diamond 6", cut.Markup), Wait);
        Assert.Contains("Ranked Arena", cut.Markup);
    }

    [Fact]
    public async Task Changing_the_filter_reloads_and_is_remembered()
    {
        await SignInAsync();
        var cut = Render<Stats>();
        cut.WaitForAssertion(() => Assert.Contains("Diamond 6", cut.Markup), Wait);   // everything has loaded
        Click(cut, ".filter-bar button", "Firefight");
        var ff = H.World.Matchmade().Count(g => g.IsPve);
        cut.WaitForAssertion(() => Assert.Equal(ff.ToString(), Tile(cut, "Matches")), Wait);
        Assert.Equal(StatsScope.Firefight, Session.StatsFilter.Scope);
        Assert.DoesNotContain("<h2>Ranked</h2>", cut.Markup);   // no CSR for Firefight
    }

    [Fact]
    public async Task An_empty_filter_says_so()
    {
        await SignInAsync();
        Session.StatsFilter = new StatsFilter(StatsScope.Firefight, RankedFilter.Ranked);
        var cut = Render<Stats>();
        cut.WaitForAssertion(() => Assert.Contains("No matches for this filter yet.", cut.Markup), Wait);
    }
}

public sealed class MedalsPageTests : ComponentTest
{
    private static IEnumerable<string> Names(IRenderedComponent<Medals> cut) =>
        cut.FindAll(".medal-card").Select(c => c.TextContent);

    [Fact]
    public async Task Shows_earned_medals_by_default_and_counts_unknown_ones()
    {
        await SignInAsync();
        var cut = Render<Medals>();
        // Noble Six has earned Double Kill, Killing Spree and Perfect, plus one medal the metadata doesn't list.
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".medal-card").Count), Wait);
        Assert.DoesNotContain(Names(cut), n => n.Contains("Killjoy"));
        var hint = string.Join(' ', cut.Find(".results p.hint").TextContent.Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith("Plus 1 medal of 1 kind that Ancilla can't name yet", hint);

        Click(cut, "button.chip", "Not earned yet");
        Assert.Equal(2, cut.FindAll(".medal-card.unearned").Count);
        Assert.Empty(cut.FindAll(".results p.hint"));

        Click(cut, "button.chip", "All");
        Assert.Equal(5, cut.FindAll(".medal-card").Count);
    }

    [Fact]
    public async Task Difficulty_buttons_are_named_by_their_visible_text()
    {
        await SignInAsync();
        var cut = Render<Medals>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".collection button.seg")), Wait);

        // An aria-label that differs from what's on screen breaks voice control (WCAG 2.5.3).
        foreach (var button in cut.FindAll(".collection button.seg"))
        {
            Assert.Null(button.GetAttribute("aria-label"));
            Assert.Matches(@"^\S.* \d+/\d+ earned$", string.Join(' ', button.TextContent.Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries)));
        }

        OnRenderer(cut, () => cut.FindAll(".collection button.seg")[0].Click());
        Assert.Equal("true", cut.FindAll(".collection button.seg")[0].GetAttribute("aria-pressed"));
    }

    [Fact]
    public async Task Searches_names_and_descriptions()
    {
        await SignInAsync();
        var cut = Render<Medals>();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".medal-card").Count), Wait);
        Click(cut, "button.chip", "All");
        OnRenderer(cut, () => cut.Find("input.search").Input("spree"));
        Assert.Equal(2, cut.FindAll(".medal-card").Count);   // Killing Spree, and Killjoy's description
        OnRenderer(cut, () => cut.Find("input.search").Input("Scarab"));
        Assert.Equal("No medals match \"Scarab\".", cut.Find(".results p.muted").TextContent);
    }

    [Fact]
    public async Task Firefight_medals_are_counted_separately()
    {
        await SignInAsync();
        Session.MedalsFilter = new StatsFilter(StatsScope.Firefight);
        var cut = Render<Medals>();
        cut.WaitForAssertion(() => Assert.Contains(Names(cut), n => n.Contains("Killing Spree")), Wait);
        Assert.Equal(1, Requests("gameVariantCategory=42"));
    }
}

public sealed class MatchesPageTests : ComponentTest
{
    [Fact]
    public async Task Lists_matchmade_games_then_switches_to_custom()
    {
        await SignInAsync();
        var cut = Render<Matches>();
        cut.WaitForAssertion(() => Assert.Equal(HaloWorld.MatchmadeCount, cut.FindAll("a.match").Count), Wait);
        cut.WaitForAssertion(() => Assert.Equal("Slayer", cut.FindAll("a.match .mode")[0].TextContent), Wait);
        Assert.Equal($"matches/{HaloWorld.Ids.Match(0)}", cut.FindAll("a.match")[0].GetAttribute("href"));
        Assert.Empty(cut.FindAll("button.secondary"));   // nothing more to load

        Click(cut, ".chips button", "Custom");
        cut.WaitForAssertion(() => Assert.Equal(HaloWorld.CustomCount, cut.FindAll("a.match").Count), Wait);
    }

    [Fact]
    public async Task An_empty_history_says_so()
    {
        await SignInAsync();
        Session.Mine.SetMatchType(MatchHistoryType.Local);
        var cut = Render<Matches>();
        cut.WaitForAssertion(() => Assert.Contains("No matches found.", cut.Markup), Wait);
    }
}

public sealed class MatchDetailPageTests : ComponentTest
{
    [Theory]
    [InlineData("not-a-match")]
    [InlineData("000ba771-0000-4000-8000-000000000001%2F..%2Fusers")]
    public async Task Bad_links_get_a_friendly_message_and_no_api_call(string id)
    {
        await SignInAsync();
        var before = H.Halo.Requests.Count;
        var cut = Render<MatchDetail>(p => p.Add(x => x.MatchId, id));
        Assert.Equal("That isn't a valid match link.", cut.Find("p.error").TextContent);
        Assert.Equal(before, H.Halo.Requests.Count);
    }

    [Fact]
    public async Task A_ranked_team_game_shows_the_scoreboard_and_csr()
    {
        await SignInAsync();
        var game = H.World.Games[0];   // Ranked Slayer on Live Fire
        var cut = Render<MatchDetail>(p => p.Add(x => x.MatchId, game.Id));
        cut.WaitForAssertion(() => Assert.Equal("Slayer", cut.Find("h1").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.Contains("Against expectations", cut.Markup), Wait);
        Assert.Contains("Live Fire", cut.Find("header.hero").TextContent);
        Assert.Contains("Ranked Arena", cut.Find("header.hero").TextContent);
        Assert.Equal(["Eagle", "Cobra"], cut.FindAll(".team-name").Select(t => t.TextContent));
        Assert.Contains("CSR", cut.Find(".perf").TextContent);

        // Other players link to head-to-head; your own row is highlighted, not linked.
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("a.name"), a => a.TextContent == "Kat B320"), Wait);
        Assert.Equal($"matches/players/{Kat.Xuid}", cut.FindAll("a.name").Single(a => a.TextContent == "Kat B320").GetAttribute("href"));
        var mine = cut.Find("tr.me");
        Assert.Equal("Noble Six", mine.QuerySelector(".name")!.TextContent);
        Assert.Null(mine.QuerySelector("a"));
        Assert.Equal($"matches/{game.Id}/timeline", cut.Find(".timeline-link a").GetAttribute("href"));
    }

    [Fact]
    public async Task Free_for_all_lists_one_group_with_the_bot()
    {
        await SignInAsync();
        var game = H.World.Games.First(g => !g.Stats.MatchInfo.TeamsEnabled);
        var cut = Render<MatchDetail>(p => p.Add(x => x.MatchId, game.Id));
        cut.WaitForAssertion(() => Assert.Equal(["Players"], cut.FindAll(".team-name").Select(t => t.TextContent)), Wait);
        Assert.Contains(cut.FindAll("span.name"), s => s.TextContent == "Bot");
    }

    [Fact]
    public async Task A_custom_game_has_no_skill_section()
    {
        await SignInAsync();
        var game = H.World.Games.First(g => g.Type == MatchHistoryType.Custom);
        var cut = Render<MatchDetail>(p => p.Add(x => x.MatchId, game.Id));
        cut.WaitForAssertion(() => Assert.Contains("Scoreboard", cut.Markup), Wait);
        cut.WaitForAssertion(() => Assert.Contains("Your medals", cut.Markup), Wait);
        Assert.DoesNotContain("Against expectations", cut.Markup);
    }

    [Fact]
    public async Task A_match_that_does_not_exist_shows_the_error()
    {
        await SignInAsync();
        var cut = Render<MatchDetail>(p => p.Add(x => x.MatchId, HaloWorld.Ids.Match(999)));
        cut.WaitForAssertion(() => Assert.StartsWith("404", cut.Find("p.error[role=alert]").TextContent), Wait);
    }
}

public sealed class TimelinePageTests : ComponentTest
{
    [Fact]
    public async Task Bad_links_get_a_friendly_message()
    {
        await SignInAsync();
        var cut = Render<MatchTimelinePage>(p => p.Add(x => x.MatchId, "halo-3"));
        Assert.Equal("That isn't a valid match link.", cut.Find("p.error").TextContent);
    }

    [Fact]
    public async Task An_uncached_film_waits_to_be_asked_for()
    {
        await SignInAsync();
        var game = H.World.Games[1];
        var cut = Render<MatchTimelinePage>(p => p.Add(x => x.MatchId, game.Id));
        cut.WaitForAssertion(() => Assert.Contains("Oddball · Streets", cut.Markup), Wait);
        Assert.Equal("Load the timeline", cut.Find("section.intro button").TextContent);
        Assert.Equal(0, Requests("/spectate"));
    }

    [Fact]
    public async Task A_missing_film_can_be_retried()
    {
        await SignInAsync();
        var cut = Render<MatchTimelinePage>(p => p.Add(x => x.MatchId, H.World.Games[1].Id));
        cut.WaitForAssertion(() => cut.Find("section.intro button"), Wait);
        Click(cut, "section.intro button", "Load the timeline");
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("p.error[role=alert]")), Wait);
        Assert.Equal(1, Requests("/spectate"));
    }

    private IRenderedComponent<MatchTimelinePage> Loaded(string matchId)
    {
        var cut = Render<MatchTimelinePage>(p => p.Add(x => x.MatchId, matchId));
        Click(cut, "section.intro button", "Load the timeline");
        cut.WaitForAssertion(() => Assert.Contains("Kill feed", cut.Markup), Wait);
        return cut;
    }

    private static List<string> Feed(IRenderedComponent<MatchTimelinePage> cut) =>
        cut.FindAll("table.feed tbody tr").Select(r => string.Join(" | ", r.Children.Select(c => c.TextContent.Trim()))).ToList();

    [Fact]
    public async Task A_film_shows_the_kill_feed_players_and_kills_by_minute()
    {
        await SignInAsync();
        var cut = Loaded(HaloWorld.FilmMatchId);

        Assert.Equal(
        [
            $"0:30 | {NobleSix.Gamertag} killed {Kelly.Gamertag} | ",
            $"0:33 | {NobleSix.Gamertag} killed {Linda.Gamertag} | a medal",   // not in the medal book
            $"1:15 | {Linda.Gamertag} killed {Fred.Gamertag} | ",
            $"1:40 | {NobleSix.Gamertag} died (no killer recorded: a suicide, or killed by a bot) | ",
            $"2:10 | {Kelly.Gamertag} killed {NobleSix.Gamertag} | ",
        ], Feed(cut));

        // Players by team, then kills; the signed-in player's row is marked.
        var rows = cut.FindAll("section.scroll tbody tr");
        Assert.Equal([NobleSix.Gamertag, Fred.Gamertag, Kelly.Gamertag, Linda.Gamertag], rows.Select(r => r.Children[0].TextContent.Trim()));
        Assert.Equal("me", rows[0].ClassName);
        Assert.Equal(["2", "2", "2", Kelly.Gamertag], rows[0].Children.Skip(1).Take(3).Select(c => c.TextContent).Append(rows[0].Children[6].TextContent));

        // Kills by minute, with a table alternative: Eagle got both kills in the first minute.
        var minutes = cut.FindAll("details.table-view tbody tr");
        Assert.Equal("1 2 0", string.Join(" ", minutes[0].Children.Select(c => c.TextContent)));
        Assert.Equal(minutes.Count, cut.FindAll("svg.minutes rect.team0").Count);   // one bar per team per minute
        Assert.DoesNotContain("Map", cut.FindAll("h2").Select(h => h.TextContent));   // this film has no positions
    }

    [Fact]
    public async Task The_kill_feed_can_show_one_player()
    {
        await SignInAsync();
        var cut = Loaded(HaloWorld.FilmMatchId);
        OnRenderer(cut, () => cut.Find("section.card label.filter select").Change("1"));   // Fred
        Assert.Equal([$"1:15 | {Linda.Gamertag} killed {Fred.Gamertag} | "], Feed(cut));
    }

    [Fact]
    public async Task A_film_already_on_disk_shows_straight_away()
    {
        await SignInAsync();
        await Session.GetTimelineAsync(HaloWorld.FilmMatchId);
        var cut = Render<MatchTimelinePage>(p => p.Add(x => x.MatchId, HaloWorld.FilmMatchId));
        cut.WaitForAssertion(() => Assert.Contains("Kill feed", cut.Markup), Wait);
        Assert.Empty(cut.FindAll("section.intro"));
        Assert.Equal(1, Requests("/spectate"));
    }

    [Fact]
    public async Task An_unfinished_match_explains_why_there_is_no_timeline()
    {
        await SignInAsync();
        var cut = Render<MatchTimelinePage>(p => p.Add(x => x.MatchId, HaloWorld.UnfinishedFilmMatchId));
        Click(cut, "section.intro button", "Load the timeline");
        cut.WaitForAssertion(() => Assert.Contains("didn't end normally", cut.Find("p.error").TextContent), Wait);
        Assert.Empty(cut.FindAll("button"));   // trying again wouldn't help
    }

    [Fact]
    public async Task A_film_that_cannot_be_read_says_so()
    {
        var film = H.World.Films[HaloWorld.FilmMatchId];
        var header = film.Chunks.Keys.Single(k => k.EndsWith("filmChunk0"));
        var empty = Synthetic.HeaderChunk([]);   // a header with no players in it
        H.World.Films[HaloWorld.FilmMatchId] = film with
        {
            Manifest = film.Manifest.Replace($"\"ChunkSize\": {film.Chunks[header].Length},", $"\"ChunkSize\": {empty.Length},"),
            Chunks = film.Chunks.ToDictionary(c => c.Key, c => c.Key == header ? empty : c.Value),
        };
        await SignInAsync();
        var cut = Render<MatchTimelinePage>(p => p.Add(x => x.MatchId, HaloWorld.FilmMatchId));
        Click(cut, "section.intro button", "Load the timeline");
        cut.WaitForAssertion(() => Assert.Contains("couldn't be read", cut.Find("p.error").TextContent), Wait);
    }
}

public sealed class TrendsAndInsightsTests : ComponentTest
{
    [Fact]
    public async Task Trends_leave_firefight_out()
    {
        await SignInAsync();
        var cut = Render<Trends>();
        var pvp = H.World.Matchmade().Count(g => !g.IsPve);
        var ff = H.World.Matchmade().Count(g => g.IsPve);
        cut.WaitForAssertion(() => Assert.Contains("K/D by match", cut.Markup), Wait);
        var tile = cut.FindAll(".tile").First(t => t.TextContent.Contains("PvP games"));
        Assert.Equal(pvp.ToString(), tile.QuerySelector(".value")!.TextContent);
        Assert.Equal($"{ff} Firefight left out", tile.QuerySelector(".note")!.TextContent);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading skill data…", cut.Markup), Wait);
        Assert.Equal(cut.FindAll("details.table-view").Count, cut.FindAll("details.table-view > summary").Count(s => s.TextContent == "Show as table"));
        Assert.True(cut.FindAll("details.table-view").Count >= 3);
    }

    [Fact]
    public async Task Insights_leave_firefight_out()
    {
        await SignInAsync();
        var cut = Render<Insights>();
        cut.WaitForAssertion(() => Assert.Contains("Where you do best", cut.Markup), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading skill data…", cut.Markup), Wait);
        Assert.DoesNotContain("Behemoth", cut.Markup);                       // the Firefight map
        Assert.DoesNotContain("Firefight: King of the Hill", cut.Markup);
        Assert.Contains("Live Fire", cut.Markup);
    }
}

public sealed class PlayerPagesTests : ComponentTest
{
    [Fact]
    public async Task Players_lists_people_seen_more_than_once()
    {
        await SignInAsync();
        var cut = Render<Players>();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("a.who span"), s => s.TextContent == "Kat B320"), Wait);
        var names = cut.FindAll("a.who span").Select(s => s.TextContent).ToList();
        Assert.DoesNotContain("Noble Six", names);
        Assert.Contains("Thel Vadam", names);
        Assert.Equal($"matches/players/{Kat.Xuid}?range=100", cut.FindAll("a.who").First(a => a.TextContent.Contains("Kat B320")).GetAttribute("href"));
    }

    [Theory]
    [InlineData("arbiter")]
    [InlineData("-1")]
    [InlineData("1e9")]
    public async Task Head_to_head_rejects_bad_player_links(string xuid)
    {
        await SignInAsync();
        var cut = Render<HeadToHead>(p => p.Add(x => x.Xuid, xuid));
        cut.WaitForAssertion(() => Assert.Equal("That isn't a valid player link.", cut.Find("p.error").TextContent), Wait);
    }

    [Fact]
    public async Task Head_to_head_with_a_sometimes_teammate()
    {
        await SignInAsync();
        var cut = Render<HeadToHead>(p => p.Add(x => x.Xuid, Carter.Xuid));
        cut.WaitForAssertion(() => Assert.Contains("Carter A259", cut.Find(".vs-head").TextContent), Wait);
        var tiles = cut.FindAll(".tile");
        Assert.Contains("win rate together", tiles[0].TextContent);
        Assert.Contains("your record against them", tiles[1].TextContent);
        Assert.Contains("Shared matches", cut.Markup);
    }

    [Fact]
    public async Task Head_to_head_with_a_stranger()
    {
        await SignInAsync();
        var cut = Render<HeadToHead>(p => p.Add(x => x.Xuid, Spartans.Xuid(117)));
        cut.WaitForAssertion(() => Assert.Contains("You haven't shared a game with this player in your last 100 matches.", cut.Markup), Wait);
    }

    [Fact]
    public async Task Head_to_head_range_comes_from_the_address()
    {
        await SignInAsync();
        Services.GetRequiredService<NavigationManager>().NavigateTo($"matches/players/{Carter.Xuid}?range=10");
        var cut = Render<HeadToHead>(p => p.Add(x => x.Xuid, Carter.Xuid));
        cut.WaitForAssertion(() => Assert.Contains("in your last 10 matches", cut.Markup), Wait);
    }
}

public sealed class SettingsPageTests : ComponentTest
{
    [Fact]
    public async Task Shows_what_the_archive_holds_and_where()
    {
        await SignInAsync();
        await Session.Mine.GetRecentMatchesAsync(MatchHistoryType.Matchmaking, 5);
        var cut = Render<Settings>();
        Assert.Equal("Settings", cut.Find("h1").TextContent);
        Assert.Equal(H.Archive.DisplayPath, cut.Find("section[aria-labelledby=archive-h] code.path").TextContent);
        Assert.Contains($"{HaloWorld.MatchmadeCount}", cut.Find("section[aria-labelledby=archive-h] dl").TextContent);
    }

    [Fact]
    public async Task Loading_older_matches_reports_what_was_added()
    {
        await SignInAsync();
        await Session.Mine.GetRecentMatchesAsync(MatchHistoryType.Matchmaking, 5);
        var cut = Render<Settings>();
        Click(cut, "button", "Load older matches");
        cut.WaitForAssertion(() => Assert.Contains($"{H.World.Games.Count} are stored", cut.Find("#archive-status").TextContent), Wait);
        Assert.Equal(H.World.Games.Count, Session.ArchiveSummary().WithScoreboard);
    }

    [Fact]
    public async Task Loading_older_matches_shows_its_progress_in_the_match_archive_card()
    {
        await SignInAsync();
        await Session.Mine.GetRecentMatchesAsync(MatchHistoryType.Matchmaking, 5);
        H.Halo.Latency = TimeSpan.FromMilliseconds(20);   // slow enough to watch it go
        var cut = Render<Settings>();

        Click(cut, "button", "Load older matches");

        cut.WaitForAssertion(() => Assert.Matches(@"Loaded \d+ of \d+ scoreboards",
            cut.Find("section[aria-labelledby=archive-h] [role=status]").TextContent), Wait);
        Assert.Equal("", cut.Find("p[role=status]").TextContent.Trim());   // the page's own status line stays quiet
        cut.WaitForAssertion(() => Assert.Contains("are stored", cut.Find("#archive-status").TextContent), TimeSpan.FromSeconds(30));
        Assert.Contains($"{H.World.Games.Count:N0}", cut.Find("section[aria-labelledby=archive-h] dl").TextContent);
    }

    [Fact]
    public async Task Exports_hand_the_file_to_the_browser()
    {
        await SignInAsync();
        await Session.Mine.GetRecentMatchesAsync(MatchHistoryType.Matchmaking, 5);
        var cut = Render<Settings>();
        Click(cut, "button", "Export as CSV");
        var call = JSInterop.Invocations["ancillaDownload"].Single();
        Assert.Equal("ancilla-matches.csv", call.Arguments[0]);
        Assert.StartsWith("MatchId,", (string)call.Arguments[2]!);
        Click(cut, "button", "Export as JSON");
        Assert.Equal(2, JSInterop.Invocations["ancillaDownload"].Count);
    }

    [Fact]
    public async Task Exports_the_app_saves_itself_say_where()
    {
        await SignInAsync();
        var export = new SavedExport();
        Services.AddSingleton<UI.Services.IFileExport>(export);
        await Session.Mine.GetRecentMatchesAsync(MatchHistoryType.Matchmaking, 5);
        var cut = Render<Settings>();
        Click(cut, "button", "Export as JSON");
        cut.WaitForAssertion(() => Assert.EndsWith("matches to ~/Downloads/ancilla-matches.json.", cut.Find("#archive-status").TextContent), Wait);
        Assert.Equal("ancilla-matches.json", export.Saved);
        Assert.Empty(JSInterop.Invocations["ancillaDownload"]);

        export.Fail = true;
        Click(cut, "button", "Export as CSV");
        cut.WaitForAssertion(() => Assert.Equal("Couldn't save the file.", cut.Find("#archive-status").TextContent), Wait);
    }

    private sealed class SavedExport : UI.Services.IFileExport
    {
        public string? Saved { get; private set; }
        public bool Fail { get; set; }

        public Task<string?> SaveAsync(string fileName, string mime, string text)
        {
            if (Fail) throw new IOException("Disk full.");
            Saved = fileName;
            return Task.FromResult<string?>("~/Downloads/" + fileName);
        }
    }

    [Fact]
    public async Task Clearing_films_empties_the_cache()
    {
        await SignInAsync();
        var id = H.World.Games[0].Id;
        Directory.CreateDirectory(H.Films.MatchDir(id));
        File.WriteAllBytes(Path.Combine(H.Films.MatchDir(id), "chunk000-type1.zlib"), new byte[2048]);
        var cut = Render<Settings>();
        Assert.False(cut.Find("section[aria-labelledby=films-h] button").HasAttribute("disabled"));
        Click(cut, "section[aria-labelledby=films-h] button", "Clear films");
        Assert.Empty(H.Films.CachedMatches());
        Assert.Contains("Deleted 1 film.", cut.Find("p[role=status]").TextContent);
        Assert.True(cut.Find("section[aria-labelledby=films-h] button").HasAttribute("disabled"));
    }
}

public sealed class SettingsDataTests : ComponentTest
{
    [Fact]
    public async Task Lists_what_is_stored_without_the_home_folder()
    {
        await SignInAsync();
        await Session.Mine.GetRecentMatchesAsync(MatchHistoryType.Matchmaking, 5);
        var cut = Render<Settings>();
        var rows = cut.FindAll("table.stored tbody th").Select(th => th.ChildNodes[0].TextContent).ToList();
        Assert.Equal(["Match archive", "Theater films", "Log files", "Settings", "Sign-in", "Theme"], rows);
        Assert.Contains(H.Archive.DisplayPath, cut.FindAll("table.stored code.path").Select(c => c.TextContent));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (H.Root.StartsWith(home)) Assert.DoesNotContain(home, cut.Markup);
    }

    [Fact]
    public async Task The_film_limit_is_saved_and_the_default_forgets_it()
    {
        await SignInAsync();
        var cut = Render<Settings>();
        Assert.Equal("2048", cut.Find("#film-limit").GetAttribute("value"));
        Assert.Contains("2 GB (default)", cut.FindAll("#film-limit option").Select(o => o.TextContent));

        OnRenderer(cut, () => cut.Find("#film-limit").Change("512"));
        Assert.Equal(512, H.Settings.FilmCacheLimitMb);
        Assert.Equal(512L << 20, Session.FilmLimitBytes);
        Assert.Equal("Film cache limit set to 512 MB.", cut.Find("p[role=status]").TextContent);

        OnRenderer(cut, () => cut.Find("#film-limit").Change("2048"));
        Assert.Null(H.Settings.FilmCacheLimitMb);
    }

    [Fact]
    public async Task Export_everything_hands_one_file_to_the_browser()
    {
        await SignInAsync();
        var cut = Render<Settings>();
        Click(cut, "button", "Export everything");
        var call = JSInterop.Invocations["ancillaDownload"].Single();
        Assert.Equal("ancilla-export.json", call.Arguments[0]);
        Assert.Contains("\"progressSnapshots\"", (string)call.Arguments[2]!);
        Assert.Equal("Exported everything.", cut.Find("p[role=status]").TextContent);
    }

    [Fact]
    public async Task Delete_everything_asks_first_then_signs_out_with_nothing_left()
    {
        Theme.Saved = "halo";
        await SignInAsync();
        await Session.Mine.GetRecentMatchesAsync(MatchHistoryType.Matchmaking, 5);
        if (Session.Mine.BackgroundSync is { } sync) await sync;
        var cut = Render<Settings>();
        Assert.Empty(cut.FindAll("#delete-confirm"));

        Click(cut, "button", "Delete everything…");
        Assert.Equal("true", cut.FindAll("button").Single(b => b.TextContent == "Delete everything…").GetAttribute("aria-expanded"));
        Click(cut, "#delete-confirm button", "Cancel");
        Assert.Empty(cut.FindAll("#delete-confirm"));
        Assert.True(Session.IsSignedIn);
        Assert.True(Directory.Exists(H.Root));

        Click(cut, "button", "Delete everything…");
        Click(cut, "#delete-confirm button", "Yes, delete everything");
        cut.WaitForAssertion(() => Assert.False(Session.IsSignedIn), Wait);
        Assert.False(Directory.Exists(H.Root));
        Assert.Null(Theme.Saved);
        JSInterop.VerifyInvoke("haloTheme.forget");
        Assert.Equal("Everything Ancilla kept on this device has been deleted.", Session.Notice);
    }

    [Fact]
    public async Task The_theme_can_be_picked_here_too()
    {
        Theme.Saved = "basic";
        await SignInAsync();
        var cut = Render<Settings>();
        var group = cut.Find("section[aria-labelledby=theme-h] [role=radiogroup]");
        Assert.Equal("theme-h", group.GetAttribute("aria-labelledby"));
        OnRenderer(cut, () => cut.FindAll("section[aria-labelledby=theme-h] .theme-opt").Single(b => b.TextContent.Contains("XBOX")).Click());
        Assert.Equal("xbox", Theme.Saved);
        cut.WaitForAssertion(() => Assert.Equal("true",
            cut.FindAll("section[aria-labelledby=theme-h] .theme-opt").Single(b => b.TextContent.Contains("XBOX")).GetAttribute("aria-checked")), Wait);
        Assert.Equal("XBOX", cut.FindAll("table.stored tbody tr").Last().QuerySelectorAll("td").Last().TextContent);
    }

    [Fact]
    public async Task The_web_host_signs_out_without_a_sign_in_to_forget()
    {
        await SignInAsync();
        var cut = Render<Settings>();
        Assert.Empty(cut.FindAll("label.stay"));
        Click(cut, "section[aria-labelledby=signin-h] button", "Sign out");
        Assert.False(Session.IsSignedIn);
    }
}

public sealed class SettingsDesktopTests() : ComponentTest(new Harness { Waypoint = new FakeWaypointSignIn() })
{
    private FakeWaypointSignIn Waypoint => (FakeWaypointSignIn)H.Waypoint;

    [Fact]
    public async Task Stay_signed_in_can_be_turned_on_and_off()
    {
        await SignInAsync();
        var cut = Render<Settings>();
        Assert.Contains("Not kept", cut.Find("table.stored").TextContent);
        OnRenderer(cut, () => cut.Find("label.stay input").Change(true));
        Assert.True(Waypoint.StaySignedIn);
        Assert.Contains("Kept", cut.FindAll("table.stored tbody tr").Single(r => r.TextContent.StartsWith("Sign-in")).TextContent);
        OnRenderer(cut, () => cut.Find("label.stay input").Change(false));
        Assert.False(Waypoint.StaySignedIn);
        Assert.Equal("The kept sign-in has been removed.", cut.Find("p[role=status]").TextContent);
    }

    [Fact]
    public async Task Signing_out_forgets_the_sign_in()
    {
        await SignInAsync();
        var cut = Render<Settings>();
        Click(cut, "section[aria-labelledby=signin-h] button", "Sign out and forget this sign-in");
        Assert.False(Session.IsSignedIn);
        Assert.Equal(1, Waypoint.SignOuts);
    }
}

public sealed class StaticPageTests : ComponentTest
{
    [Fact]
    public void About_keeps_the_disclaimer_and_hides_the_home_folder()
    {
        SignedOut();
        var cut = Render<About>();
        Assert.Contains("Disclaimer", cut.FindAll("h2").Select(h => h.TextContent));
        Assert.Contains("unofficial", cut.Markup);
        Assert.Contains(H.Archive.DisplayPath, cut.FindAll("code.path").Select(c => c.TextContent));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (H.Archive.FilePath.StartsWith(home)) Assert.DoesNotContain(home, cut.Markup);
    }

    [Fact]
    public void Not_found_says_so()
    {
        var cut = Render<NotFound>();
        Assert.Equal("Not Found", cut.Find("h3").TextContent);
    }
}

public sealed class DiagnosticsPageTests : ComponentTest
{
    [Fact]
    public async Task Shows_service_health_and_copies_a_redacted_summary()
    {
        await SignInAsync();
        var cut = Render<Diagnostics>();
        Assert.Equal("Diagnostics", cut.Find("h1").TextContent);
        Assert.Contains("profile/users/me", cut.Markup);   // sign-in made a call
        Assert.Contains("at most 8 run at once", cut.Markup);

        var copy = JSInterop.SetupVoid(i => i.Identifier == "navigator.clipboard.writeText");
        copy.SetVoidResult();
        Click(cut, "button", "Copy diagnostics");
        copy.VerifyInvoke("navigator.clipboard.writeText");
        var text = (string)copy.Invocations.Single().Arguments[0]!;
        Assert.Contains("profile/users/me: 1 calls", text);
        Assert.DoesNotContain(Spartans.NobleSix.Xuid, text);
        Assert.DoesNotContain(Spartans.NobleSix.Gamertag, text);
        Assert.DoesNotContain(Spartans.Token, text);
        cut.WaitForAssertion(() => Assert.StartsWith("Copied", cut.Find("[role=status]").TextContent), Wait);
        Assert.Contains(cut.FindAll("a"), a => a.GetAttribute("href")!.Contains("template=bug.yml"));
    }

    [Fact]
    public async Task Copies_through_the_hosts_clipboard_not_the_web_view()
    {
        var clipboard = new FakeClipboard();
        Services.AddSingleton<UI.Services.IClipboardWriter>(clipboard);   // as the desktop app does
        await SignInAsync();
        var cut = Render<Diagnostics>();

        Click(cut, "button", "Copy diagnostics");

        cut.WaitForAssertion(() => Assert.StartsWith("Copied", cut.Find("[role=status]").TextContent), Wait);
        Assert.Contains("profile/users/me: 1 calls", clipboard.Text);
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier.Contains("clipboard"));
    }

    [Fact]
    public async Task Says_so_when_the_clipboard_refuses()
    {
        await SignInAsync();
        JSInterop.SetupVoid("navigator.clipboard.writeText", _ => true).SetException(new JSException("NotAllowedError"));
        var cut = Render<Diagnostics>();

        Click(cut, "button", "Copy diagnostics");

        cut.WaitForAssertion(() => Assert.Equal("Couldn't copy to the clipboard.", cut.Find("[role=status]").TextContent), Wait);
    }

    [Fact]
    public async Task Lists_recent_errors_and_copies_the_latest_with_their_stack_traces()
    {
        for (var i = 1; i <= 3; i++)
        {
            try { throw new InvalidOperationException($"Scoreboard {i} for xuid({Spartans.NobleSix.Xuid}) failed"); }
            catch (Exception ex) { H.Log.Error($"Unhandled exception number {i}", ex); }
        }
        var clipboard = new FakeClipboard();
        Services.AddSingleton<UI.Services.IClipboardWriter>(clipboard);
        await SignInAsync();
        var cut = Render<Diagnostics>();

        var listed = cut.FindAll(".errors summary").Select(s => s.TextContent).ToList();
        Assert.Equal(3, listed.Count);
        Assert.EndsWith("Unhandled exception number 3", listed[0]);
        Assert.Contains("Scoreboard 3 for xuid([xuid]) failed", cut.Find(".errors pre").TextContent);

        Click(cut, "button", "Copy diagnostics");
        cut.WaitForAssertion(() => Assert.NotNull(clipboard.Text), Wait);
        var text = clipboard.Text!;
        Assert.Contains("Unhandled exception number 3", text);
        Assert.Contains("Unhandled exception number 2", text);
        Assert.DoesNotContain("Unhandled exception number 1", text);
        Assert.Contains("and 1 earlier", text);
        Assert.Contains("System.InvalidOperationException: Scoreboard 3", text);
        Assert.Contains("at Ancilla.UI.Tests.Components.DiagnosticsPageTests", text);
        Assert.DoesNotContain(Spartans.NobleSix.Xuid, text);
    }

    [Fact]
    public async Task Says_when_there_are_no_errors_and_only_offers_the_folder_where_it_can_open()
    {
        await SignInAsync();
        var cut = Render<Diagnostics>();
        Assert.Contains("No errors in the log files", cut.Find("section[aria-labelledby=errors-h]").TextContent);
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent == "Open log folder");   // the web host's
    }

    [Fact]
    public async Task Opens_the_log_folder_in_the_desktop_app()
    {
        var folders = new FakeFolders();
        Services.AddSingleton<UI.Services.IFolderOpener>(folders);
        await SignInAsync();
        var cut = Render<Diagnostics>();

        Click(cut, "button", "Open log folder");
        Assert.Equal(H.Log.Folder, folders.Opened);

        folders.Works = false;
        Click(cut, "button", "Open log folder");
        cut.WaitForAssertion(() => Assert.Equal("Couldn't open the log folder.", cut.Find("[role=status]").TextContent), Wait);
    }

    private sealed class FakeFolders : UI.Services.IFolderOpener
    {
        public string? Opened { get; private set; }
        public bool Works { get; set; } = true;
        public bool IsAvailable => true;

        public Task<bool> OpenAsync(string folder)
        {
            Opened = folder;
            return Task.FromResult(Works);
        }
    }

    private sealed class FakeClipboard : UI.Services.IClipboardWriter
    {
        public string? Text { get; private set; }

        public Task SetTextAsync(string text)
        {
            Text = text;
            return Task.CompletedTask;
        }
    }
}
