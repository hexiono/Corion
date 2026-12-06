using System.IO;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Corion.Shell;

internal sealed record DownloadCandidate(string? InitiatingOrigin, string MimeType, string SuggestedName, string Profile, bool IsPrivate);
internal sealed record DownloadRule(string Id, bool Enabled, string Origin, string Extension, string MimeType, string Folder, string Template);
internal sealed record DownloadRoutingResult(string? Path, string Message);
/// <summary>Outcome of a rule test: the first matching rule (1-based position) and its planned file, or why the Save dialog would open.</summary>
internal sealed record DownloadRuleDryRun(int? RuleNumber, DownloadRule? Rule, string? Destination, string Message);
internal sealed class DownloadRuleStore
{
    private readonly object gate = new();
    private readonly BoundedProfileStore<DownloadRule> store = new("download-rules.json", 100, 1024 * 1024, Valid);
    private readonly ConcurrentDictionary<(int Browser, string Url), (string Origin, DateTime At)> origins = new();
    internal int Generation => store.Generation;
    internal DownloadRule[] List() => store.Read();
    internal void Replace(DownloadRule[] rules, int generation) { lock (gate) { if (rules.Select(r => r.Id).Distinct().Count() != rules.Length) throw new InvalidOperationException("Duplicate rule IDs."); store.Write(rules, generation); } }
    internal void ObserveInitiator(int browser, string url, string initiator)
    {
        if (url.Length > 8192 || SitePermissionStore.Origin(initiator) is not { } origin) return;
        if (origins.Count > 256) foreach (var key in origins.Keys) origins.TryRemove(key, out _);
        origins[(browser, url)] = (origin, DateTime.UtcNow);
    }
    internal string? TakeInitiator(int browser, string url, string original)
    {
        if (!origins.TryRemove((browser, url), out var item) && !origins.TryRemove((browser, original), out item)) return null;
        return DateTime.UtcNow - item.At < TimeSpan.FromSeconds(30) ? item.Origin : null;
    }
    private static bool Valid(DownloadRule r) => Guid.TryParseExact(r.Id, "N", out _) && SitePermissionStore.Origin(r.Origin) == r.Origin &&
        r.Extension.Length is > 1 and <= 20 && Regex.IsMatch(r.Extension, @"^\.[a-zA-Z0-9]+$") && r.MimeType.Length <= 100 &&
        Path.IsPathFullyQualified(r.Folder) && r.Folder.Length <= 240 && ValidTemplate(r.Template);
    internal static bool ValidTemplate(string template) => template.Length is > 0 and <= 160 &&
        Regex.Replace(template, @"\{(name|ext|date|profile)\}", "").IndexOfAny(['{', '}']) < 0 &&
        template.IndexOfAny(Path.GetInvalidFileNameChars().Where(c => c != '{' && c != '}').ToArray()) < 0;
    internal static string PreviewDestination(DownloadRule rule, DownloadCandidate candidate)
    {
        if (!Valid(rule)) throw new InvalidOperationException("Use an exact HTTPS/HTTP origin, an extension and only {name}, {ext}, {date}, {profile} tokens.");
        var name = Path.GetFileName(candidate.SuggestedName); var extension = Path.GetExtension(name);
        if (!string.Equals(extension, rule.Extension, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("The sample extension does not match this rule.");
        var stem = Path.GetFileNameWithoutExtension(name);
        var formatted = rule.Template.Replace("{name}", stem).Replace("{ext}", extension).Replace("{date}", DateTime.Now.ToString("yyyy-MM-dd")).Replace("{profile}", candidate.Profile);
        formatted = new string(formatted.Select(c => char.IsControl(c) || Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (formatted.Length > 140) formatted = formatted[..140].TrimEnd(' ', '.');
        if (!formatted.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) formatted += extension;
        var first = formatted.Split('.')[0];
        if (formatted.Length == 0 || Regex.IsMatch(first, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase)) formatted = "download-" + formatted;
        var folder = Path.GetFullPath(rule.Folder); var target = Path.GetFullPath(Path.Combine(folder, formatted));
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(target)!), Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase)) throw new IOException("The destination escaped its selected folder.");
        return target;
    }
    /// <summary>The single matching policy shared by real routing and the rule test: first enabled match in saved order.</summary>
    internal static DownloadRule? FirstMatch(IEnumerable<DownloadRule> rules, DownloadCandidate candidate) =>
        candidate.IsPrivate || candidate.InitiatingOrigin is null ? null :
        rules.FirstOrDefault(r => r.Enabled && r.Origin == candidate.InitiatingOrigin &&
            string.Equals(r.Extension, Path.GetExtension(candidate.SuggestedName), StringComparison.OrdinalIgnoreCase) &&
            (r.MimeType.Length == 0 || string.Equals(r.MimeType, candidate.MimeType, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Test a sample download against the ordered rules without routing it: names the first match and
    /// its planned file. It never creates folders, reserves files or downloads; it only checks whether
    /// the rule's folder exists. An unknown initiating website stays unknown.
    /// </summary>
    internal static DownloadRuleDryRun DryRun(IReadOnlyList<DownloadRule> rules, DownloadCandidate candidate)
    {
        if (candidate.IsPrivate) return new(null, null, null, "Private downloads always use the Save dialog.");
        if (candidate.InitiatingOrigin is null) return new(null, null, null, "Unknown initiating website: the Save dialog would open. Enter an exact origin such as https://school.example.");
        var rule = FirstMatch(rules, candidate);
        if (rule is null) return new(null, null, null, "No enabled rule matches this website, extension and type: the Save dialog would open.");
        var number = rules.ToList().IndexOf(rule) + 1;
        string destination;
        try { destination = PreviewDestination(rule, candidate); }
        catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException)
        { return new(number, rule, null, $"Rule {number} ({rule.Origin}) matches first but cannot route: {error.Message}"); }
        var folder = Directory.Exists(rule.Folder) ? "" : " Its folder is unavailable right now, so the Save dialog would open.";
        var type = rule.MimeType.Length == 0 ? "" : " Websites may report a different type, so a type match is not guaranteed.";
        return new(number, rule, destination, $"Rule {number} ({rule.Origin}) matches first: {destination}. An existing file is kept and a number is added instead.{folder}{type}");
    }

    internal DownloadRoutingResult Resolve(DownloadCandidate candidate)
    {
        if (candidate.IsPrivate || candidate.InitiatingOrigin is null) return new(null, "Choose location: private download or initiating origin unavailable.");
        try
        {
            var rule = FirstMatch(List(), candidate);
            if (rule is null) return new(null, "Choose location: no matching download rule.");
            var target = PreviewDestination(rule, candidate); if (!Directory.Exists(rule.Folder)) return new(null, "Choose location: rule folder is unavailable.");
            AssertFolder(rule.Folder);
            for (var i = 0; i < 1000; i++)
            {
                var path = i == 0 ? target : Path.Combine(rule.Folder, Path.GetFileNameWithoutExtension(target) + " (" + i + ")" + Path.GetExtension(target));
                try { using var reserved = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); return new(path, "Routed using download rule: " + rule.Origin + (i > 0 ? "; existing file kept, renamed to " + Path.GetFileName(path) : "")); }
                catch (IOException) when (File.Exists(path)) { }
            }
            return new(null, "Choose location: could not reserve a unique filename.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException)
        { return new(null, "Choose location: rule unavailable (" + error.Message + ")."); }
    }
    /// <summary>
    /// Where a download goes when no rule routes it: the Windows Downloads folder,
    /// with " (1)", " (2)"… added so an existing file is never overwritten.
    /// Returns null (open the Save dialog) only if that folder can't be used.
    /// </summary>
    internal static string? DefaultDestination(string? suggestedName)
    {
        try
        {
            var folder = DownloadsFolder();
            if (folder is null || !Directory.Exists(folder)) return null;
            var name = Path.GetFileName(suggestedName ?? string.Empty);
            foreach (var invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
            name = name.Trim().TrimEnd('.');
            if (name.Length == 0) name = "download";
            if (name.Length > 180) name = Path.GetFileNameWithoutExtension(name)[..Math.Max(1, 180 - Path.GetExtension(name).Length)] + Path.GetExtension(name);
            var stem = Path.GetFileNameWithoutExtension(name);
            var extension = Path.GetExtension(name);
            for (var i = 0; i < 1000; i++)
            {
                var path = Path.Combine(folder, i == 0 ? name : stem + " (" + i + ")" + extension);
                if (!File.Exists(path) && !Directory.Exists(path)) return path;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    private static string? DownloadsFolder()
    {
        var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (SHGetKnownFolderPath(downloads, 0, IntPtr.Zero, out var pointer) == 0)
        {
            try { return System.Runtime.InteropServices.Marshal.PtrToStringUni(pointer); }
            finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(pointer); }
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return profile.Length == 0 ? null : Path.Combine(profile, "Downloads");
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid id,
        uint flags, IntPtr token, out IntPtr path);

    internal static void ReleaseReservation(string? path)
    {
        if (path is null) return;
        try { if (File.Exists(path) && new FileInfo(path).Length == 0) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    internal static void AssertFolder(string folder)
    {
        for (var node = new DirectoryInfo(Path.GetFullPath(folder)); node is not null; node = node.Parent)
            if (node.Exists && (node.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Automatic routing does not follow linked folders. Use the Save dialog.");
    }
}
