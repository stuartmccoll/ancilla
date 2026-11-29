using System.Globalization;

namespace Ancilla.Core;

/// <summary>
/// Format checks for IDs that end up inside Halo API URLs. Some come from the address bar
/// (match and player pages), so anything else could change which endpoint is called.
/// </summary>
public static class HaloIds
{
    /// <summary>A GUID, as used for match, playlist, asset and version IDs.</summary>
    public static bool IsGuid(string? id) => Guid.TryParseExact(id, "D", out _);

    /// <summary>An Xbox user ID: an unsigned 64-bit number in plain decimal digits.</summary>
    public static bool IsXuid(string? xuid) =>
        !string.IsNullOrEmpty(xuid) && ulong.TryParse(xuid, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    public static string RequireGuid(string? id, string name) =>
        IsGuid(id) ? id! : throw new ArgumentException($"Not a valid {name}.", name);

    public static string RequireXuid(string? xuid) =>
        IsXuid(xuid) ? xuid! : throw new ArgumentException("Not a valid player ID.", nameof(xuid));

    /// <summary>The longest gamertag: 12 characters, then a '#' and up to 4 digits when it has a suffix.</summary>
    public const int MaxGamertagLength = 17;

    /// <summary>
    /// Something that could be a gamertag: letters, digits and single spaces, optionally followed by
    /// a '#' and digits (the suffix newer gamertags have), with no space at either end. Typed by the
    /// user, so anything else (slashes, brackets, '?', '%') is refused before it reaches a URL.
    /// </summary>
    public static bool IsGamertag(string? gamertag)
    {
        if (string.IsNullOrEmpty(gamertag) || gamertag.Length > MaxGamertagLength) return false;
        var hash = gamertag.IndexOf('#');
        var name = hash < 0 ? gamertag : gamertag[..hash];
        var suffix = hash < 0 ? null : gamertag[(hash + 1)..];
        if (name.Length == 0 || name[0] == ' ' || name[^1] == ' ' || name.Contains("  ", StringComparison.Ordinal)) return false;
        if (!name.All(c => char.IsLetterOrDigit(c) || c == ' ')) return false;
        return suffix is null || (suffix.Length > 0 && suffix.All(char.IsAsciiDigit));
    }

    public static string RequireGamertag(string? gamertag) =>
        IsGamertag(gamertag) ? gamertag! : throw new ArgumentException("Not a valid gamertag.", nameof(gamertag));

    /// <summary>
    /// The classic form of a gamertag, which Halo's profile service looks players up by: a newer
    /// gamertag's suffix runs on without its '#' ("Name#1234" is "Name1234"). Others are unchanged.
    /// </summary>
    public static string ClassicGamertag(string gamertag) => RequireGamertag(gamertag).Replace("#", "", StringComparison.Ordinal);
}
