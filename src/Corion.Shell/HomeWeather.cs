using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace Corion.Shell;

/// <summary>
/// The weather painted on the start page. Off until the user turns it on and types a place; only that place name is sent,
/// to Open-Meteo (no account, no key). Asked at most every 30 minutes and only while a start page is open. Nothing is saved.
/// </summary>
internal static class HomeWeather
{
    internal sealed record Reading(string Kind, int Degrees, string Place, bool Fahrenheit);
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(8) }) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 200_000 };
    private static string place = "";
    private static DateTime asked;
    private static Task<Reading?>? running;
    internal static Reading? Latest { get; private set; }

    internal static Task<Reading?> ReadAsync(string wanted)
    {
        wanted = wanted.Trim();
        if (wanted.Length == 0) return Task.FromResult<Reading?>(null);
        if (wanted != place) { place = wanted; Latest = null; asked = default; }
        else if (DateTime.UtcNow - asked < TimeSpan.FromMinutes(Latest is null ? 3 : 30) && running is not null) return running;
        asked = DateTime.UtcNow;
        return running = FetchAsync(wanted);
    }

    private static async Task<Reading?> FetchAsync(string wanted)
    {
        try
        {
            using var found = JsonDocument.Parse(await Http.GetStringAsync("https://geocoding-api.open-meteo.com/v1/search?count=1&name=" + Uri.EscapeDataString(wanted)).ConfigureAwait(false));
            if (!found.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;
            var spot = results[0];
            var fahrenheit = !RegionInfo.CurrentRegion.IsMetric;
            string Number(string name) => spot.GetProperty(name).GetDouble().ToString("0.##", CultureInfo.InvariantCulture);
            using var now = JsonDocument.Parse(await Http.GetStringAsync("https://api.open-meteo.com/v1/forecast?latitude=" + Number("latitude") + "&longitude=" + Number("longitude") +
                "&current=temperature_2m,weather_code" + (fahrenheit ? "&temperature_unit=fahrenheit" : "")).ConfigureAwait(false));
            var current = now.RootElement.GetProperty("current");
            var reading = new Reading(Kind(current.GetProperty("weather_code").GetInt32()), (int)Math.Round(current.GetProperty("temperature_2m").GetDouble()),
                spot.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 and <= 60 } label ? label : wanted, fahrenheit);
            if (wanted == place) Latest = reading;
            return reading;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { System.Diagnostics.Trace.TraceWarning("Weather unavailable: {0}", error.GetType().Name); return null; }
    }

    /// <summary>WMO weather codes, as the five things the wall can show.</summary>
    internal static string Kind(int code) => code switch
    {
        0 or 1 => "clear", 2 or 3 => "cloud", 45 or 48 => "fog",
        >= 71 and <= 77 or 85 or 86 => "snow", >= 95 => "storm", >= 51 and <= 82 => "rain", _ => "cloud"
    };
}
