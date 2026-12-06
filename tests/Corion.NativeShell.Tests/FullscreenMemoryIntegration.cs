using System.IO;
using System.Reflection;
using System.Windows;
using Corion.Shell;

// Real MainWindow: F11 outcomes are remembered for the next launch, and the launch path reopens fullscreen.
// The fixture profile is a temporary folder (ProfilePaths.DataDirectory is redirected by Program), so the
// owner's real profile is never read or written.
internal static class FullscreenMemoryIntegration
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    internal static void Verify(MainWindow window)
    {
        var store = typeof(MainWindow).Assembly.GetType("Corion.Shell.WindowStateStore")!;
        bool Saved() => (bool)store.GetMethod("LoadFullscreen", All, null, Type.EmptyTypes, null)!.Invoke(null, null)!;
        void Save(bool value) => store.GetMethod("SaveFullscreen", All, null, [typeof(bool)], null)!.Invoke(null, [value]);
        bool Fullscreen() => (bool)typeof(MainWindow).GetField("isFullscreen", All)!.GetValue(window)!;
        void Toggle() => typeof(MainWindow).GetMethod("ChangeFullscreen", All)!.Invoke(window, [true]);
        void LeaveIfFullscreen() => typeof(MainWindow).GetMethod("ChangeFullscreen", All)!.Invoke(window, [false]);
        void Reopen() => typeof(MainWindow).GetMethod("RestoreRememberedFullscreen", All)!.Invoke(window, null);
        void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }

        Check(!Fullscreen() && !Saved(), "fullscreen memory starts empty and windowed");

        Toggle();
        Check(Fullscreen() && window.WindowStyle == WindowStyle.None, "F11 enters borderless fullscreen");
        Check(Saved(), "closing in fullscreen would reopen fullscreen: the choice is saved when F11 is pressed");

        // Simulate the next launch while the previous session ended fullscreen: a windowed launch window reopens it.
        Toggle();
        Check(!Fullscreen() && !Saved(), "leaving fullscreen is remembered, so the next launch is windowed");
        Reopen();
        Check(!Fullscreen(), "a windowed save leaves the launch window windowed");

        Save(true);
        Reopen();
        Check(Fullscreen() && window.WindowStyle == WindowStyle.None, "launch reopens fullscreen when it was left fullscreen");
        Check(Saved(), "reopening does not change the remembered choice");
        Reopen();
        Check(Fullscreen(), "reopening twice is harmless");

        // Opening Downloads (and similar) leaves fullscreen; that outcome is what the next launch should follow.
        LeaveIfFullscreen();
        Check(!Fullscreen() && !Saved() && window.WindowStyle != WindowStyle.None, "leaving fullscreen restores the window chrome and is remembered");

        // A damaged state file never forces fullscreen.
        File.WriteAllText((string)store.GetProperty("Path", All)!.GetValue(null)!, "{ not json");
        Reopen();
        Check(!Fullscreen(), "a damaged state file opens windowed");
        Save(false);
    }
}
