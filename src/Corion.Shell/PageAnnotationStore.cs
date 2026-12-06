using System.IO;
using System.Text.Json;

namespace Corion.Shell;

internal interface IPageAnnotationStore
{
    PageAnnotation Save(PageAnnotation annotation);
    IReadOnlyList<PageAnnotation> ForPage(string address);
    void Delete(string id);
}

/// <summary>Independent, lazy profile notes. A failed write never changes the in-memory library.</summary>
internal sealed class PageAnnotationStore : IPageAnnotationStore
{
    internal const int MaximumQuote = 4000, MaximumNote = 8000, MaximumRecords = 2000;
    internal const int MaximumBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, MaxDepth = 12 };
    private readonly object gate = new();
    private readonly string path = Path.Combine(ProfilePaths.DataDirectory, "page-annotations.json");
    private List<PageAnnotation> records = [];
    private bool loaded;
    private Exception? readError;
    private int clearGeneration;
    internal int ClearGeneration => Volatile.Read(ref clearGeneration);
    internal event Action? Changed;

    public PageAnnotation Save(PageAnnotation annotation) => Save(annotation, ClearGeneration, static () => true);
    internal PageAnnotation Save(PageAnnotation annotation, int generation, Func<bool> stillCurrent, bool requireExisting = false)
    {
        var valid = Validate(annotation);
        PageAnnotation saved;
        lock (gate)
        {
            Check(generation, stillCurrent); EnsureLoaded(); Check(generation, stillCurrent);
            var index = records.FindIndex(item => item.Id == valid.Id);
            if (requireExisting && index < 0) throw new InvalidOperationException("This note was deleted. Your draft has been kept.");
            if (index >= 0 && records[index].ModifiedAt != valid.ModifiedAt) throw new InvalidOperationException("This note was edited in another window. Your draft has been kept; copy it before refreshing.");
            if (index < 0 && records.Count >= MaximumRecords) throw new InvalidOperationException("Page notes are full (2,000 notes). Delete a note first.");
            if (index >= 0 && (records[index].Source != valid.Source || records[index].Anchor != valid.Anchor))
                throw new InvalidOperationException("A saved note's source and quote cannot be replaced.");
            saved = valid with { ModifiedAt = DateTimeOffset.UtcNow };
            var next = records.ToList();
            if (index < 0) next.Add(saved); else next[index] = saved;
            Write(next, () => Check(generation, stillCurrent)); records = next;
        }
        Notify(); return saved;
    }
    public IReadOnlyList<PageAnnotation> ForPage(string address)
    {
        if (!TryAddress(address, out var normalized)) throw new ArgumentException("This page cannot have persistent page notes.");
        lock (gate) { EnsureLoaded(); return records.Where(item => item.Source.Address == normalized).OrderByDescending(item => item.ModifiedAt).ToArray(); }
    }
    internal IReadOnlyList<PageAnnotation> List()
    { lock (gate) { EnsureLoaded(); return records.OrderByDescending(item => item.ModifiedAt).ToArray(); } }
    public void Delete(string id) => Delete(id, ClearGeneration);
    internal void Delete(string id, int generation)
    {
        lock (gate)
        {
            Check(generation, static () => true); EnsureLoaded();
            var next = records.Where(item => item.Id != id).ToList();
            if (next.Count == records.Count) throw new InvalidOperationException("This note was already deleted.");
            Write(next, () => Check(generation, static () => true)); records = next;
        }
        Notify();
    }
    /// <summary>
    /// Undo of an ordinary deletion: puts back the exact record (same ID and modified time, so it returns
    /// to its place in the library). Refused after a clear, for a duplicate ID, or when the library is full.
    /// </summary>
    internal void Restore(PageAnnotation annotation, int generation)
    {
        var valid = Validate(annotation);
        lock (gate)
        {
            Check(generation, static () => true); EnsureLoaded();
            if (records.Any(item => item.Id == valid.Id)) throw new InvalidOperationException("This note has already been restored.");
            if (records.Count >= MaximumRecords) throw new InvalidOperationException("Page notes are full (2,000 notes). Delete a note before undoing.");
            var next = records.ToList(); next.Add(valid);
            Write(next, () => Check(generation, static () => true)); records = next;
        }
        Notify();
    }
    internal void Clear()
    {
        Interlocked.Increment(ref clearGeneration);
        lock (gate)
        {
            try { EnsureLoaded(); }
            catch (InvalidOperationException) when (readError is not null)
            {
                ProfilePaths.AssertNoLinks(path);
                if (File.Exists(path))
                {
                    var preserved = ProfilePaths.FilePath("page-annotations-preserved-" + Guid.NewGuid().ToString("N") + ".json");
                    using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var target = new FileStream(preserved, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    source.CopyTo(target); target.Flush(true);
                }
            }
            Write([], static () => { }); records = []; loaded = true; readError = null;
        }
        Notify();
    }
    internal static bool TryAddress(string? address, out string normalized)
    {
        normalized = "";
        if (!ResearchTrailStore.TryAddress(address, out var eligible)) return false;
        normalized = new Uri(eligible).GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped);
        return true;
    }
    private void Check(int generation, Func<bool> current)
    {
        if (generation != ClearGeneration || !current()) throw new InvalidOperationException("The page or notes library changed. Your draft has been kept.");
    }
    internal static PageAnnotation Validate(PageAnnotation? item)
    {
        if (item is null || !Guid.TryParseExact(item.Id, "N", out var id) || id == Guid.Empty || item.Source is null || item.Anchor is null ||
            !Guid.TryParseExact(item.Source.Id, "N", out var sourceId) || sourceId == Guid.Empty || item.ModifiedAt == default || item.Source.AccessedAt == default ||
            !TryAddress(item.Source.Address, out var address) || item.Source.Address != address ||
            item.Source.Title is null || item.Source.Title.Length > 512 || item.Source.Title.Any(char.IsControl) ||
            item.Source.Author is not null || item.Source.PublishedDate is not null ||
            string.IsNullOrWhiteSpace(item.Anchor.Exact) || item.Anchor.Exact.Length > MaximumQuote ||
            item.Anchor.Prefix is null || item.Anchor.Prefix.Length > 64 || item.Anchor.Suffix is null || item.Anchor.Suffix.Length > 64 ||
            item.Anchor.StartOffset is < 0 or > 2000000 || item.Note is null || item.Note.Length > MaximumNote)
            throw new ArgumentException("Invalid page note. Quotes allow 4,000 characters and notes allow 8,000.");
        return item;
    }
    private void EnsureLoaded()
    {
        if (loaded)
        {
            if (readError is not null) throw new InvalidOperationException("Page notes could not be read. Original bytes are preserved; repair the file or explicitly clear page notes in Settings.", readError);
            return;
        }
        try
        {
            ProfilePaths.AssertNoLinks(path);
            if (!File.Exists(path)) { loaded = true; return; }
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumBytes) throw new InvalidDataException("Page notes exceed 16 MiB.");
            var bytes = new byte[checked((int)stream.Length)]; stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException("Page notes changed during reading.");
            var document = JsonSerializer.Deserialize<StoreDocument>(bytes, Json);
            if (document is null || document.SchemaVersion != 1 || document.Annotations is null || document.Annotations.Count > MaximumRecords)
                throw new InvalidDataException("Invalid page notes schema or record count.");
            var valid = document.Annotations.Select(Validate).ToList();
            if (valid.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != valid.Count) throw new InvalidDataException("Duplicate page note IDs.");
            records = valid; loaded = true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or OverflowException)
        { loaded = true; readError = error; throw new InvalidOperationException("Page notes could not be read. Original bytes are preserved. " + error.Message, error); }
    }
    private void Write(List<PageAnnotation> next, Action beforeCommit)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new StoreDocument(1, next), Json);
        if (bytes.Length > MaximumBytes) throw new InvalidOperationException("Page notes would exceed 16 MiB. Shorten or delete notes first.");
        ProfilePaths.AssertNoLinks(path); Directory.CreateDirectory(ProfilePaths.DataDirectory);
        var temporary = ProfilePaths.FilePath(".page-annotations-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); }
            ProfilePaths.AssertNoLinks(path); beforeCommit();
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        finally { try { File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }
    }
    private void Notify()
    {
        if (Changed is not { } changed) return;
        foreach (Action handler in changed.GetInvocationList())
            try { handler(); } catch (Exception error) { CrashLog.Write("Page notes refresh failed", details: error.GetType().Name); }
    }
    private sealed record StoreDocument(int SchemaVersion, List<PageAnnotation> Annotations);
}
