using System.IO;
using System.Reflection;
using System.Text;
using System.Diagnostics;

namespace Corion.Shell;

/// <summary>
/// Platform-neutral copy of Corion.Shell/CrashLog.cs. The original uses typeof(App).Assembly
/// which requires WPF; this copy uses its own assembly instead. Behavior is otherwise identical.
/// </summary>
internal static class CrashLog
{
    private static readonly object Sync = new();
    internal const int MaximumLogBytes = 1024 * 1024;
    private const int MaximumEntryCharacters = 16 * 1024;

    // Managed exception hooks are best effort. Native CEF faults, access
    // violations and an abruptly terminated process may never reach them.
    internal static string? Write(string eventName, Exception? exception = null, string? details = null)
    {
        try
        {
            lock (Sync)
            {
                var assembly = typeof(CrashLog).Assembly;
                var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? assembly.GetName().Version?.ToString()
                    ?? "unknown";
                var entry = new StringBuilder()
                    .AppendLine($"[{DateTimeOffset.Now:O}] {eventName}")
                    .AppendLine($"Corion: {version}; .NET: {Environment.Version}; Process: {Environment.ProcessId}");
                // Free-form details and exception messages can contain URLs,
                // credentials, local paths and user-entered profile names.
                if (!string.IsNullOrWhiteSpace(details))
                    entry.AppendLine("Additional context omitted for privacy.");
                if (exception is not null)
                {
                    var current = exception;
                    for (var depth = 0; current is not null && depth < 8; depth++, current = current.InnerException)
                    {
                        entry.AppendLine($"Exception: {current.GetType().FullName}; HRESULT: {current.HResult:X8}");
                        entry.AppendLine(new StackTrace(current, fNeedFileInfo: false).ToString());
                    }
                }
                entry.AppendLine();

                try
                {
                    var path = ProfilePaths.FilePath("crash.log");
                    Append(path, entry.ToString());
                    return path;
                }
                catch (Exception logException)
                {
                    var fallbackPath = Path.Combine(Path.GetTempPath(), "Corion", ProfilePaths.CurrentId ?? "Shell", "crash.log");
                    entry.AppendLine($"Primary crash log unavailable: {logException.GetType().Name}");
                    Append(fallbackPath, entry.ToString());
                    return fallbackPath;
                }
            }
        }
        catch (Exception)
        {
            // Reporting a failure must never replace the original exception.
            return null;
        }
    }

    private static void Append(string path, string entry)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (entry.Length > MaximumEntryCharacters)
            entry = entry[..MaximumEntryCharacters] + "\n[Entry truncated]\n";
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        if (File.Exists(path) && new FileInfo(path).Length + encoding.GetByteCount(entry) > MaximumLogBytes)
            File.WriteAllText(path, string.Empty, encoding);
        File.AppendAllText(path, entry, encoding);
    }
}
