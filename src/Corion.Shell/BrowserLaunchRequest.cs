namespace Corion.Shell;

internal enum BrowserLaunchAction { Activate, ActivateProfile, NewWindow, NewPrivateWindow, NewTab, Settings, OpenDestination, Notification, OpenUrl }
internal sealed record BrowserLaunchRequest(BrowserLaunchAction Action, string? DestinationId = null,
    string? ProfileId = null, bool IsValidProfile = true, string? NoticeAction = null, string? Url = null)
{
    public static BrowserLaunchRequest Parse(IEnumerable<string> arguments)
    {
        var values = arguments.ToArray();
        var switches = new Dictionary<string, string>(StringComparer.Ordinal);
        var invalid = false;
        foreach (var argument in values)
        {
            if (!argument.StartsWith("--corion-", StringComparison.Ordinal)) continue;
            var separator = argument.IndexOf('=');
            if (separator < 0 || !switches.TryAdd(argument[2..separator], argument[(separator + 1)..])) invalid = true;
        }
        // "Corion.exe https://example.com" or "Corion.exe C:\page.html".
        if (!switches.ContainsKey(ExternalLaunch.UrlSwitch) && ExternalLaunch.FromPositional(values) is { } positional)
            switches[ExternalLaunch.UrlSwitch] = positional;
        var request = Parse(switches);
        return invalid ? request with { Action = BrowserLaunchAction.Activate, DestinationId = null,
            IsValidProfile = !values.Any(argument => argument.StartsWith("--corion-profile", StringComparison.Ordinal)) } : request;
    }

    public static BrowserLaunchRequest Parse(IReadOnlyDictionary<string, string> switches)
    {
        string? profileId = null;
        if (switches.TryGetValue("corion-profile", out var profile) && profile != "default")
        {
            if (!Guid.TryParseExact(profile, "N", out var parsed) || parsed == Guid.Empty)
                return new(BrowserLaunchAction.Activate, IsValidProfile: false);
            profileId = parsed.ToString("N");
        }
        if (switches.TryGetValue("corion-notice", out var receipt) && Guid.TryParseExact(receipt, "N", out _) &&
            switches.TryGetValue("corion-notice-action", out var noticeAction) && noticeAction is "open" or "folder" or "watch" or "downloads")
            return new(BrowserLaunchAction.Notification, receipt, profileId, NoticeAction: noticeAction);
        if (!switches.ContainsKey("corion-task") && !switches.ContainsKey("corion-open") &&
            switches.TryGetValue(ExternalLaunch.UrlSwitch, out var external) && ExternalLaunch.Normalize(external) is { } url)
            return new(BrowserLaunchAction.OpenUrl, ProfileId: profileId, Url: url);
        if (switches.TryGetValue("corion-open", out var id) && Guid.TryParseExact(id, "N", out _) && !switches.ContainsKey("corion-task"))
            return new(BrowserLaunchAction.OpenDestination, id, profileId);
        var action = switches.TryGetValue("corion-task", out var task) && !switches.ContainsKey("corion-open") ? task switch
        {
            "new-window" => BrowserLaunchAction.NewWindow,
            "new-private-window" => BrowserLaunchAction.NewPrivateWindow,
            "new-tab" => BrowserLaunchAction.NewTab,
            "settings" => BrowserLaunchAction.Settings,
            "activate-profile" => BrowserLaunchAction.ActivateProfile,
            _ => BrowserLaunchAction.Activate
        } : BrowserLaunchAction.Activate;
        return new(action, ProfileId: profileId);
    }

    public static BrowserLaunchRequest ParseRelaunch(IReadOnlyDictionary<string, string> switches)
    {
        // A plain desktop/EXE launch starts another window. First startup still
        // uses Parse so its configured session-restore behavior is preserved.
        // Explicit tasks and invalid Corion arguments retain their own handling.
        var request = Parse(switches);
        return request.IsValidProfile && !switches.Keys.Any(key => key.StartsWith("corion-", StringComparison.Ordinal) && key != "corion-profile")
            ? request with { Action = BrowserLaunchAction.NewWindow } : request;
    }
}
