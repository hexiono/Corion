using System.Diagnostics;

namespace Corion.Updater.CrossPlatform;

/// <summary>
/// One updater per app id. Uses a named mutex where the platform supports it (Windows);
/// elsewhere falls back to a lock file holding the owner PID, with stale-lock detection.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex? _mutex;
    private readonly FileStream? _lockStream;
    private readonly string? _lockPath;

    private SingleInstance(Mutex? mutex, FileStream? lockStream, string? lockPath)
    {
        _mutex = mutex; _lockStream = lockStream; _lockPath = lockPath;
    }

    internal bool UsesMutex => _mutex is not null;

    /// <summary>Null when another updater instance is already running.</summary>
    public static SingleInstance? TryAcquire(string appId)
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: true, @"Local\" + appId + "Updater", out var created);
            if (!created) { mutex.Dispose(); return null; }
            return new SingleInstance(mutex, null, null);
        }
        catch (Exception error) when (error is PlatformNotSupportedException or IOException or UnauthorizedAccessException)
        { /* Named mutexes unavailable: fall back to a lock file. */ }
        return AcquireLockFile(appId);
    }

    private static SingleInstance? AcquireLockFile(string appId)
    {
        var path = Path.Combine(Path.GetTempPath(), "CorionUpdater-" + appId + ".lock");
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using (var writer = new StreamWriter(stream, leaveOpen: true))
                { writer.Write(Environment.ProcessId); writer.Flush(); }
                return new SingleInstance(null, stream, path);
            }
            catch (IOException)
            {
                // Existing lock: a live process holds it, or it is stale.
                if (IsLockHeldByLiveProcess(path)) return null;
                try { File.Delete(path); } catch (IOException) { return null; }
            }
        }
        return null;
    }

    private static bool IsLockHeldByLiveProcess(string path)
    {
        try
        {
            var text = File.ReadAllText(path).Trim();
            if (int.TryParse(text, out var pid) && pid > 0)
            {
                try { using var process = Process.GetProcessById(pid); return true; }
                catch (ArgumentException) { return false; } // stale lock: the owner is gone
            }
        }
        catch (IOException) { return true; } // locked by a live writer
        catch (UnauthorizedAccessException) { return true; }
        return false;
    }

    public void Dispose()
    {
        try { _mutex?.Dispose(); } catch (Exception) { }
        try { _lockStream?.Dispose(); } catch (Exception) { }
        try { if (_lockPath is not null) File.Delete(_lockPath); } catch (IOException) { }
    }
}
