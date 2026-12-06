using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CefSharp.Handler;

namespace Corion.Shell;

public partial class App
{
    private readonly object relaunchGate = new();
    private readonly Queue<BrowserLaunchRequest> relaunchRequests = new();

    private static string? FindOtherRunningBuild()
    {
        // Legacy builds only own Default. Named profiles have their own atomic
        // CEF singleton and may coexist with Default or any other named profile.
        if (!ProfilePaths.IsDefault) return null;
        // This advisory check also catches pre-fix builds that do not implement
        // the CEF callback. CEF's own profile singleton remains the race guard.
        using var current = Process.GetCurrentProcess();
        foreach (var process in Process.GetProcessesByName(current.ProcessName))
        {
            using (process)
            {
                try
                {
                    if (process.Id == current.Id || process.SessionId != current.SessionId ||
                        process.MainWindowHandle == nint.Zero) continue;
                    if (ProfileProcessRegistry.IsNamedProfile(process)) continue;
                    var executable = process.MainModule?.FileName;
                    if (executable is null || !string.Equals(FileVersionInfo.GetVersionInfo(executable).ProductName,
                            AppEdition.DisplayName, StringComparison.OrdinalIgnoreCase)) continue;
                    var directory = Path.GetDirectoryName(executable);
                    if (!string.Equals(directory?.TrimEnd(Path.DirectorySeparatorChar),
                            AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                        return executable;
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException or IOException)
                {
                    // Processes can exit while inspected. Never bypass CEF's
                    // atomic profile ownership check because enumeration failed.
                    Trace.TraceInformation("Corion launch inspection skipped: {0}", error.Message);
                }
            }
        }
        return null;
    }

    private void RequestRelaunch(BrowserLaunchRequest request)
    {
        if (!request.IsValidProfile || !ProfilePaths.Matches(request.ProfileId) ||
            Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        lock (relaunchGate)
        {
            relaunchRequests.Enqueue(request);
        }
        try { Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(DrainRelaunchRequests)); }
        catch (InvalidOperationException)
        {
            // Shutdown can begin between the check and the queued request.
        }
    }

    private void DrainRelaunchRequests()
    {
        if (exiting || Dispatcher.HasShutdownStarted || Services is null || IsClearingBrowsingData ||
            BrowserWindows.Count == 0) return;
        while (true)
        {
            BrowserLaunchRequest request;
            lock (relaunchGate)
            {
                if (relaunchRequests.Count == 0) return;
                request = relaunchRequests.Dequeue();
            }
            HandleBrowserLaunch(request);
            CrashLog.Write("Relaunch handled", details: $"Action: {request.Action}; open windows: {BrowserWindows.Count}");
        }
    }

    private sealed class CorionBrowserProcessHandler(App application) : BrowserProcessHandler
    {
        protected override bool OnAlreadyRunningAppRelaunch(
            IReadOnlyDictionary<string, string> commandLine, string currentDirectory)
        {
            application.RequestRelaunch(BrowserLaunchRequest.ParseRelaunch(commandLine));
            // Suppress CEF's default, unmanaged Chrome window. Never block its
            // UI thread or retain relaunch command-line references.
            return true;
        }
    }
}
