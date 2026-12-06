using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Corion.Shell;

internal sealed record DraftFieldKey(string PageAddress, string FieldIdentifier);
internal sealed record CapturedDraft(string Id, DraftFieldKey Key, string Text, DateTimeOffset SavedAt);
internal sealed record EncryptedFormDraft(string Id, string Payload);
internal sealed class FormDraftStore
{
    private readonly object gate = new();
    private int removalRevision;
    internal int RemovalRevision => Volatile.Read(ref removalRevision);
    private readonly BoundedProfileStore<EncryptedFormDraft> store = new("form-drafts.json", 50, 4 * 1024 * 1024,
        r => Guid.TryParseExact(r.Id, "N", out _) && r.Payload is { Length: > 0 and <= 180000 });
    internal int Generation => store.Generation;
    internal CapturedDraft[] List()
    {
        lock (gate)
        {
            var generation = Generation; var original = store.Read(); var now = DateTimeOffset.UtcNow;
            var kept = original.Select(Decode).Where(d => d.SavedAt >= now.AddDays(-7)).OrderByDescending(d => d.SavedAt).ToArray();
            if (kept.Length != original.Length) store.Write(kept.Select(Encode), generation);
            return kept;
        }
    }
    internal void Save(CapturedDraft draft, int generation, Func<bool> current)
    {
        Validate(draft);
        lock (gate)
        {
            if (!current() || generation != Generation) throw new OperationCanceledException();
            var records = List().Where(d => d.Key != draft.Key).Append(draft).ToArray();
            if (records.Length > 50 || records.Sum(d => Encoding.UTF8.GetByteCount(d.Text)) > 4 * 1024 * 1024) throw new InvalidOperationException("Draft storage is full.");
            if (!current()) throw new OperationCanceledException();
            store.Write(records.Select(Encode), generation, current);
        }
    }
    internal void Delete(string id, int generation) { lock (gate) { store.Write(List().Where(d => d.Id != id).Select(Encode), generation); Interlocked.Increment(ref removalRevision); } }
    internal void Clear() { store.Clear(); Interlocked.Increment(ref removalRevision); }
    private static EncryptedFormDraft Encode(CapturedDraft value) => new(value.Id, Convert.ToBase64String(ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(value), null, DataProtectionScope.CurrentUser)));
    private static CapturedDraft Decode(EncryptedFormDraft value)
    {
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(value.Payload), null, DataProtectionScope.CurrentUser);
        if (bytes.Length > 100000) throw new InvalidOperationException("Draft payload exceeds its limit.");
        var draft = JsonSerializer.Deserialize<CapturedDraft>(bytes) ?? throw new InvalidOperationException("Empty encrypted draft."); Validate(draft); return draft;
    }
    private static void Validate(CapturedDraft value)
    {
        if (!Guid.TryParseExact(value.Id, "N", out _) || value.Key is null || !PageAnnotationStore.TryAddress(value.Key.PageAddress, out _) ||
            !value.Key.PageAddress.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || value.Key.FieldIdentifier is not { Length: > 0 and <= 160 } ||
            value.Text is not { Length: >= 30 and <= 20000 } || value.SavedAt == default || value.SavedAt > DateTimeOffset.UtcNow.AddMinutes(5))
            throw new InvalidOperationException("This draft is not eligible for recovery.");
    }
}
