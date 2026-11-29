using Ancilla.Core;
using Ancilla.Testing;
using Ancilla.UI.Components.Pages;
using Ancilla.UI.Services;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using static Ancilla.Testing.Spartans;

namespace Ancilla.UI.Tests.Components;

public sealed class ComparePageTests : ComponentTest
{
    private NavigationManager Nav => Services.GetRequiredService<NavigationManager>();

    private IRenderedComponent<Compare> Open(params string[] xuids)
    {
        Nav.NavigateTo(PlayerComparison.Link(xuids));
        return Render<Compare>();
    }

    private static List<string> Headings(IRenderedComponent<Compare> cut) =>
        cut.FindAll("thead .who span").Select(s => s.TextContent).ToList();

    private static List<string> Row(IRenderedComponent<Compare> cut, string label) =>
        cut.FindAll("tbody tr").Single(r => r.QuerySelector("th")!.TextContent.StartsWith(label))
            .QuerySelectorAll("td").Select(td => td.TextContent).ToList();

    // Per match, PvP: what the Stats page's default filter shows.
    private double KillsPerMatch(string xuid)
    {
        var games = H.World.Matchmade().Where(g => g.Player(xuid) is not null && !g.IsPve).ToList();
        return (double)games.Sum(g => g.Player(xuid)!.Stats!.CoreStats.Kills) / games.Count;
    }

    [Fact]
    public async Task Shows_each_players_record_side_by_side()
    {
        await SignInAsync();
        var cut = Open(NobleSix.Xuid, Kat.Xuid, Fred.Xuid);
        cut.WaitForAssertion(() => Assert.Equal(["You", "Kat B320", "Fred 104"], Headings(cut)), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("—", Row(cut, "Kills")), Wait);
        // Kills per match, rounded to one place as shown.
        var shown = Row(cut, "Kills").Select(v => double.Parse(v.Replace(" (best)", ""), System.Globalization.CultureInfo.CurrentCulture)).ToList();
        string[] who = [NobleSix.Xuid, Kat.Xuid, Fred.Xuid];
        for (var i = 0; i < who.Length; i++) Assert.Equal(KillsPerMatch(who[i]), shown[i], 0.051);   // shown to one place

        // The best figure in a row is bold, and says so for screen readers.
        var best = cut.FindAll("td.best");
        Assert.NotEmpty(best);
        Assert.All(best, td => Assert.EndsWith(" (best)", td.TextContent));
        Assert.Empty(cut.FindAll("tbody tr").Single(r => r.QuerySelector("th")!.TextContent.StartsWith("Matches")).QuerySelectorAll("td.best"));

        Assert.Equal("", cut.FindAll("thead a.who")[0].GetAttribute("href"));   // you: your Home
        Assert.Equal($"players/{Kat.Xuid}", cut.FindAll("thead a.who")[1].GetAttribute("href"));
    }

    [Fact]
    public async Task Nothing_of_theirs_is_archived()
    {
        await SignInAsync();
        var cut = Open(NobleSix.Xuid, Kat.Xuid);
        cut.WaitForAssertion(() => Assert.DoesNotContain("—", Row(cut, "K/D")), Wait);
        cut.WaitForAssertion(() => Assert.DoesNotContain("Looking through your recent games…", cut.Markup), Wait);
        Assert.Equal(0, H.Archive.CountHistory(Kat.Xuid, MatchHistoryType.All));
        Assert.Equal(0, H.Archive.CountHistory(Kat.Xuid, MatchHistoryType.Matchmaking));
    }

    [Fact]
    public async Task With_nobody_in_the_link_it_starts_with_you()
    {
        await SignInAsync();
        Nav.NavigateTo("players/compare");
        var cut = Render<Compare>();
        cut.WaitForAssertion(() => Assert.Equal(["You"], Headings(cut)), Wait);
        Assert.Empty(cut.FindAll("button.remove"));   // the last player can't be removed
        Assert.Empty(cut.FindAll("td.best"));         // nobody to beat
    }

    [Fact]
    public async Task Players_from_your_games_can_be_added()
    {
        await SignInAsync();
        var cut = Open(NobleSix.Xuid);
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".add .chip"), b => b.TextContent == "+ Kat B320"), Wait);
        Assert.DoesNotContain(cut.FindAll(".add .chip"), b => b.TextContent == "+ You");   // already in
        Click(cut, ".add .chip", "+ Kat B320");
        Assert.Equal(PlayerComparison.Link([NobleSix.Xuid, Kat.Xuid]), Nav.ToBaseRelativePath(Nav.Uri));
    }

    [Fact]
    public async Task Anyone_can_be_removed_you_included()
    {
        await SignInAsync();
        var cut = Open(NobleSix.Xuid, Kat.Xuid);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("button.remove").Count), Wait);
        Assert.Equal("Remove You from the comparison", cut.FindAll("button.remove")[0].GetAttribute("aria-label"));
        OnRenderer(cut, () => cut.FindAll("button.remove")[0].Click());
        Assert.Equal(PlayerComparison.Link([Kat.Xuid]), Nav.ToBaseRelativePath(Nav.Uri));
    }

    [Fact]
    public async Task Four_is_the_most()
    {
        await SignInAsync();
        var cut = Open(NobleSix.Xuid, Kat.Xuid, Fred.Xuid, Emile.Xuid, Jun.Xuid);
        cut.WaitForAssertion(() => Assert.Equal(4, Headings(cut).Count), Wait);
        Assert.Contains("Some players in the link were left out", cut.Markup);
        Assert.Contains("Remove a player to add another.", cut.Markup);
        Assert.Empty(cut.FindAll(".add .chip"));
    }

    [Fact]
    public async Task Bad_ids_in_the_link_are_left_out()
    {
        await SignInAsync();
        Nav.NavigateTo($"players/compare?players=arbiter,{Kat.Xuid}");
        var cut = Render<Compare>();
        cut.WaitForAssertion(() => Assert.Equal(["Kat B320"], Headings(cut)), Wait);
        Assert.Contains("Some players in the link were left out", cut.Markup);
    }

    [Fact]
    public async Task One_missing_player_doesnt_stop_the_rest()
    {
        await SignInAsync();
        var cut = Open(NobleSix.Xuid, MissingInAction);
        cut.WaitForAssertion(() => Assert.StartsWith("Player: Halo Waypoint has no stats for this player.", cut.Find("p.error").TextContent), Wait);
        cut.WaitForAssertion(() => Assert.NotEqual("—", Row(cut, "K/D")[0]), Wait);   // yours still loads
        Assert.Equal("—", Row(cut, "K/D")[1]);
        Assert.DoesNotContain(MissingInAction, cut.Find("p.error").TextContent);   // no request URL
    }

    [Fact]
    public async Task The_filter_applies_to_everyone_and_is_shared_with_stats()
    {
        await SignInAsync();
        var cut = Open(NobleSix.Xuid, Kat.Xuid);
        cut.WaitForAssertion(() => Assert.DoesNotContain("—", Row(cut, "K/D")), Wait);
        Click(cut, ".filter-bar button", "Firefight");
        var ff = H.World.Matchmade().Count(g => g.IsPve);
        var katFf = H.World.Matchmade().Count(g => g.IsPve && g.Player(Kat.Xuid) is not null);
        cut.WaitForAssertion(() => Assert.Equal([ff.ToString(), katFf.ToString()], Row(cut, "Matches")), Wait);
        Assert.Equal(StatsScope.Firefight, Session.StatsFilter.Scope);
        Assert.True(Requests($"xuid({Kat.Xuid})/Matchmade/servicerecord?gameVariantCategory=") > 0);
    }

    // ---- Ways in --------------------------------------------------------------------------

    [Fact]
    public async Task Head_to_head_links_to_a_comparison_of_the_two_of_you()
    {
        await SignInAsync();
        var cut = Render<HeadToHead>(p => p.Add(x => x.Xuid, Carter.Xuid));
        cut.WaitForAssertion(() => Assert.Contains("Carter A259", cut.Find(".vs-head").TextContent), Wait);
        Assert.Contains($"href=\"{PlayerComparison.Link([NobleSix.Xuid, Carter.Xuid])}\"", cut.Markup);
    }

    [Fact]
    public async Task Their_service_record_links_to_a_comparison_with_you()
    {
        await SignInAsync();
        var them = Render<Stats>(p => p.Add(x => x.Xuid, Kat.Xuid));
        them.WaitForAssertion(() => Assert.Equal(PlayerComparison.Link([NobleSix.Xuid, Kat.Xuid]), them.Find("a.compare-link").GetAttribute("href")), Wait);
        var yours = Render<Stats>();
        yours.WaitForAssertion(() => Assert.Contains("Lifetime matchmade stats.", yours.Markup), Wait);
        Assert.Empty(yours.FindAll("a.compare-link"));
    }

    [Fact]
    public async Task Players_links_to_compare()
    {
        await SignInAsync();
        var cut = Render<Players>();
        Assert.Equal("players/compare", cut.Find("a.compare-link").GetAttribute("href"));
    }
}
