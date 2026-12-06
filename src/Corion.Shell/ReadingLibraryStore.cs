using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corion.Shell;

internal sealed record SavedReadingArticle(string Id, string SourceUrl, string Title, string Byline,
    string SiteName, DateTimeOffset SavedUtc, ReaderBlock[] Blocks)
{
    internal ReaderArticle Article => new(SourceUrl, Title, Byline, SiteName, Blocks.ToArray());
}

/// <summary>Lazy, profile-local plain text storage. A failed read never permits overwriting the original.</summary>
internal sealed class ReadingLibraryStore
{
    internal const int MaximumItems = 100;
    internal const int MaximumArticleCharacters = 300000;
    internal const int MaximumBytes = 24 * 1024 * 1024;
    private static readonly Lazy<ReadingLibraryStore> Instance = new(() => new ReadingLibraryStore(ProfilePaths.FilePath("reading-library.json")));
    internal static ReadingLibraryStore Shared => Instance.Value;
    private readonly string path;
    private readonly object gate = new();
    private SavedReadingArticle[] items = [];
    private bool loaded;
    private bool failed;
    internal event Action? Changed;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 12, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private sealed record Document([property: JsonRequired] int SchemaVersion, [property: JsonRequired] SavedReadingArticle[] Items);
    internal ReadingLibraryStore(string path) { this.path = Path.GetFullPath(path); }

    internal IReadOnlyList<SavedReadingArticle> List()
    {
        lock (gate) { Load(); return items.OrderByDescending(item => item.SavedUtc).Select(Clone).ToArray(); }
    }
    internal IReadOnlyList<SavedReadingArticle> Search(string query) => SearchSnapshot(query).Matches;
    internal (int Total, IReadOnlyList<SavedReadingArticle> Matches) SearchSnapshot(string query, CancellationToken cancellation = default)
    {
        query = (query ?? "").Trim(); if (query.Length > 200) query = query[..200];
        cancellation.ThrowIfCancellationRequested();
        var snapshot = List(); var matches = new List<SavedReadingArticle>();
        foreach (var item in snapshot)
        {
            cancellation.ThrowIfCancellationRequested();
            if (query.Length == 0 || item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.SourceUrl.Contains(query, StringComparison.OrdinalIgnoreCase) || item.Blocks.Any(block =>
                { cancellation.ThrowIfCancellationRequested(); return block.Text.Contains(query, StringComparison.OrdinalIgnoreCase); })) matches.Add(item);
        }
        return (snapshot.Count, matches);
    }
    internal SavedReadingArticle Save(ReaderArticle article, DateTimeOffset now)
    {
        ValidateArticle(article);
        SavedReadingArticle saved;
        lock (gate)
        {
            Load();
            var previous = items.FirstOrDefault(item => item.SourceUrl == article.SourceUrl);
            saved = new SavedReadingArticle(previous?.Id ?? Guid.NewGuid().ToString("N"), article.SourceUrl,
                article.Title, article.Byline, article.SiteName, now.ToUniversalTime(), article.Blocks.ToArray());
            Commit(items.Where(item => item.Id != saved.Id).Append(saved).ToArray());
        }
        Notify(); return Clone(saved);
    }
    internal void Delete(string id)
    {
        lock (gate)
        {
            Load();
            if (items.All(item => item.Id != id)) throw new InvalidOperationException("This article was already deleted. Refresh the library.");
            Commit(items.Where(item => item.Id != id).ToArray());
        }
        Notify();
    }
    internal void Clear() { lock (gate) { Load(); Commit([]); } Notify(); }
    private void Notify()
    {
        if (Changed is not { } handlers) return;
        foreach (Action handler in handlers.GetInvocationList())
            try { handler(); } catch (Exception error) { CrashLog.Write("Reading library view refresh", details: error.GetType().Name); }
    }
    private static SavedReadingArticle Clone(SavedReadingArticle item) => item with { Blocks = item.Blocks.ToArray() };
    internal static void ValidateArticle(ReaderArticle? article)
    {
        if (article is null || !TranslationRequest.IsPublicWebAddress(article.SourceUrl) ||
            string.IsNullOrWhiteSpace(article.Title) || article.Title.Length > 512 || article.Byline is null || article.Byline.Length > 512 ||
            article.SiteName is null || article.SiteName.Length > 256 || article.Blocks is null || article.Blocks.Length is 0 or > 800 ||
            article.Blocks.Any(block => block is null || string.IsNullOrWhiteSpace(block.Text) || block.Text.Length > 20000 ||
                block.Kind is not ("heading" or "paragraph" or "list" or "quote" or "code")) ||
            article.Blocks.Sum(block => (long)block.Text.Length) > MaximumArticleCharacters)
            throw new InvalidDataException("This article cannot be saved. Use a public website with readable text (up to 300,000 characters).");
    }
    private static void Validate(SavedReadingArticle[] next)
    {
        if (next.Length > MaximumItems) throw new InvalidDataException("Your reading library holds 100 articles. Delete an article to make room.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var sources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in next)
        {
            if (item is null || !Guid.TryParseExact(item.Id, "N", out var id) || id == Guid.Empty || item.Id != id.ToString("N") ||
                !ids.Add(item.Id) || !sources.Add(item.SourceUrl) || item.SavedUtc == default)
                throw new InvalidDataException("The reading library contains invalid entries.");
            ValidateArticle(new ReaderArticle(item.SourceUrl, item.Title, item.Byline, item.SiteName, item.Blocks));
        }
    }
    private void Load()
    {
        if (failed) throw new InvalidDataException("The reading library could not be read. Its original file is preserved. Close Corion and restore reading-library.json from a backup, or rename it to start a new library.");
        if (loaded) return;
        try
        {
            ProfilePaths.AssertNoLinks(path);
            if (File.Exists(path))
            {
                using var input = File.OpenRead(path);
                if (input.Length > MaximumBytes) throw new InvalidDataException("The library exceeds 24 MiB.");
                var document = JsonSerializer.Deserialize<Document>(input, Json);
                if (document is null || document.SchemaVersion != 1 || document.Items is null) throw new InvalidDataException("Invalid library schema.");
                Validate(document.Items); items = document.Items;
            }
            loaded = true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            failed = true;
            throw new InvalidDataException("The reading library could not be read. Its original file is preserved. Close Corion and restore reading-library.json from a backup, or rename it to start a new library.", error);
        }
    }
    private void Commit(SavedReadingArticle[] next)
    {
        Validate(next);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, next), Json);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("Your reading library exceeds 24 MiB. Delete an article to make room.");
        ProfilePaths.AssertNoLinks(path); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { output.Write(bytes); output.Flush(true); }
            ProfilePaths.AssertNoLinks(path);
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
            items = next;
        }
        finally { try { File.Delete(temporary); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }
    }
}
