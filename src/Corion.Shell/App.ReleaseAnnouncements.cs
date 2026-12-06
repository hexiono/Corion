using System.IO;
using System.Text.Json;

namespace Corion.Shell;

public partial class App
{
    private bool releaseAnnouncementStartupSucceeded;
    private bool releaseAnnouncementFinished;
    private ReleaseAnnouncementTracker? releaseAnnouncementTracker;
    private static string ReleaseAnnouncementVersion => typeof(App).Assembly.GetName().Version?.ToString(4) ?? ReleaseInfo.Number;

    internal bool CanPresentReleaseAnnouncement => releaseAnnouncementStartupSucceeded && cefInitialized && !exiting &&
        Volatile.Read(ref fatalErrorReported) == 0 && !IsClearingBrowsingData && recoveryDialog is null &&
        !restoringGroupedStartup && !Services.Recovery.NeedsStartupDecision && !Services.Recovery.IsRestoring &&
        !BrowserWindows.Any(window => window.ReleaseAnnouncementEditingBlocked);

    // Called only after every required operation in App.OnStartup has succeeded.
    internal void ReleaseAnnouncementsStartupSucceeded()
    {
        Dispatcher.VerifyAccess();
        releaseAnnouncementStartupSucceeded = true;
        foreach (var window in BrowserWindows) window.QueueReleaseAnnouncement();
    }

    /// <returns>True when this process no longer needs to offer the announcement.</returns>
    internal bool TryPresentReleaseAnnouncement(MainWindow owner)
    {
        Dispatcher.VerifyAccess();
        if (releaseAnnouncementFinished) return true;
        if (!CanPresentReleaseAnnouncement || !owner.CanOfferReleaseAnnouncement) return false;
        try
        {
            var summary = Corion.Shell.MainWindow.ReadCurrentReleaseSummary();
            if (!summary.IsAvailable)
            {
                // Do not acknowledge unavailable/mismatched notes. A corrected next launch can retry.
                CrashLog.Write("Release announcement unavailable", details: summary.Error);
                releaseAnnouncementFinished = true;
                return true;
            }
            // A private-only run never reaches this initialization or accesses this profile file.
            releaseAnnouncementTracker ??= new(new ReleaseAnnouncementStore(
                ProfilePaths.FilePath("release-announcements.json"), ProfilePaths.AssertNoLinks));
            var version = ReleaseAnnouncementVersion;
            if (releaseAnnouncementTracker.HasSeen(version)) { releaseAnnouncementFinished = true; return true; }
            if (!releaseAnnouncementTracker.TryBegin(version, owner.IsPrivateWindow, CanPresentReleaseAnnouncement, owner.CanOfferReleaseAnnouncement)) return false;
            try
            {
                var window = new ReleaseAnnouncementWindow(owner, summary);
                NativeToolAccessibility.Attach(window, window.ReleaseContent);
                window.ContentRendered += (_, _) =>
                {
                    // Construction, a failed ShowDialog, or a startup failure cannot acknowledge a build.
                    if (!window.WasPresented || !window.IsVisible || !CanPresentReleaseAnnouncement ||
                        owner.IsShellClosed || !owner.IsVisible || !owner.IsNormalReleaseAnnouncementContext) return;
                    try { releaseAnnouncementTracker.RecordPresented(version, isActuallyPresented: true); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
                    { CrashLog.Write("Release acknowledgement could not be saved", error); }
                    // The tracker also keeps a memory acknowledgement if the disk is unavailable.
                    releaseAnnouncementFinished = true;
                };
                window.ShowDialog();
                if (window.OpenUpdatesRequested && !owner.IsShellClosed && !exiting) owner.OpenReleaseAnnouncementUpdates();
            }
            finally { releaseAnnouncementTracker.EndPresentation(); }
            return releaseAnnouncementFinished;
        }
        catch (Exception error)
        {
            // Release notes are optional UI; failures preserve existing metadata and do not end browsing.
            CrashLog.Write("Release announcement skipped", error);
            releaseAnnouncementFinished = true;
            return true;
        }
    }
}
