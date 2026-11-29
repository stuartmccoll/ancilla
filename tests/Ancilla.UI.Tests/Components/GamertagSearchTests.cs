using Ancilla.UI.Components.Pages;
using Ancilla.UI.Services;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using static Ancilla.Testing.Spartans;

namespace Ancilla.UI.Tests.Components;

public sealed class GamertagSearchTests : ComponentTest
{
    private NavigationManager Nav => Services.GetRequiredService<NavigationManager>();

    private static void Search<T>(IRenderedComponent<T> cut, string gamertag) where T : IComponent =>
        OnRenderer(cut, () =>
        {
            cut.Find(".gt-search input").Input(gamertag);
            cut.Find(".gt-search").Submit();
        });

    private static string Result<T>(IRenderedComponent<T> cut) where T : IComponent =>
        cut.Find(".gt-search [role=status]").TextContent;

    [Fact]
    public async Task Players_finds_anyone_by_gamertag()
    {
        await SignInAsync();
        var cut = Render<Players>();
        Search(cut, " kelly 087 ");   // Kelly isn't in any of your games
        cut.WaitForAssertion(() => Assert.Equal($"players/{Kelly.Xuid}", Nav.ToBaseRelativePath(Nav.Uri)), Wait);
        Assert.Equal(1, Requests("/users/gt("));
    }

    [Fact]
    public async Task Your_own_gamertag_takes_you_to_your_pages()
    {
        await SignInAsync();
        Nav.NavigateTo("players");
        var cut = Render<Players>();
        Search(cut, "Noble Six");
        cut.WaitForAssertion(() => Assert.Equal("", Nav.ToBaseRelativePath(Nav.Uri)), Wait);
    }

    [Fact]
    public async Task Nobody_with_the_gamertag_says_so()
    {
        await SignInAsync();
        Nav.NavigateTo("players");
        var cut = Render<Players>();
        Search(cut, "Prophet of Truth");
        cut.WaitForAssertion(() => Assert.Equal("Nobody has the gamertag \"Prophet of Truth\". If it ends in a # and digits, include those too.", Result(cut)), Wait);
        Assert.Equal("players", Nav.ToBaseRelativePath(Nav.Uri));

        Search(cut, "Prophet#3");   // a suffix was given, so there's nothing to add
        cut.WaitForAssertion(() => Assert.Equal("Nobody has the gamertag \"Prophet#3\".", Result(cut)), Wait);
    }

    [Fact]
    public async Task A_newer_gamertag_is_found_by_its_classic_form()
    {
        await SignInAsync();
        var cut = Render<Players>();
        Search(cut, "Kat B#320");   // sent as "Kat B320", the classic gamertag
        cut.WaitForAssertion(() => Assert.Equal($"players/{Kat.Xuid}", Nav.ToBaseRelativePath(Nav.Uri)), Wait);
    }

    [Fact]
    public async Task Something_that_cant_be_a_gamertag_isnt_sent()
    {
        await SignInAsync();
        var cut = Render<Players>();
        Search(cut, "Six)/../me");
        Assert.StartsWith("Gamertags have only letters, numbers and spaces", Result(cut));
        Assert.Equal(0, Requests("/users/gt("));
    }

    [Fact]
    public async Task A_failed_search_says_so_without_the_request()
    {
        await SignInAsync();
        H.Halo.Fail("/users/gt(");
        var cut = Render<Players>();
        Search(cut, "Linda 058");
        cut.WaitForAssertion(() => Assert.Equal("The search didn't work. Try again in a moment.", Result(cut)), Wait);
        Assert.DoesNotContain("halowaypoint", cut.Markup);
    }

    [Fact]
    public async Task Compare_adds_anyone_by_gamertag()
    {
        await SignInAsync();
        Nav.NavigateTo(PlayerComparison.Link([NobleSix.Xuid]));
        var cut = Render<Compare>();
        Search(cut, "Fred 104");
        cut.WaitForAssertion(() => Assert.Equal(PlayerComparison.Link([NobleSix.Xuid, Fred.Xuid]), Nav.ToBaseRelativePath(Nav.Uri)), Wait);
    }

    [Fact]
    public async Task Compare_has_no_search_when_full()
    {
        await SignInAsync();
        Nav.NavigateTo(PlayerComparison.Link([NobleSix.Xuid, Kat.Xuid, Fred.Xuid, Emile.Xuid]));
        var cut = Render<Compare>();
        cut.WaitForAssertion(() => Assert.Contains("Remove a player to add another.", cut.Markup), Wait);
        Assert.Empty(cut.FindAll(".gt-search"));
    }
}
