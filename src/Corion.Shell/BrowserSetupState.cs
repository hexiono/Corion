using System.IO;
namespace Corion.Shell;

/// <summary>Capture before stores write defaults; existing installations are never prompted.</summary>
internal static class BrowserSetupState
{
    internal const string MarkerName = "setup-complete-v1.json";
    internal const string PendingName = "setup-pending-v1";
    internal static bool IsEligible { get; private set; }
    private static bool captured;
    internal static void CaptureEligibility(string directory)
    {
        if (captured) return;
        captured = true;
        IsEligible = ShouldOffer(directory);
        if (IsEligible) PreserveEligibility(directory);
    }
    internal static bool ShouldOffer(string directory)
    {
        try
        {
            ProfileBackupArchive.AssertNoLinks(directory);
            var complete = Path.Combine(directory, MarkerName);
            var pending = Path.Combine(directory, PendingName);
            ProfileBackupArchive.AssertNoLinks(complete); ProfileBackupArchive.AssertNoLinks(pending);
            if (File.Exists(complete)) return false;
            if (File.Exists(pending) && new FileInfo(pending).Length == 1 && File.ReadAllText(pending) == "1") return true;
            return !Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory).Any();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
    internal static void PreserveEligibility(string directory)
    {
        if (!ShouldOffer(directory)) return;
        var pending = Path.Combine(directory, PendingName); ProfileBackupArchive.AssertNoLinks(pending);
        Directory.CreateDirectory(directory);
        File.WriteAllText(pending, "1");
    }
    internal static void Complete(string directory, bool skipped)
    {
        var path = Path.Combine(directory, MarkerName); ProfileBackupArchive.AssertNoLinks(path);
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, skipped ? "{\"schemaVersion\":1,\"skipped\":true}" : "{\"schemaVersion\":1,\"skipped\":false}");
        var pending = Path.Combine(directory, PendingName); ProfileBackupArchive.AssertNoLinks(pending);
        if (File.Exists(pending)) File.Delete(pending);
        IsEligible = false;
    }
}
