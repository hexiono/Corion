using System.Text.RegularExpressions;

namespace Corion.Shell;

/// <summary>
/// How much AI Hunting may do on a page (1 Dec 2026). Corion decides this, not the agent: every step the agent asks for
/// is checked here before anything happens. Each action is allow, ask or never.
/// </summary>
internal static class HuntingPermissions
{
    // "leave": open another website than the one it started on (3 Dec 2026: it may open sites and videos when told).
    internal static readonly string[] Actions = ["read", "scroll", "click", "open", "type", "submit", "risky", "leave"];
    // "trust" = No asking: everything allowed, nothing asked first (shown with a warning).
    internal static readonly string[] Levels = ["navigate", "assist", "delegate", "trust"];
    internal const string StartLevel = "navigate";

    internal static Dictionary<string, string> Preset(string level) => level switch
    {
        // Fills in forms, asks before sending them.
        "assist" => Make("allow", "allow", "allow", "allow", "allow", "ask", "ask", "allow"),
        // Works by itself, asks before anything that buys, sends, deletes or signs out.
        "delegate" => Make("allow", "allow", "allow", "allow", "allow", "allow", "ask", "allow"),
        // Asks nothing. Passwords, card numbers and codes stay off even here (they are refused, not asked).
        "trust" => Make("allow", "allow", "allow", "allow", "allow", "allow", "allow", "allow"),
        // Reads, scrolls and clicks, never types; asks before going to another site.
        _ => Make("allow", "allow", "allow", "allow", "never", "never", "never", "ask")
    };

    private static Dictionary<string, string> Make(params string[] values) => Actions.Zip(values).ToDictionary(pair => pair.First, pair => pair.Second);

    /// <summary>The level these choices match, or "custom".</summary>
    internal static string LevelOf(IReadOnlyDictionary<string, string> choices) =>
        Levels.FirstOrDefault(level => Preset(level).All(item => choices.GetValueOrDefault(item.Key) == item.Value)) ?? "custom";

    /// <summary>Unknown or damaged choices fall back to the careful ones. "risky" only runs without asking at the No asking level,
    /// where everything else is allowed too. Choices saved before "leave" existed get the value of the level they matched.</summary>
    internal static Dictionary<string, string> Clean(IReadOnlyDictionary<string, string>? choices)
    {
        var start = Preset(StartLevel);
        var older = choices is not null && !choices.ContainsKey("leave")
            ? Levels.FirstOrDefault(level => Preset(level).All(item => item.Key == "leave" || choices.GetValueOrDefault(item.Key) == item.Value)) : null;
        var clean = Actions.ToDictionary(action => action, action => choices?.GetValueOrDefault(action) is "allow" or "ask" or "never" ? choices[action]
            : action == "leave" && older is not null ? Preset(older)["leave"] : start[action]);
        if (clean["risky"] == "allow" && clean.Any(item => item.Value != "allow")) clean["risky"] = "ask";
        return clean;
    }

    private static readonly Regex Risky = new(@"\b(buy|pay|purchase|order now|place order|check ?out|subscribe|donate|bid|book now|transfer|withdraw|send|post|publish|tweet|reply|comment|share|delete|remove|discard|erase|reset|cancel|close account|deactivate|unsubscribe|sign ?out|log ?out|confirm|accept|agree|allow|authori[sz]e|grant|approve|install|download|upload|follow|block|report|kupi|plati|naruči|pošalji|objavi|izbriši|obriši|odjavi|potvrdi|prihvati|kaufen|bezahlen|bestellen|senden|löschen|abmelden|bestätigen|akzeptieren|comprar|pagar|enviar|publicar|eliminar|borrar|confirmar|aceptar)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(100));

    internal static bool LooksRisky(string label)
    {
        try { return Risky.IsMatch(label); }
        catch (RegexMatchTimeoutException) { return true; }
    }
}
