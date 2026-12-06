namespace Corion.Shell;

/// <summary>
/// "New" beside what this version added (1 Dec 2026). A tag goes for good the first time its section is opened, and only
/// a later version that lists new things shows tags again. Kept in settings.json as "5.0/look".
/// </summary>
internal static class NewTags
{
    /// <summary>What 5.0 added: Settings sections, and the update log.</summary>
    internal static readonly string[] Ids = ["look", "hunting", "log"];
    private static string Key(string id) => ReleaseInfo.Number + "/" + id;
    internal static bool IsNew(SettingsStore settings, string id) => Ids.Contains(id) && !settings.Current.SeenNew.Contains(Key(id));
    internal static string[] Unseen(SettingsStore settings) => Ids.Where(id => IsNew(settings, id)).ToArray();

    internal static void MarkSeen(SettingsStore settings, string id)
    {
        if (!IsNew(settings, id)) return;
        try { settings.Update("seenNew", Key(id)); }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or ArgumentException)
        { CrashLog.Write("New tag could not be saved", error); }
    }
}
