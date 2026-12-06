using System.Text.Json;

namespace Corion.Shell;

/// <summary>Provider identity and browsing scope are checked before touching a source tab.</summary>
internal static class MusicPlaybackPolicy
{
    internal static string SourceUrl(string source, string customUrl) => source switch
    {
        "spotify" => "https://open.spotify.com/",
        "apple" => "https://music.apple.com/",
        "custom" => RequireCustomUrl(customUrl),
        _ => throw new ArgumentException("Choose Spotify, Apple Music or a custom music website.")
    };

    internal static string RequireCustomUrl(object? value)
    {
        if (value is not string supplied) throw new ArgumentException("The music website must be an HTTPS URL.");
        var address = supplied.Trim();
        if (address.Length == 0) return string.Empty;
        if (address.Length > 2048 || address.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) ||
            !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Host.Length == 0)
            throw new ArgumentException("Enter an HTTPS music website address without credentials.");
        return uri.AbsoluteUri;
    }

    internal static bool Matches(string? address, string source, string customUrl)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var actual) || actual.Scheme != Uri.UriSchemeHttps || actual.UserInfo.Length != 0) return false;
        string expected;
        try { expected = SourceUrl(source, customUrl); } catch (ArgumentException) { return false; }
        return Uri.TryCreate(expected, UriKind.Absolute, out var configured) &&
            string.Equals(actual.IdnHost, configured.IdnHost, StringComparison.OrdinalIgnoreCase) && actual.Port == configured.Port;
    }

    internal static string ProviderForAddress(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return "custom";
        return uri.IdnHost switch { "open.spotify.com" => "spotify", "music.apple.com" => "apple", "youtube.com" or "www.youtube.com" or "m.youtube.com" => "youtube", _ => "custom" };
    }

    internal static bool SameScope(bool sourcePrivate, string? sourceSession, bool currentPrivate, string? currentSession) =>
        sourcePrivate == currentPrivate && (!sourcePrivate || !string.IsNullOrEmpty(sourceSession) && sourceSession == currentSession);
}

internal enum MusicPlaybackAction { Toggle, Stop, Previous, Next, Repeat, Volume, ToggleMute }

internal sealed record MusicPlaybackState(string Title, string Artist, string Artwork, bool Paused,
    bool CanToggle, bool CanStop, bool CanPrevious, bool CanNext, bool CanRepeat, bool Repeating,
    bool CanVolume = false, double Volume = 1, bool Muted = false)
{
    internal static MusicPlaybackState Read(JsonElement json)
    {
        static string Text(JsonElement json, string key, int maximum) => json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ?
            (value.GetString() ?? string.Empty)[..Math.Min(value.GetString()?.Length ?? 0, maximum)] : string.Empty;
        static bool Flag(JsonElement json, string key) => json.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
        return new(Text(json, "title", 256), Text(json, "artist", 256), Text(json, "artwork", 4096), Flag(json, "paused"),
            Flag(json, "canToggle"), Flag(json, "canStop"), Flag(json, "canPrevious"), Flag(json, "canNext"), Flag(json, "canRepeat"), Flag(json, "repeating"),
            Flag(json, "canVolume"), json.TryGetProperty("volume", out var volume) && volume.ValueKind == JsonValueKind.Number && volume.TryGetDouble(out var level) && double.IsFinite(level) ? Math.Clamp(level, 0, 1) : 1, Flag(json, "muted"));
    }
}
