using Ancilla.Testing;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Ancilla.Web.E2E;

/// <summary>Things people do, end to end: sign in, move around, change theme, read a table.</summary>
[Collection(AppCollection.Name)]
public sealed class JourneyTests(AppFixture app)
{
    [Fact]
    public async Task Sign_out_then_sign_in_with_a_pasted_token()
    {
        var page = await app.NewPageAsync();
        await page.OpenAsync("");
        await page.Locator(".user-btn").ClickAsync();
        await Expect(page.Locator(".menu-note")).ToContainTextAsync("HALO_SPARTAN_TOKEN");
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();

        await Expect(page.Locator("main h1")).ToHaveTextAsync("Sign in");
        await Expect(page).ToHaveTitleAsync("Sign in · Ancilla");
        var submit = page.GetByRole(AriaRole.Button, new() { Name = "Sign in" });
        await Expect(submit).ToBeDisabledAsync();

        await page.GetByLabel("Spartan token").FillAsync("v4=343-guilty-spark");
        await submit.ClickAsync();
        await Expect(page.GetByRole(AriaRole.Alert)).ToHaveTextAsync("Halo Waypoint rejected the token. It has probably expired; grab a fresh one.");

        await page.GetByLabel("Spartan token").FillAsync(Spartans.Token);
        await submit.ClickAsync();
        await Expect(page.Locator(".user-btn .gt")).ToHaveTextAsync("Noble Six");
    }

    [Fact]
    public async Task From_the_match_list_to_a_scoreboard_to_another_players_pages()
    {
        var page = await app.NewPageAsync();
        await page.OpenAsync("");
        await page.Locator("nav.sections").GetByRole(AriaRole.Link, new() { Name = "Matches" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/matches$"));
        await Expect(page.Locator("a.match")).ToHaveCountAsync(HaloWorld.MatchmadeCount);

        await page.Locator("a.match").First.ClickAsync();
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Slayer");
        await Expect(page.Locator(".team-name")).ToHaveTextAsync(["Eagle", "Cobra"]);

        // A name on the scoreboard opens that player's overview, with their own tabs.
        await page.GetByRole(AriaRole.Link, new() { Name = "Kat B320" }).ClickAsync();
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Kat B320");
        await Expect(page.Locator(".player-name")).ToHaveTextAsync("Kat B320");
        await Expect(page).ToHaveTitleAsync("Kat B320 · Ancilla");
        var tabs = page.Locator(".player-bar nav.tabs");
        await Expect(tabs.Locator("a[aria-current=page]")).ToHaveTextAsync("Overview");

        await tabs.GetByRole(AriaRole.Link, new() { Name = "Service record" }).ClickAsync();
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Service record");
        await Expect(page).ToHaveTitleAsync("Kat B320 · Service record · Ancilla");

        await tabs.GetByRole(AriaRole.Link, new() { Name = "Head-to-head" }).ClickAsync();
        await Expect(page.Locator(".vs-head")).ToContainTextAsync("Kat B320");

        await tabs.GetByRole(AriaRole.Link, new() { Name = "History" }).ClickAsync();
        await Expect(page.Locator("main .page-head p")).ToHaveTextAsync("Kat B320's recent games. Select one for the full scoreboard.");

        // One of her matches is shown from her side, still under her tabs.
        await page.Locator("a.match").First.ClickAsync();
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Slayer");
        await Expect(page.Locator("tr.me")).ToContainTextAsync("Kat B320");
        await Expect(tabs.Locator("a[aria-current=page]")).ToHaveTextAsync("History");
        await page.Locator("p.back a").ClickAsync();

        // Back to you lands on the same page of yours.
        await page.GetByRole(AriaRole.Link, new() { Name = "Back to you" }).ClickAsync();
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/matches$"));
        await Expect(page.Locator("main .page-head p")).ToHaveTextAsync("Your recent games. Select one for the full scoreboard.");
        await Expect(page.Locator(".player-bar")).ToHaveCountAsync(0);

        await page.GoBackAsync();
        await Expect(page.Locator(".player-name")).ToHaveTextAsync("Kat B320");
    }

    [Fact]
    public async Task Make_a_favourite_find_it_on_players_then_remove_it()
    {
        var page = await app.NewPageAsync();
        await page.OpenAsync($"players/{Spartans.Kat.Xuid}");
        var favourite = page.Locator(".player-bar").GetByRole(AriaRole.Button, new() { Name = "Favourite" });
        await Expect(favourite).ToHaveAttributeAsync("aria-pressed", "false");
        await favourite.ClickAsync();
        await Expect(favourite).ToHaveAttributeAsync("aria-pressed", "true");

        await page.Locator("nav.sections").GetByRole(AriaRole.Link, new() { Name = "Matches" }).ClickAsync();
        await page.Locator("nav.tabs").GetByRole(AriaRole.Link, new() { Name = "Players" }).ClickAsync();
        var favourites = page.Locator("section[aria-labelledby=favourites-h]");
        await Expect(favourites.Locator(".saved-list a")).ToHaveTextAsync(["Kat B320"]);

        // The archive is shared by every test, so leave it as it was.
        await favourites.GetByRole(AriaRole.Button, new() { Name = "Remove Kat B320 from favourites" }).ClickAsync();
        await Expect(favourites.Locator(".saved-list a")).ToHaveCountAsync(0);
        await Expect(favourites).ToContainTextAsync("None yet.");
    }

    [Fact]
    public async Task From_a_head_to_head_to_a_comparison_then_add_and_remove_players()
    {
        var page = await app.NewPageAsync();
        await page.OpenAsync($"players/{Spartans.Carter.Xuid}/versus");
        await page.GetByRole(AriaRole.Link, new() { Name = "Compare your whole service records" }).ClickAsync();
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Compare players");
        var heads = page.Locator("thead .who span");
        await Expect(heads).ToHaveTextAsync(["You", "Carter A259"]);
        await Expect(page.Locator("nav.tabs a[aria-current=page]")).ToHaveTextAsync("Players");

        await page.GetByRole(AriaRole.Button, new() { Name = "Add Kat B320" }).ClickAsync();
        await Expect(heads).ToHaveTextAsync(["You", "Carter A259", "Kat B320"]);
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex($"players={Spartans.NobleSix.Xuid},{Spartans.Carter.Xuid},{Spartans.Kat.Xuid}$"));

        await page.GetByRole(AriaRole.Button, new() { Name = "Remove Carter A259 from the comparison" }).ClickAsync();
        await Expect(heads).ToHaveTextAsync(["You", "Kat B320"]);
        await Expect(page.Locator("td.best").First).ToBeVisibleAsync();

        await page.GoBackAsync();
        await Expect(heads).ToHaveTextAsync(["You", "Carter A259", "Kat B320"]);
    }

    [Fact]
    public async Task The_chosen_theme_survives_a_reload()
    {
        var page = await app.NewPageAsync();
        await page.OpenAsync("");
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "basic");
        await page.Locator(".user-btn").ClickAsync();
        await page.GetByRole(AriaRole.Radio, new() { Name = "Halo" }).ClickAsync();
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "halo");
        await Expect(page.GetByRole(AriaRole.Radio, new() { Name = "Halo" })).ToHaveAttributeAsync("aria-checked", "true");

        await page.ReloadAsync();
        await page.Locator("main h1").WaitForAsync();
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "halo");   // rendered by the server from the cookie
    }

    [Fact]
    public async Task A_theme_picked_in_settings_shows_in_the_menu_too()
    {
        var page = await app.NewPageAsync();
        await page.OpenAsync("settings");
        var settings = page.Locator("section[aria-labelledby=theme-h]");
        await settings.GetByRole(AriaRole.Radio, new() { Name = "XBOX" }).ClickAsync();
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "xbox");
        await page.Locator(".user-btn").ClickAsync();
        await Expect(page.Locator("#user-menu").GetByRole(AriaRole.Radio, new() { Name = "XBOX" })).ToHaveAttributeAsync("aria-checked", "true");
    }

    [Fact]
    public async Task A_forged_theme_cookie_falls_back_to_the_default()
    {
        var page = await app.NewPageAsync();
        await page.Context.AddCookiesAsync([new Cookie { Name = "theme", Value = "\"><script>alert(1)</script>", Url = app.BaseUri.ToString() }]);
        await page.OpenAsync("about");
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "basic");
    }

    [Fact]
    public async Task Charts_open_as_tables()
    {
        var page = await app.NewPageAsync();
        await page.OpenAsync("matches/trends");
        var details = page.Locator("details.table-view").First;
        await Expect(details.Locator("table")).ToBeHiddenAsync();
        await details.Locator("summary", new() { HasText = "Show as table" }).ClickAsync();
        await Expect(details.Locator("table")).ToBeVisibleAsync();
        Assert.True(await details.Locator("tbody tr").CountAsync() > 0);
    }

    [Fact]
    public async Task Stats_filters_change_the_figures()
    {
        var page = await app.NewPageAsync();
        await page.OpenAsync("stats");
        var matches = page.Locator(".tile", new() { Has = page.Locator(".label", new() { HasTextString = "Matches" }) }).Locator(".value").First;
        var pvp = app.Halo.World.Matchmade().Count(g => !g.IsPve);
        var ff = app.Halo.World.Matchmade().Count(g => g.IsPve);
        await Expect(matches).ToHaveTextAsync(pvp.ToString());
        await page.GetByRole(AriaRole.Button, new() { Name = "Firefight", Exact = true }).ClickAsync();
        await Expect(matches).ToHaveTextAsync(ff.ToString());
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Firefight", Exact = true })).ToHaveAttributeAsync("aria-pressed", "true");
    }

    [Fact]
    public async Task The_log_holds_no_private_data()
    {
        var page = await app.NewPageAsync();
        await page.OpenAsync("matches");
        await Expect(page.Locator("main h1")).ToContainTextAsync("Matches");
        await page.OpenAsync("diagnostics");
        await Expect(page.Locator("main h1")).ToHaveTextAsync("Diagnostics");
        await Expect(page.Locator("main")).ToContainTextAsync("halostats");

        var text = string.Concat(Directory.GetFiles(app.LogFolder).Select(File.ReadAllText));
        Assert.Contains("halostats", text);
        Assert.DoesNotContain(Spartans.Token["v4=".Length..], text);
        foreach (var s in Spartans.All)
        {
            Assert.DoesNotContain(s.Xuid, text);
            Assert.DoesNotContain(s.Gamertag, text);
        }
        Assert.DoesNotContain(app.LogFolder, text);
    }
}
