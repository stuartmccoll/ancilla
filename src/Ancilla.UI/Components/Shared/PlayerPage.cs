using System.Net;
using System.Text.RegularExpressions;
using Ancilla.Core;
using Ancilla.UI.Services;
using Microsoft.AspNetCore.Components;

namespace Ancilla.UI.Components.Shared;

/// <summary>
/// A page that shows one player's data: yours at its own route (<c>/stats</c>), anyone's at
/// <c>/players/{xuid}/…</c>. It checks the XUID, sends your own back to your own page, and calls
/// <see cref="LoadPlayerAsync"/> whenever the player changes (Blazor reuses the page when only the
/// route's XUID does), or <see cref="LoadKey"/> does.
/// </summary>
public abstract partial class PlayerPage : ComponentBase
{
    [Inject] protected HaloSession Session { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;

    /// <summary>The route's XUID; null at your own routes.</summary>
    [Parameter] public string? Xuid { get; set; }

    /// <summary>Whose data the page shows. Null while the route's XUID is malformed (see <see cref="BadLink"/>).</summary>
    protected PlayerData? Player { get; private set; }

    /// <summary>Another player's page rather than yours.</summary>
    protected bool IsOther => Player is { IsMine: false };

    /// <summary>A message for a route XUID that isn't one; the page shows only this.</summary>
    protected string? BadLink { get; private set; }

    /// <summary>The other player's profile, once it's in; null for you, or when it can't be got.</summary>
    protected UserProfile? Profile { get; private set; }

    /// <summary>The other player's gamertag, or a stand-in until it's in.</summary>
    protected string Name => Profile?.Gamertag ?? "This player";

    /// <summary>"your" or "their", for copy that works for anyone.</summary>
    protected string Your => IsOther ? "their" : "your";
    /// <summary>"you" or "they".</summary>
    protected string You => IsOther ? "they" : "you";
    /// <summary>"Your" or "Kat B320's", to start a sentence.</summary>
    protected string Whose => IsOther ? $"{Name}'s" : "Your";

    /// <summary>The start of a page title: "Kat B320 · " for someone else, nothing for you.</summary>
    protected string TitlePrefix => IsOther ? $"{Name} · " : "";

    /// <summary>A link to another page of this player's: <c>stats/medals</c> for you, <c>players/{xuid}/stats/medals</c> for them.</summary>
    protected string Link(string page) => IsOther ? $"players/{Player!.Xuid}/{page}" : page;

    protected sealed override async Task OnParametersSetAsync()
    {
        if (Xuid is not null && !HaloIds.IsXuid(Xuid))
        {
            Player = null;
            Profile = null;
            _loadedKey = null;
            BadLink = "That isn't a valid player link.";
            return;
        }
        BadLink = null;
        if (Xuid is not null && Xuid == Session.Xuid)
        {
            Nav.NavigateTo(OwnPath(Nav.ToBaseRelativePath(Nav.Uri)), replace: true);
            return;
        }
        var player = Xuid is null ? Session.Mine : Session.Player(Xuid);
        var key = LoadKey;
        if (player == Player && key == _loadedKey) return;   // only the query string changed
        var newPlayer = player != Player;
        Player = player;
        _loadedKey = key;
        if (newPlayer) Profile = null;
        var load = LoadPlayerAsync();
        if (IsOther && newPlayer)
        {
            var xuid = player.Xuid;
            var users = await Session.GetUsersAsync([xuid]);
            if (Player?.Xuid == xuid) Profile = users.GetValueOrDefault(xuid);
            StateHasChanged();
        }
        await load;
    }

    /// <summary>Loads <see cref="Player"/>'s data. Called again when the page moves to another player, or <see cref="LoadKey"/> changes.</summary>
    protected abstract Task LoadPlayerAsync();

    /// <summary>What else the page shows, such as a match ID: a change loads the page again, as a new player does.</summary>
    protected virtual string? LoadKey => null;
    private string? _loadedKey;

    /// <summary>
    /// An error for the page. A 404 for someone else says the service has nothing for them, rather
    /// than showing the URL (which has their XUID in it).
    /// </summary>
    protected string Explain(Exception ex) => Explain(ex, IsOther);

    /// <summary><see cref="Explain(Exception)"/> for any page: <paramref name="other"/> is whether the request was about someone else.</summary>
    public static string Explain(Exception ex, bool other) =>
        other && ex is HttpRequestException { StatusCode: HttpStatusCode.NotFound }
            ? "Halo Waypoint has no stats for this player. The link may be wrong, or they may never have played matchmaking."
            : other && ex is HttpRequestException { StatusCode: not HttpStatusCode.Unauthorized }
                ? "Halo Waypoint didn't return this player's stats. Try again in a moment."
                : SignIn.Explain(ex);

    /// <summary>
    /// Your own page for a <c>players/{xuid}/…</c> path: <c>players/1/stats/medals</c> → <c>stats/medals</c>.
    /// Used to send your own XUID's pages to yours, and for "Back to you".
    /// </summary>
    public static string OwnPath(string relative)
    {
        var m = OwnPathPattern().Match(relative);
        if (!m.Success) return relative;
        var rest = m.Groups["rest"].Value.Trim('/').ToLowerInvariant();
        return rest switch
        {
            "" => "",   // their overview: your Home
            "versus" => "matches/players",   // head-to-head with yourself: your list of players instead
            _ => rest,
        } + m.Groups["query"].Value;
    }

    [GeneratedRegex(@"^players/\d+(?<rest>/[^?#]*)?(?<query>[?#].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex OwnPathPattern();
}
