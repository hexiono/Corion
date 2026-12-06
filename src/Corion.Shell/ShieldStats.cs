using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Corion.Shell;

/// <summary>How many requests Shield stopped per day (numbers only, saved) and who was stopped on each open site (memory only).</summary>
internal sealed class ShieldStats : IDisposable
{
    private sealed record Saved(int SchemaVersion, long AllTime, Dictionary<string, long> Days);
    private const int MaximumPages = 60, MaximumHosts = 40;
    private readonly object gate = new();
    private readonly string path;
    private readonly Timer timer;
    private readonly Dictionary<string, Dictionary<string, (long Count, long Order)>> pages = new(StringComparer.Ordinal);
    private Dictionary<string, long> days = new(StringComparer.Ordinal);
    private long allTime, order;
    private bool dirty;

    internal ShieldStats(string? file = null)
    {
        path = file ?? ProfilePaths.FilePath("shield-totals.json");
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length < 65536 && JsonSerializer.Deserialize<Saved>(File.ReadAllText(path)) is { SchemaVersion: 1, Days: not null } saved)
            { allTime = Math.Max(0, saved.AllTime); days = saved.Days.Where(day => day.Value > 0 && DateOnly.TryParseExact(day.Key, "yyyy-MM-dd", out _)).ToDictionary(); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { CrashLog.Write("Shield totals could not be read", error); }
        timer = new Timer(_ => Save(), null, Timeout.Infinite, Timeout.Infinite);
        AppDomain.CurrentDomain.ProcessExit += Exiting;
    }

    internal void Record(string pageHost, string target, string? privateSession)
    {
        lock (gate)
        {
            var key = Key(pageHost, privateSession);
            if (!pages.TryGetValue(key, out var hosts))
            {
                if (pages.Count >= MaximumPages) pages.Remove(pages.MinBy(page => page.Value.Values.Max(entry => entry.Order)).Key);
                pages.Add(key, hosts = new(StringComparer.Ordinal));
            }
            if (!hosts.ContainsKey(target) && hosts.Count >= MaximumHosts) hosts.Remove(hosts.MinBy(entry => entry.Value.Order).Key);
            hosts[target] = (hosts.GetValueOrDefault(target).Count + 1, ++order);
            if (privateSession is not null) return; // private browsing never reaches the saved totals
            var today = Day(DateTime.Now);
            days[today] = days.GetValueOrDefault(today) + 1; allTime++;
            if (dirty) return;
            dirty = true; timer.Change(15000, Timeout.Infinite);
        }
    }

    internal (string Host, long Count)[] Blocked(string pageHost, string? privateSession)
    {
        lock (gate) return pages.TryGetValue(Key(pageHost, privateSession), out var hosts)
            ? hosts.OrderByDescending(entry => entry.Value.Count).ThenByDescending(entry => entry.Value.Order).Select(entry => (entry.Key, entry.Value.Count)).ToArray() : [];
    }

    internal (long Today, long Week, long All) Totals()
    {
        lock (gate)
        {
            var now = DateTime.Now;
            return (days.GetValueOrDefault(Day(now)), Enumerable.Range(0, 7).Sum(back => days.GetValueOrDefault(Day(now.AddDays(-back)))), allTime);
        }
    }

    /// <summary>The last days' numbers, oldest first.</summary>
    internal long[] LastDays(int count) { lock (gate) { var now = DateTime.Now; return Enumerable.Range(0, count).Select(back => days.GetValueOrDefault(Day(now.AddDays(back - count + 1)))).ToArray(); } }

    internal void ForgetPrivate(string session) { lock (gate) foreach (var key in pages.Keys.Where(key => key.StartsWith(session + "\n", StringComparison.Ordinal)).ToArray()) pages.Remove(key); }
    internal void ForgetSites() { lock (gate) pages.Clear(); }

    private static string Key(string host, string? session) => session + "\n" + host;
    private static string Day(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private void Exiting(object? sender, EventArgs e) => Save();

    internal void Save()
    {
        string json;
        lock (gate)
        {
            if (!dirty) return;
            dirty = false;
            foreach (var old in days.Keys.Order(StringComparer.Ordinal).Take(Math.Max(0, days.Count - 40)).ToArray()) days.Remove(old);
            json = JsonSerializer.Serialize(new Saved(1, allTime, days));
        }
        try { var next = path + ".new"; File.WriteAllText(next, json); File.Move(next, path, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning("Shield totals not saved: {0}", error.Message); }
    }

    public void Dispose() { AppDomain.CurrentDomain.ProcessExit -= Exiting; timer.Dispose(); Save(); }
}
