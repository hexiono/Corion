using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Corion.Shell;

internal sealed record HuntingChatTurn(string Role, string Text, string? Error, string? Info, string[]? Steps);
internal sealed record HuntingChat(string Id, string Title, bool Named, DateTimeOffset Updated, HuntingChatTurn[] Turns);

/// <summary>
/// Past AI Hunting chats (1 Dec 2026): questions, answers and the steps taken, never the text of pages that were read.
/// One file per profile, encrypted for this Windows account.
/// </summary>
internal sealed class HuntingChats
{
    internal const int MaximumChats = 200, MaximumTurns = 80;
    private static readonly byte[] Entropy = "Corion AI Hunting chats v1"u8.ToArray();
    private readonly string path;
    private readonly object gate = new();
    private List<HuntingChat>? chats;

    internal HuntingChats(string path) => this.path = path;

    /// <summary>Newest first.</summary>
    internal HuntingChat[] List() { lock (gate) return [.. Open().OrderByDescending(chat => chat.Updated)]; }
    internal HuntingChat? Find(string id) { lock (gate) return Open().FirstOrDefault(chat => chat.Id == id); }

    /// <summary>Keeps the chat's name when it already has one.</summary>
    internal HuntingChat Save(string id, HuntingChatTurn[] turns)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Unknown chat.");
        static string Cut(string? text, int limit) => text is null ? "" : text.Length > limit ? text[..limit] : text;
        var kept = turns.Where(turn => turn is { Role: "user" or "assistant" }).TakeLast(MaximumTurns).Select(turn => new HuntingChatTurn(turn.Role, Cut(turn.Text, 60000), Cut(turn.Error, 600), Cut(turn.Info, 400),
            turn.Steps?.Take(40).Select(step => Cut(step, 400)).ToArray() ?? [])).ToArray();
        if (kept.Length == 0) throw new ArgumentException("There is nothing to keep yet.");
        lock (gate)
        {
            var list = Open();
            var old = list.FirstOrDefault(chat => chat.Id == id);
            var chat = new HuntingChat(id, old?.Title ?? FirstName(kept[0].Text), old?.Named ?? false, DateTimeOffset.UtcNow, kept);
            list.RemoveAll(entry => entry.Id == id);
            list.Add(chat);
            foreach (var extra in list.OrderByDescending(entry => entry.Updated).Skip(MaximumChats).ToArray()) list.Remove(extra);
            Write(list);
            return chat;
        }
    }

    internal void Rename(string id, string title)
    {
        title = CleanName(title);
        if (title.Length == 0) return;
        lock (gate)
        {
            var list = Open();
            var at = list.FindIndex(chat => chat.Id == id);
            if (at < 0) return;
            list[at] = list[at] with { Title = title, Named = true };
            Write(list);
        }
    }

    internal void Delete(string id) { lock (gate) { var list = Open(); if (list.RemoveAll(chat => chat.Id == id) > 0) Write(list); } }

    internal void Clear()
    {
        lock (gate)
        {
            chats = [];
            if (File.Exists(path)) File.Delete(path);
        }
    }

    /// <summary>The first words of the question, until the agent has named the chat.</summary>
    internal static string FirstName(string question)
    {
        var words = question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var name = string.Join(' ', words.Take(7));
        return name.Length == 0 ? "New hunt" : CleanName(name.Length > 48 ? name[..48] + "…" : words.Length > 7 ? name + "…" : name);
    }

    /// <summary>One short plain line, whatever the agent answered.</summary>
    internal static string CleanName(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        if (line.StartsWith("title:", StringComparison.OrdinalIgnoreCase)) line = line[6..];
        line = new string(line.Where(letter => !char.IsControl(letter)).ToArray()).Trim(' ', '"', '\'', '“', '”', '*', '#', '`', '.');
        return line.Length > 60 ? line[..60].TrimEnd() + "…" : line;
    }

    private List<HuntingChat> Open()
    {
        if (chats is not null) return chats;
        if (!File.Exists(path)) return chats = [];
        try
        {
            if (new FileInfo(path).Length > 64 * 1024 * 1024) throw new InvalidDataException();
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            try { chats = (JsonSerializer.Deserialize<List<HuntingChat>>(plain) ?? []).Where(chat => chat is { Id: not null, Title: not null, Turns.Length: > 0 }).ToList(); }
            finally { CryptographicOperations.ZeroMemory(plain); }
            return chats;
        }
        catch (Exception error) when (error is CryptographicException or JsonException or InvalidDataException)
        {
            // Keep what cannot be read, so nothing is overwritten by accident.
            CrashLog.Write("AI Hunting chats could not be read", error);
            try { File.Move(path, path + ".unreadable", overwrite: true); } catch (Exception move) when (move is IOException or UnauthorizedAccessException) { }
            return chats = [];
        }
    }

    private void Write(List<HuntingChat> list)
    {
        chats = list;
        var plain = JsonSerializer.SerializeToUtf8Bytes(list);
        byte[] closed;
        try { closed = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", closed);
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
