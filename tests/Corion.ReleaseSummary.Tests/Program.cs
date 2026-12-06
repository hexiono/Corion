using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class Program
{
    private static readonly BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "Corion-release-summary-" + Guid.NewGuid().ToString("N"));
    private static Type summary = null!, store = null!, tracker = null!, dialog = null!;
    private static object New(Type type, params object?[] args) => Activator.CreateInstance(type, Flags, null, args, null)!;
    private static object? Call(object target, string method, params object?[] args) => target.GetType().GetMethod(method, Flags)!.Invoke(target, args);
    private static T Property<T>(object target, string name) => (T)target.GetType().GetProperty(name, Flags)!.GetValue(target)!;
    private static void Check(bool success, string message) { if (!success) throw new Exception(message); }
    private static object Parse(string json, string installed = "3.10")
    {
        using var document = JsonDocument.Parse(json);
        return summary.GetMethod("FromBundled", Flags)!.Invoke(null, [document.RootElement, installed, "Flow & Freedom"])!;
    }
    private static object NewStore(string profile = "default", Action<string>? validate = null) => New(store, Path.Combine(Root, profile, "release-announcements.json"), validate);
    private static object NewTracker(object state) => New(tracker, state);
    private static bool Begin(object state, string version = "3.10.0.0", bool isPrivate = false, bool startup = true, bool ready = true) =>
        (bool)Call(state, "TryBegin", version, isPrivate, startup, ready)!;
    private static bool Seen(object state, string version = "3.10.0.0") => (bool)Call(state, "HasSeen", version)!;
    private static bool Presented(object state, bool actual = true) => (bool)Call(state, "RecordPresented", "3.10.0.0", actual)!;
    private static void Rejected(Action action)
    {
        try { action(); }
        catch (TargetInvocationException error) when (error.InnerException is IOException or JsonException or ArgumentException) { return; }
        throw new Exception("Invalid or failed state was accepted.");
    }

    [STAThread] private static int Main()
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            summary = assembly.GetType("Corion.Shell.ReleaseSummary")!;
            store = assembly.GetType("Corion.Shell.ReleaseAnnouncementStore")!;
            tracker = assembly.GetType("Corion.Shell.ReleaseAnnouncementTracker")!;
            dialog = assembly.GetType("Corion.Shell.ReleaseAnnouncementWindow")!;
            Check(summary is not null && store is not null && tracker is not null && dialog is not null,
                "Structured release summary and native announcement implementation are missing.");

            var full = Parse("""{"schemaVersion":1,"version":"3.10","summary":{"displayVersion":"3.1","newFeatures":["Folder dragging"],"fixes":["Canonical suggestions"],"removed":["Clock version"],"nextPlans":[]},"highlights":["Older milestone"],"limits":["Known limitation"]}""");
            Check(Property<string>(full, "Header") == "The 3.1 Update is Here!", "The required announcement header changed.");
            Check(Property<string>(full, "CurrentBuild") == "3.10 - Flow & Freedom", "Installed build label is inaccurate.");
            Check(Property<string[]>(full, "NewFeatures").SequenceEqual(["Folder dragging"]) &&
                Property<string[]>(full, "Fixes").SequenceEqual(["Canonical suggestions"]) &&
                Property<string[]>(full, "Removed").SequenceEqual(["Clock version"]), "Structured sections mixed or lost content.");
            Check(Property<string[]>(full, "NextPlans").Single() == "No plans yet :( check our GitHub or website for more roadmap plans <3", "Roadmap fallback changed.");
            var legacy = Parse("""{"schemaVersion":1,"version":"3.10","highlights":["Legacy note",4],"limits":["Retained limit"]}""");
            Check(Property<bool>(legacy, "IsAvailable") && Property<string[]>(legacy, "NewFeatures").SequenceEqual(["Legacy note"]), "Older release notes are incompatible.");
            Check(!Property<bool>(Parse("""{"version":"3.02","summary":{"newFeatures":["Stale"]}}"""), "IsAvailable"), "Stale notes were attributed to this build.");
            Check(!Property<bool>(Parse("""{"error":"Missing release file"}"""), "IsAvailable"), "Missing notes appeared complete.");
            var oversized = JsonSerializer.Serialize(new { version = "3.10", summary = new { displayVersion = "9000", newFeatures = Enumerable.Repeat(new string('x', 2000), 100) } });
            var bounded = Parse(oversized);
            Check(Property<string[]>(bounded, "NewFeatures").Length <= 30 && Property<string[]>(bounded, "NewFeatures").All(item => item.Length <= 1200), "Summary text is unbounded.");
            Check(Property<string>(bounded, "DisplayVersion") == "3.10", "Unrelated display version replaced the installed version.");
            Console.WriteLine("PASS: structured, legacy, bounded and missing/stale release summaries.");

            var state = NewTracker(NewStore());
            Check(!Begin(state, isPrivate: true) && !Begin(state, startup: false) && !Begin(state, ready: false), "Private or incomplete startup claimed a dialog.");
            Check(!Directory.Exists(Root), "A suppressed startup wrote local metadata.");
            Check(Begin(state) && !Presented(state, actual: false) && !Seen(NewStore()), "Constructing an unshown dialog marked the build seen.");
            Call(state, "EndPresentation");
            Check(Begin(NewTracker(NewStore())), "An unshown/failed dialog suppressed a later successful launch.");
            Check(!Directory.Exists(Root), "Opening an announcement claim created metadata.");
            Console.WriteLine("PASS: failed startup, unready shell, private-only launch and unshown dialogs create no metadata.");

            state = NewTracker(NewStore()); Check(Begin(state), "First normal build was not eligible.");
            Check(!Begin(state), "Two windows claimed the same modal.");
            Check(Presented(state), "Actual presentation was not acknowledged."); Call(state, "EndPresentation");
            Check(Seen(NewStore()) && !Begin(NewTracker(NewStore())), "Seen version did not survive a store reopen.");
            Check(!Begin(NewTracker(NewStore()), "3.10"), "Equivalent assembly versions repeated the changelog.");
            Check(Begin(NewTracker(NewStore()), "3.11.0.0"), "A new build was suppressed.");
            Check(Begin(NewTracker(NewStore("school"))), "Another profile inherited the default profile acknowledgement.");
            var history = Path.Combine(Root, "default", "history.json"); File.WriteAllText(history, "normal browsing fixture");
            Check(!Begin(NewTracker(NewStore("default")), isPrivate: true) && File.ReadAllText(history) == "normal browsing fixture", "Private launch touched normal browsing data.");
            Console.WriteLine("PASS: actual display persists once per version, serializes windows and remains isolated per profile.");

            var corruptPath = Path.Combine(Root, "corrupt", "release-announcements.json"); Directory.CreateDirectory(Path.GetDirectoryName(corruptPath)!);
            File.WriteAllText(corruptPath, "{broken"); var original = File.ReadAllBytes(corruptPath);
            Rejected(() => Seen(NewStore("corrupt"))); Rejected(() => Call(NewStore("corrupt"), "MarkSeen", "3.10.0.0"));
            Check(original.SequenceEqual(File.ReadAllBytes(corruptPath)), "Corrupt state was overwritten.");
            var before = File.ReadAllBytes(Path.Combine(Root, "default", "release-announcements.json"));
            var validations = 0;
            var failing = NewStore("default", _ => { if (++validations >= 3) throw new IOException("fixture rename validation failed"); });
            Rejected(() => Call(failing, "MarkSeen", "3.11.0.0"));
            Check(before.SequenceEqual(File.ReadAllBytes(Path.Combine(Root, "default", "release-announcements.json"))) &&
                Directory.GetFiles(Path.Combine(Root, "default"), "*.tmp").Length == 0, "Failed atomic save damaged state or left a temporary file.");
            Console.WriteLine("PASS: corrupt state is preserved and failed atomic saves retain original bytes.");

            NativeModal(full);
            Console.WriteLine("5/5 release summary groups passed."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine("FAIL: " + error); return 1; }
        finally { if (Directory.Exists(Root)) Directory.Delete(Root, true); }
    }

    private static void NativeModal(object model)
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var owner = new Window { Width = 920, Height = 760, ShowInTaskbar = false, Background = Brushes.Black };
        owner.Resources["ChromePanel"] = new SolidColorBrush(Color.FromRgb(24, 24, 24));
        owner.Resources["ChromeText"] = Brushes.WhiteSmoke; owner.Resources["ChromeMutedText"] = Brushes.LightGray;
        owner.Show();
        var window = (Window)New(dialog, owner, model);
        Check(!Property<bool>(window, "WasPresented"), "Native modal was marked before a render.");
        var state = NewTracker(NewStore("native")); Check(Begin(state), "Native fixture could not claim the version.");
        window.ContentRendered += (_, _) =>
        {
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                try
                {
                    Check(Property<bool>(window, "WasPresented"), "Native modal did not acknowledge its real first frame.");
                    Check(Presented(state), "ContentRendered did not produce durable acknowledgement.");
                    var labels = Descendants(window).OfType<TextBlock>().Select(text => text.Text).ToArray();
                    foreach (var title in new[] { "The 3.1 Update is Here!", "Here is what’s new", "Here is what we fixed", "Here is what we removed", "Here is our plan for the next update" })
                        Check(labels.Contains(title), "Native changelog section missing: " + title);
                    Check(Descendants(window).OfType<ScrollViewer>().Any(view => view.VerticalScrollBarVisibility == ScrollBarVisibility.Auto), "Native notes cannot scroll.");
                    Directory.CreateDirectory("obj/release-summary-check");
                    Save(window, "obj/release-summary-check/native-740.png");
                    window.Width = 420; window.Height = 400; window.UpdateLayout();
                    Save(window, "obj/release-summary-check/native-420.png");
                }
                finally { window.Close(); }
            }));
        };
        try { window.ShowDialog(); } finally { owner.Close(); }
        Check(Seen(NewStore("native")), "Native acknowledgement was not durable.");
        Console.WriteLine("PASS: real WPF ContentRendered acknowledgement, exact copy, scrolling and compact native layout.");
    }
    private static void Save(FrameworkElement target, string path)
    {
        target.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(target.ActualWidth), (int)Math.Ceiling(target.ActualHeight), 96, 96, PixelFormats.Pbgra32); bitmap.Render(target);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap)); using var output = File.Create(path); png.Save(output);
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject node)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
        { var child = VisualTreeHelper.GetChild(node, index); yield return child; foreach (var nested in Descendants(child)) yield return nested; }
    }
}
