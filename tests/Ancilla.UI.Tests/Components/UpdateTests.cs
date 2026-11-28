using Ancilla.Core;
using Ancilla.UI.Components.Layout;
using Ancilla.UI.Components.Pages;
using Ancilla.UI.Services;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Ancilla.UI.Tests.Components;

public sealed class UpdateTests : ComponentTest
{
    private IRenderedComponent<MainLayout> RenderLayout() =>
        Render<MainLayout>(p => p.Add(x => x.Body, (RenderFragment)(b => b.AddMarkupContent(0, "<p id=\"body\">Spartans never die.</p>"))));

    private async Task CheckedAsync(params string[] tags)
    {
        Installed.Version = AppVersion.ParseOrNull("1.1.0");
        foreach (var tag in tags) Releases.Add(tag, notes: $"## What's new\n\n- Noble Team's <b>medals</b> ({tag})");
        await Services.GetRequiredService<AppUpdates>().CheckAsync();
    }

    [Fact]
    public async Task The_banner_offers_a_newer_release_with_its_notes_and_a_link()
    {
        await SignInAsync();
        await CheckedAsync("v1.2.0", "v1.1.0");
        var cut = RenderLayout();

        var banner = cut.Find("aside.update");
        Assert.Contains("Ancilla 1.2.0 is available.", banner.TextContent);
        Assert.Contains("You have 1.1.0.", banner.TextContent);
        var link = cut.Find("aside.update a");
        Assert.Equal("https://github.com/stuartmccoll/ancilla/releases/tag/v1.2.0", link.GetAttribute("href"));
        Assert.Equal("_blank", link.GetAttribute("target"));
        Assert.Contains("noopener", link.GetAttribute("rel"));
        // Notes are shown as written, never as markup.
        var notes = cut.Find("aside.update .notes");
        Assert.Contains("<b>medals</b>", notes.TextContent);
        Assert.Empty(notes.QuerySelectorAll("b"));
    }

    [Fact]
    public async Task The_banner_shows_signed_out_too()
    {
        SignedOut();
        await CheckedAsync("v1.2.0");
        var cut = RenderLayout();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("section.signin")), Wait);
        Assert.NotNull(cut.Find("aside.update"));
    }

    [Fact]
    public async Task Not_now_hides_the_banner_and_it_stays_hidden()
    {
        await SignInAsync();
        await CheckedAsync("v1.2.0");
        var cut = RenderLayout();
        Click(cut, "aside.update button", "Not now");
        Assert.Empty(cut.FindAll("aside.update"));
        Assert.Equal("v1.2.0", H.Settings.SkippedRelease);
    }

    [Fact]
    public async Task No_banner_when_up_to_date_or_on_the_web_host()
    {
        await SignInAsync();
        var cut = RenderLayout();
        Assert.Empty(cut.FindAll("aside.update"));   // the web host: never checked
        Assert.Empty(Releases.Requests);

        await CheckedAsync("v1.1.0");
        cut.Render();
        Assert.Empty(cut.FindAll("aside.update"));
    }

    [Fact]
    public async Task The_banner_appears_when_a_check_finishes()
    {
        await SignInAsync();
        Installed.Version = AppVersion.ParseOrNull("1.1.0");
        Releases.Add("v1.2.0");
        var cut = RenderLayout();
        Assert.Empty(cut.FindAll("aside.update"));
        await Services.GetRequiredService<AppUpdates>().CheckAsync();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("aside.update")), Wait);
    }

    [Fact]
    public async Task The_web_host_has_no_updates_card()
    {
        await SignInAsync();
        var cut = Render<Settings>();
        Assert.Empty(cut.FindAll("section[aria-labelledby=updates-h]"));
    }

    [Fact]
    public async Task Settings_shows_the_version_and_checks_on_request()
    {
        await SignInAsync();
        Installed.Version = AppVersion.ParseOrNull("1.1.0");
        Releases.Add("v1.1.0");
        var cut = Render<Settings>();
        var card = () => cut.Find("section[aria-labelledby=updates-h]");
        Assert.Contains("1.1.0", card().QuerySelector("dl")!.TextContent);
        Assert.Contains("Not yet", card().QuerySelector("dl")!.TextContent);

        Click(cut, "section[aria-labelledby=updates-h] button", "Check now");
        cut.WaitForAssertion(() => Assert.Equal("You have the newest version.", card().QuerySelector("[role=status]")!.TextContent), Wait);

        Releases.Add("v1.2.0");
        Click(cut, "section[aria-labelledby=updates-h] button", "Check now");
        cut.WaitForAssertion(() => Assert.Equal("Ancilla 1.2.0 is available.", card().QuerySelector("[role=status]")!.TextContent), Wait);
        Assert.Contains("download from GitHub", card().QuerySelector("dl")!.TextContent);
    }

    [Fact]
    public async Task Settings_says_when_github_cannot_be_reached()
    {
        await SignInAsync();
        Installed.Version = AppVersion.ParseOrNull("1.1.0");
        Releases.Offline = true;
        var cut = Render<Settings>();
        Click(cut, "section[aria-labelledby=updates-h] button", "Check now");
        cut.WaitForAssertion(() => Assert.Equal("Couldn't reach GitHub. Try again later.",
            cut.Find("section[aria-labelledby=updates-h] [role=status]").TextContent), Wait);
    }

    [Fact]
    public async Task Checks_and_pre_releases_can_be_turned_on_and_off()
    {
        await SignInAsync();
        Installed.Version = AppVersion.ParseOrNull("1.1.0");
        var cut = Render<Settings>();
        var boxes = () => cut.FindAll("section[aria-labelledby=updates-h] input[type=checkbox]");
        Assert.True(boxes()[0].HasAttribute("checked"));
        Assert.False(boxes()[1].HasAttribute("checked"));

        OnRenderer(cut, () => boxes()[0].Change(false));
        Assert.False(H.Settings.CheckForUpdates);
        OnRenderer(cut, () => boxes()[1].Change(true));
        Assert.True(H.Settings.PreReleases);
        Assert.Equal("Pre-releases will be offered too.", cut.Find("section[aria-labelledby=updates-h] [role=status]").TextContent);

        // Both go in "Export everything", and "Delete everything" puts them back.
        Assert.Contains("\"checkForUpdates\": false", await H.Data.ExportAsync(Session, "default"));
        H.Settings.Erase();
        Assert.True(H.Settings.CheckForUpdates);
        Assert.False(H.Settings.PreReleases);
    }
}
