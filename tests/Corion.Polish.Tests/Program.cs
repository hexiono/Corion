using System.IO;
using System.Reflection;
using Corion.Shell;

// 4.10 polish checks: download-rule dry run (P37), download-notification coalescing (P40) and
// ten-second Undo for Watches and page notes (P25). No browser, notification or download is
// touched. Profile stores are redirected to a temporary folder before any store is created.
var profileRoot = Path.Combine(Path.GetTempPath(), "corion-polish-profile-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(profileRoot);
typeof(ProfilePaths).GetProperty(nameof(ProfilePaths.DataDirectory), BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, profileRoot);
if (!string.Equals(ProfilePaths.DataDirectory, profileRoot, StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Refusing to run: the profile data directory could not be redirected to a temporary folder.");
var failures = 0;
var total = 0;
void Check(bool condition, string name)
{
    total++;
    Console.WriteLine((condition ? "PASS " : "FAIL ") + name);
    if (!condition) failures++;
}

var root = Path.Combine(Path.GetTempPath(), "corion-polish-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var school = Path.Combine(root, "School");
    var other = Path.Combine(root, "Other");
    Directory.CreateDirectory(school);
    Directory.CreateDirectory(other);
    static string Id() => Guid.NewGuid().ToString("N");
    var disabled = new DownloadRule(Id(), false, "https://school.example", ".pdf", "", other, "{name}{ext}");
    var typed = new DownloadRule(Id(), true, "https://school.example", ".pdf", "application/pdf", other, "typed-{name}{ext}");
    var general = new DownloadRule(Id(), true, "https://school.example", ".pdf", "", school, "{name}-{profile}{ext}");
    var missing = new DownloadRule(Id(), true, "https://archive.example", ".zip", "", Path.Combine(root, "Gone"), "{name}{ext}");
    var rules = new[] { disabled, typed, general, missing };
    DownloadCandidate Sample(string? origin, string mime, string name, bool isPrivate = false) => new(origin, mime, name, "Main", isPrivate);

    var first = DownloadRuleStore.DryRun(rules, Sample("https://school.example", "", "homework.pdf"));
    Check(first.RuleNumber == 3 && first.Rule == general, "disabled and type-specific rules are skipped; the first general match wins by position");
    Check(first.Destination == Path.Combine(school, "homework-Main.pdf"), "dry run shows the exact folder and final filename template");
    Check(first.Message.Contains("Rule 3") && first.Message.Contains("number is added"), "dry run explains collisions are renamed, never overwritten");

    var byType = DownloadRuleStore.DryRun(rules, Sample("https://school.example", "application/pdf", "notes.pdf"));
    Check(byType.RuleNumber == 2 && byType.Destination == Path.Combine(other, "typed-notes.pdf"), "a matching reported type selects the earlier typed rule");
    Check(byType.Message.Contains("not guaranteed"), "a type match is not presented as guaranteed");

    var unknown = DownloadRuleStore.DryRun(rules, Sample(null, "", "homework.pdf"));
    Check(unknown.Rule is null && unknown.Message.StartsWith("Unknown initiating website"), "unknown provenance stays unknown and uses the Save dialog");
    var privateRun = DownloadRuleStore.DryRun(rules, Sample("https://school.example", "", "homework.pdf", isPrivate: true));
    Check(privateRun.Rule is null && privateRun.Message.Contains("Private"), "private downloads always use the Save dialog");
    var none = DownloadRuleStore.DryRun(rules, Sample("https://school.example", "", "slides.pptx"));
    Check(none.Rule is null && none.Message.StartsWith("No enabled rule"), "no match reports the Save dialog");

    var gone = DownloadRuleStore.DryRun(rules, Sample("https://archive.example", "", "backup.zip"));
    Check(gone.RuleNumber == 4 && gone.Message.Contains("unavailable") && !Directory.Exists(missing.Folder), "an unavailable folder is reported and never created");
    Check(!Directory.EnumerateFileSystemEntries(school).Any() && !Directory.EnumerateFileSystemEntries(other).Any(), "dry runs reserve no files");
    Check(DownloadRuleStore.FirstMatch(rules, Sample("https://school.example", "", "homework.PDF")) == general, "real routing and the dry run share one case-insensitive matching policy");

    // P40: notification coalescing with an explicit clock.
    var start = new DateTimeOffset(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);
    var coalescer = new DownloadNoticeCoalescer(TimeSpan.FromSeconds(5));
    var a = coalescer.Arrive(start);
    Check(a.ShowIndividually && a.FlushAfter is null, "the first completion keeps its own notice");
    var b = coalescer.Arrive(start.AddSeconds(1));
    Check(!b.ShowIndividually && b.FlushAfter == TimeSpan.FromSeconds(4), "the next completion in the window schedules one summary at the window end");
    var c = coalescer.Arrive(start.AddSeconds(2));
    var d = coalescer.Arrive(start.AddSeconds(4.9));
    Check(!c.ShowIndividually && c.FlushAfter is null && !d.ShowIndividually && d.FlushAfter is null, "further completions join the pending summary without new timers");
    Check(coalescer.Flush() == 3, "the summary counts every coalesced completion");
    Check(coalescer.Flush() == 0, "a flushed summary is not repeated");
    var e = coalescer.Arrive(start.AddSeconds(5));
    Check(e.ShowIndividually, "a completion after the window starts a new individual notice");
    Check(!coalescer.Arrive(start.AddSeconds(6)).ShowIndividually && coalescer.Flush() == 1, "a single coalesced completion still produces a summary");
    var quiet = new DownloadNoticeCoalescer(TimeSpan.FromSeconds(5));
    Check(quiet.Arrive(start).ShowIndividually && quiet.Flush() == 0, "an isolated download produces no summary");

    // Summary receipts only open Downloads; file receipts keep their validated actions.
    Check(NotificationReceiptStore.AcceptsAction("downloads", "downloads") && !NotificationReceiptStore.AcceptsAction("downloads", "open") &&
        !NotificationReceiptStore.AcceptsAction("downloads", "folder"), "a summary receipt cannot open or reveal a guessed file");
    Check(NotificationReceiptStore.AcceptsAction("download", "open") && NotificationReceiptStore.AcceptsAction("download", "folder") &&
        !NotificationReceiptStore.AcceptsAction("download", "downloads") && NotificationReceiptStore.AcceptsAction("watch", "watch") &&
        !NotificationReceiptStore.AcceptsAction("other", "open"), "existing file and Watch receipts keep their actions");
    var receipt = Guid.NewGuid().ToString("N");
    var launch = BrowserLaunchRequest.Parse(["--corion-notice=" + receipt, "--corion-notice-action=downloads"]);
    Check(launch.Action == BrowserLaunchAction.Notification && launch.NoticeAction == "downloads" && launch.DestinationId == receipt,
        "a cold-start summary activation reaches the notification handler");
    var bogus = BrowserLaunchRequest.Parse(["--corion-notice=" + receipt, "--corion-notice-action=delete"]);
    Check(bogus.Action != BrowserLaunchAction.Notification, "unknown notification actions are rejected");

    // Remembered fullscreen: the window-state file only ever opens windowed unless it clearly says fullscreen.
    var statePath = Path.Combine(profileRoot, "window-state.json");
    Check(!WindowStateStore.LoadFullscreen(statePath), "no saved window state opens windowed");
    WindowStateStore.SaveFullscreen(statePath, true);
    Check(WindowStateStore.LoadFullscreen(statePath) && File.ReadAllText(statePath).Contains("\"fullscreen\":true"), "a fullscreen exit is remembered");
    WindowStateStore.SaveFullscreen(statePath, false);
    Check(!WindowStateStore.LoadFullscreen(statePath), "leaving fullscreen is remembered too");
    WindowStateStore.SaveFullscreen(statePath, true);
    File.Delete(statePath);
    WindowStateStore.SaveFullscreen(statePath, true);
    Check(File.Exists(statePath) && WindowStateStore.LoadFullscreen(statePath), "a deleted file is rewritten even when the value is unchanged");
    foreach (var bad in new[] { "{", "[]", "null", "{\"fullscreen\":\"yes\"}", "{\"fullscreen\":1}", new string(' ', 5000) + "{\"fullscreen\":true}" })
    {
        File.WriteAllText(statePath, bad);
        if (WindowStateStore.LoadFullscreen(statePath)) { Check(false, "a malformed state file opens windowed: " + bad[..Math.Min(20, bad.Length)]); break; }
    }
    Check(true, "malformed, wrong-typed and oversized state files all open windowed");
    Check(Directory.GetFiles(profileRoot, "window-state.json.*.tmp").Length == 0, "no temporary files are left behind");

    // Review fix: optional page-script commands must not close the browser on CefSharp failures.
    Check(MainWindow.IsPageScriptFailure(new TaskCanceledException()) && MainWindow.IsPageScriptFailure(new Exception("Unable to execute javascript at this time")),
        "a CefSharp script timeout or missing V8 context is handled by Reader, Save article and Translate");
    Check(!MainWindow.IsPageScriptFailure(new NullReferenceException()) && !MainWindow.IsPageScriptFailure(new IndexOutOfRangeException()),
        "programming errors are not hidden by the page-script filter");

    // P25: Watch removal Undo.
    static SourceReference Source(string title) => new(Guid.NewGuid().ToString("N"), "https://en.wikipedia.org/wiki/" + title, title, DateTimeOffset.UtcNow);
    static WatchRecord Watch(string title) => new(Guid.NewGuid().ToString("N"), Source(title), new QuoteAnchor("Price 10", "", "", null),
        new WatchTarget("#price", "span", "", ""), "Price 10", 30, false);
    var watches = new CorionWatchStore();
    var (wa, wb, wc) = (Watch("Alpha"), Watch("Beta"), Watch("Gamma"));
    foreach (var w in new[] { wa, wb, wc }) watches.Save(w, watches.Generation, create: true);
    var undoWatch = watches.RemoveWithUndo(wb.Id);
    Check(undoWatch is { Position: 1 } && watches.List().Select(w => w.Id).SequenceEqual([wa.Id, wc.Id]), "removing a watch returns its record and position");
    watches.Restore(undoWatch!);
    Check(watches.List().Select(w => w.Id).SequenceEqual([wa.Id, wb.Id, wc.Id]) && watches.List()[1] == wb, "Undo restores the original ID, record and placement");
    Check(Throws(() => watches.Restore(undoWatch!), "already been restored"), "a second Undo is refused");
    Check(watches.RemoveWithUndo(Guid.NewGuid().ToString("N")) is null, "removing an unknown watch offers no Undo");
    var beforeClear = watches.RemoveWithUndo(wa.Id)!;
    watches.Clear();
    Check(Throws(() => watches.Restore(beforeClear), "cleared") && watches.List().Length == 0, "Clear browsing data invalidates a pending Watch Undo");
    var full = Enumerable.Range(0, CorionWatchStore.MaximumWatches).Select(i => Watch("Item" + i)).ToArray();
    foreach (var w in full) watches.Save(w, watches.Generation, create: true);
    var lastSlot = watches.RemoveWithUndo(full[3].Id)!;
    watches.Save(Watch("Replacement"), watches.Generation, create: true);
    Check(Throws(() => watches.Restore(lastSlot), "full"), "Undo is refused, not forced, when the Watch library is full");

    // P25: page note deletion Undo keeps the ID and the place in the library.
    var notes = new PageAnnotationStore();
    PageAnnotation SaveNote(string title)
    {
        var at = DateTimeOffset.UtcNow;
        var saved = notes.Save(new PageAnnotation(Guid.NewGuid().ToString("N"), Source(title) with { AccessedAt = at }, new QuoteAnchor("Quote " + title, "", "", null), "Note " + title, at),
            notes.ClearGeneration, static () => true);
        Thread.Sleep(5);
        return saved;
    }
    var (na, nb, nc) = (SaveNote("One"), SaveNote("Two"), SaveNote("Three"));
    var order = notes.List().Select(n => n.Id).ToArray();
    var generation = notes.ClearGeneration;
    notes.Delete(nb.Id, generation);
    Check(notes.List().All(n => n.Id != nb.Id), "page note deletion is immediate");
    notes.Restore(nb, generation);
    Check(notes.List().Select(n => n.Id).SequenceEqual(order) && notes.List().Single(n => n.Id == nb.Id) == nb, "Undo restores the exact note in its original place");
    Check(Throws(() => notes.Restore(nb, generation), "already been restored"), "a second note Undo is refused");
    notes.Delete(nc.Id, notes.ClearGeneration);
    var staleGeneration = notes.ClearGeneration;
    notes.Clear();
    Check(Throws(() => notes.Restore(nc, staleGeneration), "changed") && notes.List().Count == 0, "clearing page notes invalidates a pending note Undo");
    _ = na;
}
finally
{
    try { Directory.Delete(root, true); } catch (IOException) { }
    try { Directory.Delete(profileRoot, true); } catch (IOException) { }
}

static bool Throws(Action action, string fragment)
{
    try { action(); return false; }
    catch (Exception error) when (error is InvalidOperationException or OperationCanceledException or InvalidDataException) { return error.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase); }
}

Console.WriteLine(failures == 0 ? $"{total}/{total} polish checks passed." : $"{failures} of {total} polish checks failed.");
return failures == 0 ? 0 : 1;
