using System.IO;
using System.Text.Json;
using CefSharp;
using CefSharp.Wpf.HwndHost;

namespace Corion.Shell;

/// <summary>
/// Lean Chromium switches for 5.0-Chromium (plan phase 1). None of them change how
/// anything looks; they remove background services and helper processes Corion
/// does not use.
///
/// For A/B benchmarks:
///   CORION_ENGINE_FLAGS=off                  no lean switches at all (4.35 behaviour)
///   engine-flags.json next to Corion.exe     replaces the defaults below:
///     { "switches": { "name": "value" }, "disableFeatures": [ ... ], "enableFeatures": [ ... ] }
/// </summary>
internal static class EngineFlags
{
    internal sealed record Set(Dictionary<string, string> Switches, List<string> DisableFeatures, List<string> EnableFeatures);

    internal static Set Defaults() => new(
        new()
        {
            // Google component downloader (Widevine/CRL/etc. updates) never runs.
            ["disable-component-update"] = "",
            // Background pings and reporting Corion has no use for.
            ["no-pings"] = "",
            ["disable-domain-reliability"] = "",
            ["disable-breakpad"] = "",
            // Smaller V8 young generation (4 MB semi-spaces instead of up to 16-32 MB). Fixed test feed, 3 runs
            // each (27 Nov): owned 437 -> 365 MB, page ready 2.29 -> 2.29 s; 1 MB was slower (2.87 s), 2 MB 378 MB.
            ["js-flags"] = "--max-semi-space-size=4",
            // Chromium's updater host. Corion never uses Chromium's component updater, but it still asks
            // update.googleapis.com about its AI model list "on demand" at every start (net-log, 28 Nov).
            // Web Store installs and extension updates use other Google addresses and keep working.
            ["host-resolver-rules"] = "MAP update.googleapis.com ~NOTFOUND",
        },
        new()
        {
            // The empty renderer Chromium keeps ready for the next site: a whole process.
            "SpareRendererForSitePerProcess",
            // Corion has its own translation; no Google translate service.
            "Translate",
            // Google model/hint downloads and Cast discovery.
            "OptimizationHints",
            "OptimizationGuideModelDownloading",
            "MediaRouter",
            "DialMediaRouteProvider",
            "AutofillServerCommunication",
            "InterestFeedContentSuggestions",
            "CertificateTransparencyComponentUpdater",
            // Audio runs inside the browser process instead of its own utility process.
            "AudioServiceOutOfProcess",
            // No unasked connections at start (launch playbook network audit, 28 Nov): Chromium checked
            // www.google.com/async/folae for "AI Mode" and pre-opened a connection to Google, its own
            // default search, though Corion searches with Brave. With these off a 90-second idle start
            // makes no internet connection at all.
            "AimServerEligibilityEnabled",
            "AimServerRequestOnStartupEnabled",
            "AimEnabled",
            "AiModeEligibility",
            "OptimizationGuideManifestBroker",
            "OnDeviceModelBackgroundDownload",
            "OptimizationGuideModelExecution",
            "OnDeviceModelExecution",
            "PreconnectToSearch",
            "PreconnectToSearchWithPrivacyModeEnabled",
            "SearchPrefetchServicePrefetching",
            "LoadingPredictorUseOptimizationGuide",
            "LoadingPredictorPrefetch",
        },
        new()
        {
            // Network service runs inside the browser process instead of its own utility process.
            "NetworkServiceInProcess2",
        });

    internal static Set Resolve(string appDirectory)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("CORION_ENGINE_FLAGS"), "off", StringComparison.OrdinalIgnoreCase))
            return new(new(), new(), new());
        var file = Path.Combine(appDirectory, "engine-flags.json");
        if (!File.Exists(file)) return Defaults();
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            var root = json.RootElement;
            var switches = new Dictionary<string, string>();
            if (root.TryGetProperty("switches", out var s))
                foreach (var p in s.EnumerateObject()) switches[p.Name] = p.Value.GetString() ?? "";
            static List<string> List(JsonElement root, string name) =>
                root.TryGetProperty(name, out var a) ? a.EnumerateArray().Select(e => e.GetString()!).Where(v => !string.IsNullOrWhiteSpace(v)).ToList() : new();
            return new(switches, List(root, "disableFeatures"), List(root, "enableFeatures"));
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException)
        {
            CrashLog.Write("engine-flags.json ignored", details: error.Message);
            return Defaults();
        }
    }

    internal static void Apply(CefSettings settings, Set set)
    {
        var args = settings.CefCommandLineArgs;
        foreach (var (name, value) in set.Switches) args[name] = value;
        Merge(args, "disable-features", set.DisableFeatures);
        Merge(args, "enable-features", set.EnableFeatures);
        // Not a lean switch, so it stays on even with CORION_ENGINE_FLAGS=off or engine-flags.json: the PDF viewer's
        // "Save to Google Drive" button opens Chromium's own sign-in UI, which Corion has no host for, and the
        // browser process hit a CHECK in libcef (Corion-UI issue 109). With the feature off the button is gone.
        Merge(args, "disable-features", ["PdfSaveToDrive"]);
        // Benchmarks only: CORION_DEBUG_PORT=9333 opens the DevTools port so page-load timings can be read
        // the same way as for Chrome. Never set by Corion itself.
        if (int.TryParse(Environment.GetEnvironmentVariable("CORION_DEBUG_PORT"), out var port) && port is > 1024 and < 65536)
            settings.RemoteDebuggingPort = port;
        CrashLog.Write("Engine flags", details: string.Join(" ", args.Select(a => $"--{a.Key}={a.Value}")));
    }

    private static void Merge(IDictionary<string, string> args, string key, List<string> features)
    {
        if (features.Count == 0) return;
        var existing = args.ContainsKey(key) ? args[key].Split(',', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
        args[key] = string.Join(",", existing.Concat(features).Distinct(StringComparer.Ordinal));
    }
}
