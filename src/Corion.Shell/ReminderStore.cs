using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corion.Shell;

internal sealed record ReminderItem(string Id, string Title, string Notes, DateTimeOffset? DueUtc,
    DateTimeOffset? SnoozedUntilUtc, bool Completed, DateTimeOffset? AlertedDueUtc, DateTimeOffset ModifiedUtc)
{
    internal DateTimeOffset? EffectiveDueUtc => SnoozedUntilUtc ?? DueUtc;
    internal string Summary => (Completed ? "Completed" : EffectiveDueUtc is { } due ?
        due.ToLocalTime().ToString("ddd, dd MMM yyyy · HH:mm") + (SnoozedUntilUtc is null ? "" : " · snoozed") : "To do · no due date");
}

/// <summary>One atomic, bounded library per selected profile. Unreadable data is never overwritten.</summary>
internal sealed class ReminderStore
{
    internal const int MaximumItems = 500;
    private const int MaximumBytes = 2 * 1024 * 1024;
    private readonly object gate = new();
    private readonly string path = ProfilePaths.FilePath("reminders.json");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private sealed record Document([property: JsonRequired] int SchemaVersion, [property: JsonRequired] ReminderItem[] Items);
    private ReminderItem[] items = [];
    private bool loaded;
    private Exception? failure;
    internal event Action? Changed;
    internal IReadOnlyList<ReminderItem> List() { lock (gate) { Load(); return items.ToArray(); } }
    internal ReminderItem Save(string? id, string title, string notes, DateTimeOffset? due, DateTimeOffset now, DateTimeOffset? expectedModified = null)
    {
        ReminderItem saved;
        lock (gate)
        {
            Load(); var current = id is null ? null : Find(id);
            if (expectedModified is { } expected && current?.ModifiedUtc != expected) throw new InvalidOperationException("This reminder changed in another window. Select it again before saving.");
            saved = new ReminderItem(current?.Id ?? Guid.NewGuid().ToString("N"), CleanTitle(title), CleanNotes(notes), due?.ToUniversalTime(),
                current?.DueUtc == due?.ToUniversalTime() ? current?.SnoozedUntilUtc : null, current?.Completed ?? false,
                current?.DueUtc == due?.ToUniversalTime() ? current?.AlertedDueUtc : null, now.ToUniversalTime());
            Commit(current is null ? items.Append(saved).ToArray() : items.Select(item => item.Id == id ? saved : item).ToArray());
        }
        Notify(); return saved;
    }
    internal void Delete(string id) { lock (gate) { Load(); Find(id); Commit(items.Where(item => item.Id != id).ToArray()); } Notify(); }
    internal void SetCompleted(string id, bool completed)
    {
        lock (gate) { Load(); Find(id); Commit(items.Select(item => item.Id == id ? item with { Completed = completed, AlertedDueUtc = completed ? item.AlertedDueUtc : null, ModifiedUtc = DateTimeOffset.UtcNow } : item).ToArray()); } Notify();
    }
    internal void Snooze(string id, DateTimeOffset until)
    {
        lock (gate)
        {
            Load(); var current = Find(id); if (current.Completed || current.DueUtc is null) throw new InvalidOperationException("Only an unfinished reminder with a due date can be snoozed.");
            Commit(items.Select(item => item.Id == id ? item with { SnoozedUntilUtc = until.ToUniversalTime(), AlertedDueUtc = null, ModifiedUtc = DateTimeOffset.UtcNow } : item).ToArray());
        }
        Notify();
    }
    internal IReadOnlyList<ReminderItem> ClaimDue(DateTimeOffset now)
    {
        ReminderItem[] due;
        lock (gate)
        {
            Load(); due = items.Where(item => !item.Completed && item.EffectiveDueUtc is { } at && at <= now && item.AlertedDueUtc != at).ToArray();
            if (due.Length == 0) return due;
            var ids = due.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            Commit(items.Select(item => ids.Contains(item.Id) ? item with { AlertedDueUtc = item.EffectiveDueUtc } : item).ToArray());
        }
        Notify(); return due;
    }
    private ReminderItem Find(string id) => items.SingleOrDefault(item => item.Id == id) ?? throw new InvalidOperationException("This reminder was deleted. Refresh the list.");
    private void Load()
    {
        if (failure is not null) throw new InvalidDataException("Reminders could not be read. The original file is preserved. " + failure.Message, failure);
        if (loaded) return;
        try
        {
            ProfilePaths.AssertNoLinks(path);
            if (File.Exists(path))
            {
                using var input = File.OpenRead(path); if (input.Length > MaximumBytes) throw new InvalidDataException("The reminders file exceeds 2 MiB.");
                var document = JsonSerializer.Deserialize<Document>(input, Json);
                if (document is null || document.SchemaVersion != 1 || document.Items is null) throw new InvalidDataException("Invalid reminders schema.");
                Validate(document.Items); items = document.Items;
            }
            loaded = true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        { failure = error; throw new InvalidDataException("Reminders could not be read. The original file is preserved. " + error.Message, error); }
    }
    private static string CleanTitle(string value)
    {
        var clean = (value ?? "").Trim(); if (clean.Length is 0 or > 160 || clean.Any(char.IsControl)) throw new ArgumentException("Enter a title of 1–160 characters without control characters."); return clean;
    }
    private static string CleanNotes(string value)
    {
        var clean = (value ?? "").Trim(); if (clean.Length > 4000 || clean.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) throw new ArgumentException("Notes can contain up to 4,000 characters."); return clean;
    }
    private static bool ValidDate(DateTimeOffset? value) => value is null || value.Value.Year is >= 2000 and <= 2199;
    private static void Validate(ReminderItem[] next)
    {
        if (next.Length > MaximumItems) throw new InvalidDataException("You can save up to 500 reminders. Remove finished items to make room.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in next)
            if (item is null || !Guid.TryParseExact(item.Id, "N", out var id) || id == Guid.Empty || item.Id!=id.ToString("N") || !ids.Add(item.Id) ||
                item.Title != CleanTitle(item.Title) || item.Notes != CleanNotes(item.Notes) || item.ModifiedUtc == default ||
                !ValidDate(item.DueUtc) || !ValidDate(item.SnoozedUntilUtc) || !ValidDate(item.AlertedDueUtc) || item.DueUtc is null && item.SnoozedUntilUtc is not null)
                throw new InvalidDataException("A reminder contains invalid data.");
    }
    private void Commit(ReminderItem[] next)
    {
        Validate(next); var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1,next),Json);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("The reminders library exceeds 2 MiB.");
        ProfilePaths.AssertNoLinks(path); Directory.CreateDirectory(ProfilePaths.DataDirectory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { output.Write(bytes); output.Flush(true); }
            ProfilePaths.AssertNoLinks(path); if (File.Exists(path)) File.Replace(temporary,path,null); else File.Move(temporary,path); items = next;
        }
        finally { try { File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }
    }
    private void Notify()
    {
        if (Changed is not { } handlers) return;
        foreach (Action handler in handlers.GetInvocationList()) try { handler(); } catch (Exception error) { CrashLog.Write("Reminder view refresh",error); }
    }
}
