using Ancilla.Core;
using Ancilla.UI.Components.Pages;
using Bunit;

namespace Ancilla.UI.Tests.Components;

/// <summary>The Sessions and Goals pages: PvP games only, goals kept in the archive under you.</summary>
public sealed class SessionsAndGoalsTests : ComponentTest
{
    [Fact]
    public async Task Sessions_list_pvp_games_and_leave_firefight_out()
    {
        await SignInAsync();
        var cut = Render<Sessions>();
        var pvp = H.World.Matchmade().Count(g => !g.IsPve);
        var ff = H.World.Matchmade().Count(g => g.IsPve);
        cut.WaitForAssertion(() => Assert.Contains("sessions", cut.Find("section.list h2").TextContent), Wait);
        // The fake world plays one game every three hours, so each is a session of its own.
        Assert.Equal($"{pvp} sessions", cut.Find("section.list h2").TextContent);
        Assert.Equal(pvp, cut.FindAll("tbody tr").Count);
        Assert.Contains($"{ff} Firefight games left out.", cut.Markup);
    }

    [Fact]
    public async Task Selecting_a_session_shows_its_summary()
    {
        await SignInAsync();
        var cut = Render<Sessions>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("tbody tr")), Wait);
        Assert.Empty(cut.FindAll("#summary-title"));
        OnRenderer(cut, () => cut.FindAll("tbody tr button")[0].Click());
        cut.WaitForAssertion(() => Assert.StartsWith("Session from", cut.Find("#summary-title").TextContent), Wait);
        Assert.Contains("Best game", cut.Markup);
        Assert.Contains("Worst game", cut.Markup);
        Assert.NotEmpty(cut.FindAll("dl.extremes a[href^='matches/']"));
        OnRenderer(cut, () => cut.FindAll("tbody tr button")[0].Click());
        Assert.Empty(cut.FindAll("#summary-title"));
    }

    [Fact]
    public async Task Goals_start_empty_and_a_new_one_is_kept_and_charted()
    {
        await SignInAsync();
        var cut = Render<Goals>();
        Assert.Contains("No goals yet", cut.Markup);

        OnRenderer(cut, () =>
        {
            cut.Find("input[type=number]").Change("1.5");
            cut.Find("form").Submit();
        });
        cut.WaitForAssertion(() => Assert.Equal("K/D of 1.50 or more, per session", cut.Find("section.goal h2").TextContent), Wait);
        var goal = Assert.Single(Session.Goals());
        Assert.Equal((GoalMetric.KD, 1.5, GoalPeriod.Session), (goal.Metric, goal.Target, goal.Period));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("section.goal details.table-view")), Wait);   // the chart's table
        Assert.Contains("Show results", cut.Markup);

        // A goal is still there when the page is opened again.
        var again = Render<Goals>();
        again.WaitForAssertion(() => Assert.Single(again.FindAll("section.goal")), Wait);
    }

    [Fact]
    public async Task A_goal_can_be_removed()
    {
        await SignInAsync();
        Session.AddGoal(GoalMetric.WinRate, 55, GoalPeriod.Week);
        var cut = Render<Goals>();
        cut.WaitForAssertion(() => Assert.Equal("Win rate of 55% or more, per week", cut.Find("section.goal h2").TextContent), Wait);
        Click(cut, "section.goal button", "Remove");
        cut.WaitForAssertion(() => Assert.Contains("No goals yet", cut.Markup), Wait);
        Assert.Empty(Session.Goals());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-2")]
    public async Task A_target_of_zero_or_less_is_refused(string target)
    {
        await SignInAsync();
        var cut = Render<Goals>();
        OnRenderer(cut, () =>
        {
            cut.Find("input[type=number]").Change(target);
            cut.Find("form").Submit();
        });
        Assert.Equal("Enter a target above zero.", cut.Find("p.error").TextContent);
        Assert.Empty(Session.Goals());
    }

    [Fact]
    public async Task A_percentage_over_a_hundred_is_refused()
    {
        await SignInAsync();
        var cut = Render<Goals>();
        OnRenderer(cut, () =>
        {
            cut.Find("select").Change(nameof(GoalMetric.Accuracy));
            cut.Find("input[type=number]").Change("101");
            cut.Find("form").Submit();
        });
        Assert.Equal("A percentage can't be more than 100.", cut.Find("p.error").TextContent);
        Assert.Empty(Session.Goals());
    }
}
