using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Corion.Shell;

internal sealed class BoundedProfileStore<T>(string filename, int maximumCount, int maximumBytes, Func<T, bool> valid)
{
    private readonly object gate = new();
    private readonly string path = ProfilePaths.FilePath(filename);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, MaxDepth = 16, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private sealed record Envelope([property: JsonRequired] int SchemaVersion, [property: JsonRequired] T[] Items);
    private T[] values = []; private bool loaded; private Exception? failure; private int epoch;
    internal int Generation => Volatile.Read(ref epoch);
    internal T[] Read() { lock (gate) { Load(); return values.ToArray(); } }
    internal void Write(IEnumerable<T> records, int generation, Func<bool>? current = null)
    {
        var next = records.Take(maximumCount + 1).ToArray();
        if (next.Length > maximumCount || next.Any(v => v is null || !valid(v))) throw new InvalidDataException("Invalid or excessive " + filename + " records.");
        lock (gate)
        {
            Load(); if (generation != Generation) throw new OperationCanceledException("This library changed. Reload before saving.");
            Commit(next, generation, current); values = next;
        }
    }
    internal void Clear()
    {
        var generation = Interlocked.Increment(ref epoch);
        lock (gate)
        {
            ProfilePaths.AssertNoLinks(path);
            if (File.Exists(path) && (!loaded || failure is not null)) File.Copy(path, path + ".preserved-" + Guid.NewGuid().ToString("N"), false);
            Commit([], generation); values = []; loaded = true; failure = null;
        }
    }
    private void Load()
    {
        if (failure is not null) throw new InvalidDataException("Could not read " + filename + ". Original file is preserved; repair or explicitly clear it.", failure);
        if (loaded) return;
        try
        {
            ProfilePaths.AssertNoLinks(path);
            if (File.Exists(path))
            {
                using var input = File.OpenRead(path); if (input.Length > maximumBytes) throw new InvalidDataException("Library is too large.");
                var parsed = JsonSerializer.Deserialize<Envelope>(input, Json);
                if (parsed is null || parsed.SchemaVersion != 1 || parsed.Items is null || parsed.Items.Length > maximumCount || parsed.Items.Any(v => v is null || !valid(v))) throw new InvalidDataException("Invalid library schema.");
                values = parsed.Items;
            }
            loaded = true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        { failure = error; throw new InvalidDataException("Could not read " + filename + ". Original bytes retained.", error); }
    }
    private void Commit(T[] next, int generation, Func<bool>? current = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, next), Json); if (bytes.Length > maximumBytes) throw new InvalidDataException("Library exceeds its byte limit.");
        Directory.CreateDirectory(ProfilePaths.DataDirectory); ProfilePaths.AssertNoLinks(path);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { output.Write(bytes); output.Flush(true); }
            if (generation != Generation || current?.Invoke() == false) throw new OperationCanceledException("Library or source changed.");
            ProfilePaths.AssertNoLinks(path); File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
