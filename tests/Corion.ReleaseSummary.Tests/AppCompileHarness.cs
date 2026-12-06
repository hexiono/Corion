using System.IO;
using System.Text.Json;
using System.Windows;

namespace Corion.Shell;

// Compile the real App partial against WPF Application, including its MainWindow property.
// The remaining members model only the surrounding shell API; the existing tests exercise
// the real release model, storage, tracker and WPF window without a CEF dependency.
public partial class App : Application
{
    private readonly bool cefInitialized = true;
    private readonly bool exiting = false;
    private int fatalErrorReported = 0;
    private readonly object? recoveryDialog = null;
    private readonly bool restoringGroupedStartup = false;
    internal bool IsClearingBrowsingData => false;
    internal HarnessServices Services { get; } = new();
    internal IReadOnlyList<MainWindow> BrowserWindows { get; } = [];
}
internal sealed class HarnessServices
{
    internal HarnessRecovery Recovery { get; } = new();
}
internal sealed class HarnessRecovery
{
    internal bool NeedsStartupDecision => false;
    internal bool IsRestoring => false;
}
public sealed class MainWindow : Window
{
    internal bool ReleaseAnnouncementEditingBlocked => false;
    internal bool CanOfferReleaseAnnouncement => false;
    internal bool IsPrivateWindow => false;
    internal bool IsShellClosed => false;
    internal bool IsNormalReleaseAnnouncementContext => true;
    internal void QueueReleaseAnnouncement() { }
    internal void OpenReleaseAnnouncementUpdates() { }
    internal static ReleaseSummary ReadCurrentReleaseSummary()
    {
        using var document = JsonDocument.Parse("""{"version":"3.10","summary":{"displayVersion":"3.1"}}""");
        return ReleaseSummary.FromBundled(document.RootElement, "3.10", "Flow & Freedom");
    }
}
internal static class ReleaseInfo { internal static string Number => "3.10"; }
internal static class ProfilePaths
{
    internal static string FilePath(string filename) => Path.Combine(Path.GetTempPath(), "Corion-release-compile-harness", filename);
    internal static void AssertNoLinks(string path) { }
}
internal static class CrashLog
{
    internal static void Write(string message, Exception? error = null, string? details = null) { }
}
internal static class NativeToolAccessibility
{
    internal static void Attach(Window window, FrameworkElement content) { }
}
