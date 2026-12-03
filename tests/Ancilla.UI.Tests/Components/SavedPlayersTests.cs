using Ancilla.UI.Components.Layout;
using Ancilla.UI.Components.Pages;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using static Ancilla.Testing.Spartans;

namespace Ancilla.UI.Tests.Components;

/// <summary>Favourites and recent searches: kept in the archive under you, and listed on Players.</summary>
public sealed class SavedPlayersTests : ComponentTest
{
    private NavigationManager Nav => Services.GetRequiredService<NavigationManager>();

    private static string[] Listed<T>(IRenderedComponent<T> cut, string heading) where T : IComponent =>
        [.. cut.FindAll($"section[aria-labelledby={heading}] .saved-list a").Select(a => a.TextContent)];

    private IRenderedComponent<MainLayout> RenderLayout() =>
        Render<MainLayout>(p => p.Add(x => x.Body, (RenderFragment)(b => b.AddMarkupContent(0, "<p id=\"body\">Spartans never die.</p>"))));

    [Fact]
    public async Task A_player_found_by_gamertag_is_a_recent_search()
    {
        await SignInAsync();
        var cut = Render<Players>();
        OnRenderer(cut, () =>
        {
            cut.Find(".gt-search input").Input("kelly 087");
            cut.Find(".gt-search").Submit();
        });
        cut.WaitForAssertion(() => Assert.Equal($"players/{Kelly.Xuid}", Nav.ToBaseRelativePath(Nav.Uri)), Wait);

        var recent = Assert.Single(Session.RecentSearches());
        Assert.Equal((Kelly.Xuid, Kelly.Gamertag), (recent.Xuid, recent.Gamertag));   // their gamertag, not what was typed
        var again = Render<Players>();
        again.WaitForAssertion(() => Assert.Equal([Kelly.Gamertag], Listed(again, "recent-h")), Wait);
        Assert.Equal($"players/{Kelly.Xuid}", again.Find("section[aria-labelledby=recent-h] a").GetAttribute("href"));
    }

    [Fact]
    public async Task Finding_yourself_isnt_kept()
    {
        await SignInAsync();
        Session.RememberSearch(Session.Me!);
        Session.SetFavourite(NobleSix.Xuid, NobleSix.Gamertag, true);
        Assert.Empty(Session.SavedPlayers());
        Assert.Throws<ArgumentException>(() => Session.SetFavourite("xuid(1)", "Guilty Spark", true));
    }

    [Fact]
    public async Task The_player_bar_makes_someone_a_favourite_and_stops_it()
    {
        await SignInAsync();
        Nav.NavigateTo($"players/{Kat.Xuid}/stats");
        var cut = RenderLayout();
        cut.WaitForAssertion(() => Assert.Equal("false", cut.Find(".player-bar .fav").GetAttribute("aria-pressed")), Wait);

        Click(cut, ".player-bar .fav", "Favourite");
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(".player-bar .fav").GetAttribute("aria-pressed")), Wait);
        Assert.Equal([Kat.Xuid], Session.Favourites().Select(p => p.Xuid));

        Click(cut, ".player-bar .fav", "Favourite");
        cut.WaitForAssertion(() => Assert.Equal("false", cut.Find(".player-bar .fav").GetAttribute("aria-pressed")), Wait);
        Assert.Empty(Session.SavedPlayers());
    }

    [Fact]
    public async Task A_favourite_still_shows_as_one_on_their_pages()
    {
        await SignInAsync();
        Session.SetFavourite(Kat.Xuid, Kat.Gamertag, true);
        Nav.NavigateTo($"players/{Kat.Xuid}");
        var cut = RenderLayout();
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(".player-bar .fav").GetAttribute("aria-pressed")), Wait);
    }

    [Fact]
    public async Task Players_lists_favourites_and_can_remove_one()
    {
        await SignInAsync();
        Session.SetFavourite(Kat.Xuid, Kat.Gamertag, true);
        Session.SetFavourite(Jorge.Xuid, Jorge.Gamertag, true);
        var cut = Render<Players>();
        Assert.Equal([Jorge.Gamertag, Kat.Gamertag], Listed(cut, "favourites-h"));
        Assert.Empty(cut.FindAll("section[aria-labelledby=recent-h]"));

        OnRenderer(cut, () => cut.Find($"button[aria-label='Remove {Kat.Gamertag} from favourites']").Click());
        cut.WaitForAssertion(() => Assert.Equal([Jorge.Gamertag], Listed(cut, "favourites-h")), Wait);
        Assert.Equal([Jorge.Xuid], Session.Favourites().Select(p => p.Xuid));
    }

    [Fact]
    public async Task Clearing_searches_keeps_favourites()
    {
        await SignInAsync();
        Session.RememberSearch(new(Kelly.Xuid, Kelly.Gamertag));
        Session.RememberSearch(new(Kat.Xuid, Kat.Gamertag));
        Session.SetFavourite(Kat.Xuid, Kat.Gamertag, true);
        var cut = Render<Players>();
        Assert.Equal([Kat.Gamertag, Kelly.Gamertag], Listed(cut, "recent-h"));   // newest first

        Click(cut, ".saved button", "Clear recent searches");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("section[aria-labelledby=recent-h]")), Wait);
        Assert.Equal([Kat.Gamertag], Listed(cut, "favourites-h"));
    }

    [Fact]
    public async Task No_favourites_says_how_to_add_one()
    {
        await SignInAsync();
        var cut = Render<Players>();
        Assert.Contains("select Favourite", cut.Find("section[aria-labelledby=favourites-h] p").TextContent);
    }

    [Fact]
    public async Task A_changed_gamertag_is_shown_and_kept()
    {
        await SignInAsync();
        Session.SetFavourite(Kat.Xuid, "Kat", true);   // what she was called when she was saved
        var cut = Render<Players>();
        cut.WaitForAssertion(() => Assert.Equal([Kat.Gamertag], Listed(cut, "favourites-h")), Wait);
        Assert.Equal(Kat.Gamertag, Assert.Single(Session.Favourites()).Gamertag);
    }

    [Fact]
    public async Task Compare_suggests_favourites_from_outside_your_games()
    {
        await SignInAsync();
        Session.SetFavourite(Kelly.Xuid, Kelly.Gamertag, true);   // Kelly isn't in any of your games
        var cut = Render<Compare>();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".add .chip"), b => b.TextContent == $"+ {Kelly.Gamertag}"), Wait);
    }

    [Fact]
    public async Task Another_owners_saved_players_stay_theirs()
    {
        await SignInAsync();
        Session.SetFavourite(Kat.Xuid, Kat.Gamertag, true);
        H.Archive.SetFavourite(Fred.Xuid, Linda.Xuid, Linda.Gamertag, true, DateTimeOffset.UtcNow);
        Assert.Equal([Kat.Xuid], Session.SavedPlayers().Select(p => p.Xuid));
    }
}
