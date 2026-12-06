#if DEBUG
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CefSharp;

namespace Corion.Shell;

/// <summary>
/// Debug builds only, with CORION_RENDER_TO: does the things a person would click, from code, and writes down what happened.
/// Uses the local test server on 127.0.0.1:8377. Never activates a window, moves the pointer or sends a key.
/// </summary>
public partial class MainWindow
{
    private static bool testRendering;
    private static byte[]? testSecret;
    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")] private static extern nint TestForeground();
    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")] private static extern uint TestProcess(nint window, out uint process);
    [DllImport("user32.dll", EntryPoint = "GetLastInputInfo")] private static extern bool TestLastInput(ref TestInput info);
    [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")] private static extern bool TestHandBack(nint window);
    private static nint testFrontBefore;
    private struct TestInput { public uint Size, Time; }
    // While checking, nothing in this window may bring itself to the front.
    internal new bool Activate() => testRendering || base.Activate();
    private const string TestHost = "http://127.0.0.1:8377/";

    private async Task RunTestChecks(string folder, List<string> log)
    {
        if (Environment.GetEnvironmentVariable("CORION_RENDER_ONLY") is { } only && only.StartsWith("rules:", StringComparison.Ordinal))
        {
            // Prepares or clears a start-up test: "rules:pin", "rules:ask", "rules:clear".
            var mine = ProfileRules.KeyFor(ProfilePaths.CurrentId);
            if (only == "rules:pin") ProfileRules.SetPin(mine, "2468"); else if (only == "rules:ask") ProfileRules.SetStartup(ProfileRules.Ask); else { ProfileRules.Forget(mine); ProfileRules.SetStartup(ProfileRules.Default); }
            log.Add(only + " pin " + ProfileRules.HasPin(mine) + " startup " + ProfileRules.Startup); return;
        }
        var stop = false;
        void Front(string step)
        {
            TestProcess(TestForeground(), out var owner); var input = new TestInput { Size = 8 }; TestLastInput(ref input);
            // After 200 s without a key or click Windows lets any program come to the front. Give it back; stop if someone is at the PC.
            var idle = unchecked((uint)Environment.TickCount - input.Time); var mine = owner == Environment.ProcessId;
            if (!mine) testFrontBefore = TestForeground(); else { if (testFrontBefore != 0) TestHandBack(testFrontBefore); stop |= idle < 60000 && step != "start"; }
            log.Add((stop ? "!! CORION IN FRONT, checks stopped, after " : mine ? "front handed back after " : "front ok after ") + step + ", last person input " + unchecked((uint)Environment.TickCount - input.Time) + " ms ago");
        }
        var watch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        watch.Tick += (_, _) => { TestProcess(TestForeground(), out var owner); if (owner != Environment.ProcessId) testFrontBefore = TestForeground(); else if (!stop) Front("(watch) " + DateTime.Now.ToString("HH:mm:ss.fff")); };
        watch.Start();
        async Task Step(string name, Func<Task> run)
        {
            if (stop) return; log.Add("-- " + name + " " + DateTime.Now.ToString("HH:mm:ss.fff"));
            try { await run(); } catch (Exception error) { log.Add("ERROR " + name + ": " + error); }
            Front(name); File.WriteAllLines(Path.Combine(folder, "log.txt"), log);
        }
        async Task<BrowserTab> Open(string path, bool vertical = false)
        {
            var tab = AddTab(TestHost + path, select: false, isVertical: vertical)!;
            for (var k = 0; k < 60 && (!tab.InitializationComplete || tab.Browser.IsLoading || tab.Activity?.IsReady != true); k++) await Task.Delay(200);
            await Task.Delay(900); return tab;
        }
        Front("start");
        var made = new List<BrowserTab>();

        if (Environment.GetEnvironmentVariable("CORION_RENDER_ONLY") == "video")
        {
            // The MP4 bar (3 Dec 2026): only a real MP4 that fails to play may offer another browser; a broken link or WebM must not.
            await Step("mp4 bar", async () =>
            {
                foreach (var page in new[] { "mp4", "mp4source", "mp4sourcegone", "mp4untyped", "mp4missing", "mp4untypedgone", "webm", "plain" })
                {
                    var tab = await Open(page); made.Add(tab); SelectTab(tab); await Task.Delay(2500);
                    log.Add(page + " -> reported " + (tab.UnsupportedMediaAddress is not null) + ", bar " + (drmBar?.Visibility == Visibility.Visible ? "shown: " + drmText?.Text + " / " + drmOpen?.Content : "hidden"));
                    if (page == "mp4" && drmBar is { Visibility: Visibility.Visible }) SaveLive(drmBar, Path.Combine(folder, "mp4-bar.png"));
                }
            });
            watch.Stop();
            foreach (var tab in made.Distinct()) if (tabs.Contains(tab) && tab != activeTab) CloseTab(tab);
            return;
        }
        if (Environment.GetEnvironmentVariable("CORION_RENDER_ONLY") == "friend") goto Friend;
        await Step("card vault", async () =>
        {
            var file = Path.Combine(Path.GetTempPath(), "corion-vault-test-" + Guid.NewGuid().ToString("N") + ".bin"); var vault = new CardVault(file);
            try
            {
                log.Add("totp 59 s " + Totp.Code("12345678901234567890"u8.ToArray(), 1) + " (287082)  base32 " + Totp.Base32("Hello!"u8.ToArray()) + " (JBSWY3DPEE)");
                log.Add("luhn " + CardNumbers.IsValid("4242424242424242") + CardNumbers.IsValid("4242424242424241") + " brands " + string.Join(",", new[] { "4242424242424242", "5555555555554444", "378282246310005", "6011111111111117", "3530111333300000" }.Select(CardNumbers.Brand)) + " amex " + CardNumbers.Grouped("378282246310005"));
                var clock = System.Diagnostics.Stopwatch.StartNew(); var salt = CardVault.NewSalt(); var key = CardVault.KeyFromText("stone age password", salt); log.Add("key in " + clock.ElapsedMilliseconds + " ms, 600000 rounds");
                using (var made = vault.Create(CardVault.Password, "Password", salt, key)) { made.Put(new("c1", "Holiday", "Ugh Rockson", "4242424242424242", 4, 2031)); made.Put(new("c2", "Work", "Ugh Rockson", "5555555555554444", 11, 2029)); }
                log.Add("key wiped after use " + key.All(part => part == 0));
                var bytes = File.ReadAllBytes(file); var shown = System.Text.Encoding.UTF8.GetString(bytes) + System.Text.Encoding.Unicode.GetString(bytes); var inner = System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(bytes, "Corion.CardVault.v1"u8.ToArray(), System.Security.Cryptography.DataProtectionScope.CurrentUser));
                log.Add("in the file: number " + shown.Contains("4242424242424242") + "; with the Windows seal off: number " + inner.Contains("4242424242424242") + " name " + inner.Contains("Rockson") + " last four " + inner.Contains("\"4444") + " password " + inner.Contains("stone age"));
                var look = vault.Look(); log.Add("locked view: " + look.Cards + " cards, " + string.Join(",", look.Ways.Select(way => way.Kind)));
                var way = look.Ways[0].Id; string Open(string text) { using var open = vault.Open(way, CardVault.KeyFromText(text, vault.SaltOf(way))); return open is null ? "no" : open.Passed + " " + string.Join(",", open.Cards.Select(card => card.Last4)); }
                log.Add("wrong " + Open("stone age passwore") + "; right " + Open("stone age password"));
                using (var open = vault.Open(way, CardVault.KeyFromText("stone age password", vault.SaltOf(way)))!)
                {
                    var second = CardVault.NewSalt(); open.AddWay(CardVault.Words, "Letter password", second, CardVault.KeyFromText(VaultSetupWindow.Tidy("  Mammoth river  FIRE stone "), second));
                    var secret = Totp.NewSecret(); open.SetAuthenticator(secret, 0); testSecret = secret;
                }
                var words = vault.Look().Ways[1].Id;
                using (var open = vault.Open(words, CardVault.KeyFromText(VaultSetupWindow.Tidy("mammoth river fire stone"), vault.SaltOf(words)))!)
                {
                    string Try(Action run) { try { run(); return "done"; } catch (Exception error) { return error.Message; } }
                    log.Add("second way opens, waits for the code: passed " + open.Passed + "; change before code -> " + Try(() => open.Remove("c1")) + "; wrong code " + open.CheckCode("000000"));
                    var step = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30; var code = Totp.Code(testSecret!, step); log.Add("right code " + open.CheckCode(code) + ", same code again " + open.CheckCode(code)); open.SetAuthenticator(null, 0);
                    open.RemoveWay(way); log.Add("only way -> " + Try(() => open.RemoveWay(words)));
                }
                for (var k = 0; k < 5; k++) _ = vault.Open(words, CardVault.KeyFromText("no" + k, vault.SaltOf(words))); log.Add("after five wrong: wait " + Math.Ceiling(vault.Wait()?.TotalSeconds ?? 0) + " s");
                var tampered = File.ReadAllBytes(file); tampered[^20] ^= 1; File.WriteAllBytes(file, tampered); try { vault.Look(); log.Add("tampered file accepted"); } catch (Exception error) { log.Add("tampered file -> " + error.GetType().Name); }
                log.Add("Windows Hello ready " + await HelloKey.IsReadyAsync());
            }
            finally { File.Delete(file); }
        });

        await Step("card pages", async () =>
        {
            log.Add("Chromium's card saving on: " + await Cef.UIThreadTaskFactory.StartNew(() => activeTab!.Session.Context.HasPreference("autofill.credit_card_enabled") ? activeTab!.Session.Context.GetPreference("autofill.credit_card_enabled") + "" : "no such setting"));
            var card = new SavedCard("c", "", "Ugh Rockson", "4242424242424242", 4, 2031); var home = activeTab!;
            foreach (var path in new[] { "pay", "paysplit", "payselect", "plain" })
            {
                var tab = await Open(path); SelectTab(tab); await Task.Delay(700);
                var result = await tab.Browser.CorionEvaluateAsync(CardPageScripts.Fill("http://127.0.0.1:8377", card), timeout: TimeSpan.FromSeconds(2));
                var read = await tab.Browser.CorionEvaluateAsync("JSON.stringify([...document.querySelectorAll('input,select')].map(e=>e.id+'='+e.value))", timeout: TimeSpan.FromSeconds(2));
                File.AppendAllText(Path.Combine(folder, "pages.txt"), path + Environment.NewLine);
                log.Add("fill " + path + " -> " + result.Result + " " + read.Result);
                if (path is "pay" or "paysplit")
                {
                    testOffer = null; lastCardOffer = default; cardOffersSeen.Clear();
                    var spot = await tab.Browser.CorionEvaluateAsync("(()=>{const r=document.querySelector('button').getBoundingClientRect();return JSON.stringify([r.left+r.width/2,r.top+r.height/2])})()", timeout: TimeSpan.FromSeconds(2));
                    var at = System.Text.Json.JsonSerializer.Deserialize<double[]>((string)spot.Result!)!;
                    using (var client = tab.Browser.GetDevToolsClient()) { await client.Input.DispatchMouseEventAsync(CefSharp.DevTools.Input.DispatchMouseEventType.MousePressed, at[0], at[1], button: CefSharp.DevTools.Input.MouseButton.Left, clickCount: 1).WaitAsync(TimeSpan.FromSeconds(3)); await client.Input.DispatchMouseEventAsync(CefSharp.DevTools.Input.DispatchMouseEventType.MouseReleased, at[0], at[1], button: CefSharp.DevTools.Input.MouseButton.Left, clickCount: 1).WaitAsync(TimeSpan.FromSeconds(3)); }
                    await Task.Delay(900); log.Add("offer after pay on " + path + " -> " + (testOffer is { } offer ? offer.Last4 + " " + offer.Month + "/" + offer.Year + " " + offer.Name : "none"));
                }
                SelectTab(home); CloseTab(tab);
            }
            var wrong = await home.Browser.CorionEvaluateAsync(CardPageScripts.Fill("https://other.example", card), timeout: TimeSpan.FromSeconds(2)); log.Add("fill on another site's address -> " + wrong.Result);
        });

        await Step("page rescue", async () =>
        {
            var tab = AddTab("https://example.com/", select: false)!; await Task.Delay(4500); var versions = new List<long>();
            for (var k = 0; k < 3; k++) { var before = (tab.Browser as TabWebBrowser)!.NativeNavigationVersion; PageEnded(tab.Browser, CefTerminationStatus.AbnormalTermination, 3, "RESULT_CODE_KILLED_BAD_MESSAGE"); await Task.Delay(2600); log.Add("killed " + (k + 1) + " -> level " + PageRescue.Level(tab.Address) + " loaded again " + ((tab.Browser as TabWebBrowser)!.NativeNavigationVersion > before) + " scripts off " + PageRescue.SkipsScripts(tab.Address) + " shield off " + PageRescue.SkipsShield("example.com")); }
            CloseTab(tab);
            PageRescue.Forget("https://example.com/"); // the Shield step below uses example.com too (found 2 Dec)
        });

        await Step("profile rules", () =>
        {
            var key = ProfileRules.KeyFor(ProfilePaths.CurrentId); string Short(string? text) => text ?? "right";
            try
            {
                log.Add("no pin " + ProfileRules.HasPin(key) + " startup " + ProfileRules.Startup);
                ProfileRules.SetPin(key, "1234"); log.Add("pin set " + ProfileRules.HasPin(key) + "; wrong -> " + Short(ProfileRules.Check(key, "9999")) + "; right -> " + Short(ProfileRules.Check(key, "1234")));
                for (var k = 0; k < 5; k++) log.Add("wrong " + (k + 1) + " -> " + Short(ProfileRules.Check(key, "0000"))); log.Add("right while waiting -> " + Short(ProfileRules.Check(key, "1234")));
                log.Add("file readable? " + File.ReadAllText(Path.Combine(ProfilePaths.CorionDirectory, "profile-rules.bin")).Contains("Startup", StringComparison.Ordinal));
                foreach (var limit in ProfileRules.Limits) ProfileRules.SetLimit(key, limit, true);
                log.Add("limits " + string.Join(",", ProfileRules.OffFor(key)));
                log.Add("private tab -> " + (AddTab(isPrivate: true, select: false) is null ? "refused" : "opened") + ", note " + (tabNote?.IsOpen == true));
                var count = application.BrowserWindows.Count; application.NewBrowserWindow(true); log.Add("private window -> " + (application.BrowserWindows.Count == count ? "refused" : "opened"));
                var before = tabs.Count; OpenAiHunting(); OpenExtensionStore(); ShowExtensionManager(); log.Add("hunting, store, manager -> " + (tabs.Count == before ? "refused" : "opened " + (tabs.Count - before)));
                ProfileRules.SetSites(key, "www.example.com\nhttps://news.example.org/x"); log.Add("sites " + string.Join(",", ProfileRules.SitesFor(key)) + " example.com " + ProfileRules.Blocks("https://example.com/a") + " sub " + ProfileRules.Blocks("https://shop.example.com/") + " other " + ProfileRules.Blocks("https://notexample.com/"));
                try { ProfileRules.SetSites(key, "not a site!!"); log.Add("bad site accepted"); } catch (ArgumentException error) { log.Add("bad site -> " + error.Message); }
            }
            finally { ProfileRules.Forget(key); }
            log.Add("forgotten: pin " + ProfileRules.HasPin(key) + " limits " + ProfileRules.OffFor(key).Length);
            return Task.CompletedTask;
        });

        await Step("profile catalogue", async () =>
        {
            string Names() => string.Join(", ", ProfileCatalog.Read().Select(item => item.Name));
            var start = Names(); ProfileCatalog.Create("Rooms test"); var made_ = ProfileCatalog.Read().Single(item => item.Name == "Rooms test");
            ProfileCatalog.Rename(made_.Id, "Rooms test 2"); log.Add("renamed " + Names().Contains("Rooms test 2", StringComparison.Ordinal) + "; taken name -> " + Try(() => ProfileCatalog.Rename(made_.Id, "Default")));
            ProfileRules.SetStartup(made_.Id!); log.Add("startup set " + (ProfileRules.Startup == made_.Id) + ", plain launch goes to it " + (ProfileGate.Resolve([], application)?.LastOrDefault() == "--corion-profile=" + made_.Id) + ", named default stays " + (ProfileGate.Resolve(["--corion-profile=default"], application) is ["--corion-profile=default"]));
            Directory.CreateDirectory(ProfilePaths.DirectoryFor(made_.Id)); File.WriteAllText(Path.Combine(ProfilePaths.DirectoryFor(made_.Id), "note.txt"), "test");
            await Task.Run(() => DeleteProfile(made_.Id!)); log.Add("deleted " + (Names() == start) + ", folder gone " + !Directory.Exists(ProfilePaths.DirectoryFor(made_.Id)) + ", startup back to " + ProfileRules.Startup);
            string Try(Action run) { try { run(); return "accepted"; } catch (Exception error) { return error.Message; } }
        });

        Friend:
        await Step("companion", async () =>
        {
            settings.Update("companion", true); await Task.Delay(1500); log.Add("shown " + (companion is not null) + " " + companion?.ForTest + " active " + companion?.IsActive);
            if (companion is not { } friend) return;
            friend.Touch(); await Task.Delay(300); log.Add("touched " + friend.ForTest);
            friend.TestThrow(2300, 300, 0, 0); log.Add("dropped " + friend.ForTest); await Task.Delay(2600); log.Add("landed " + friend.ForTest + " window bottom " + (int)(Top + ActualHeight));
            friend.TestThrow(2400, 500, 2600, -1400); for (var k = 0; k < 6; k++) { await Task.Delay(220); log.Add(DateTime.Now.ToString("ss.fff") + " steps " + friend.Steps + " avg " + (friend.StepMilliseconds / Math.Max(1, friend.Steps)).ToString("0.0") + " ms, move " + (friend.MoveMilliseconds / Math.Max(1, friend.Moves)).ToString("0.0") + " ms, thrown right " + friend.ForTest + " " + friend.TestBody); }
            await Task.Delay(4500); log.Add("rest " + friend.ForTest);
            friend.TestThrow(2400, 300, -3800, 200); await Task.Delay(700); log.Add("thrown left hard " + friend.ForTest + " " + friend.TestBody); await Task.Delay(5000); log.Add("rest " + friend.ForTest + " window " + (int)Left + ".." + (int)(Left + ActualWidth));
            // Carried to the right quickly and let go while moving, then carried and held still before letting go.
            var carried = System.Diagnostics.Stopwatch.StartNew(); var stepsBefore = friend.Steps; var msBefore = friend.StepMilliseconds;
            for (var k = 0; k < 22; k++) { friend.TestCarry(step => new Point(2200 + step * 22, 500), k); await Task.Delay(15); if (k is 5 or 21) log.Add(DateTime.Now.ToString("ss.fff") + " carry " + k + " " + friend.TestBody); }
            log.Add("carry: 22 hand moves in " + carried.ElapsedMilliseconds + " ms, " + (friend.Steps - stepsBefore) + " frames, " + ((friend.StepMilliseconds - msBefore) / Math.Max(1, friend.Steps - stepsBefore)).ToString("0.0") + " ms a frame");
            SaveLive((FrameworkElement)friend.Content, Path.Combine(folder, "friend-carry.png"));
            friend.TestLetGo(); log.Add("let go moving " + friend.TestBody); await Task.Delay(4500);
            for (var k = 0; k < 14; k++) { friend.TestCarry(step => new Point(2300 + Math.Min(step, 6) * 25, 480), k); await Task.Delay(15); }
            await Task.Delay(350); friend.TestLetGo(); log.Add("let go still " + friend.TestBody); await Task.Delay(3500); log.Add("rest " + friend.ForTest);
            friend.TestAlone(60); log.Add("alone 60 s " + friend.ForTest); friend.TestAlone(200); log.Add("alone 200 s " + friend.ForTest);
            SaveLive((FrameworkElement)friend.Content, Path.Combine(folder, "friend-live.png"));
            friend.Touch(); await Task.Delay(300); log.Add("woken " + friend.ForTest);
            settings.Update("companion", false); await Task.Delay(800); log.Add("sent home " + (companion is null));
        });

        if (Environment.GetEnvironmentVariable("CORION_RENDER_ONLY") == "friend") { watch.Stop(); return; }
        await Step("settings picture", async () =>
        {
            OpenSettingsTab("look"); for (var k = 0; k < 30 && (activeTab!.Browser.IsLoading || !IsSettingsPage(activeTab.Browser.Address)); k++) await Task.Delay(200);
            await Task.Delay(1500); var tab = activeTab!; await CaptureTabPreviewAsync(tab); log.Add("settings picture " + (tab.PreviewImage is not null) + " can " + CanPreviewTab(tab));
            tab.IsHistorySection = true; log.Add("on Search History -> " + CanPreviewTab(tab)); tab.IsHistorySection = false;
        });
        if (Environment.GetEnvironmentVariable("CORION_RENDER_ONLY") == "rooms") { watch.Stop(); return; }
        await Step("sleep", async () =>
        {
            foreach (var delay in new[] { 0, 50, 300 }) foreach (var front in new[] { false, true })
            {
                var home = activeTab!; var clock = System.Diagnostics.Stopwatch.StartNew(); long ready = -1;
                var tab = AddTab(TestHost + "plain?d=" + delay + "&front=" + front, select: front)!; made.Add(tab);
                while (clock.ElapsedMilliseconds < 6000 && (!tab.InitializationComplete || tab.Browser.IsLoading || tab.Activity?.IsReady != true)) { if (ready < 0 && tab.Activity?.IsReady == true) ready = clock.ElapsedMilliseconds; await Task.Delay(10); }
                if (ready < 0) ready = clock.ElapsedMilliseconds; await Task.Delay(600); if (front) SelectTab(home); await Task.Delay(300);
                log.Add("first page, server waits " + delay + " ms, " + (front ? "front" : "background") + ": watcher ready at " + ready + " ms -> " + (await SleepTabNowAsync(tab) ?? "ASLEEP"));
            }
            foreach (var path in new[] { "plain?d=600", "form?d=600", "frame?d=600", "canvas?d=600", "unload?d=600", "cursor?d=600", "cut?d=600" })
            {
                var tab = await Open(path); made.Add(tab);
                if (path.StartsWith("cut")) await Task.Delay(2500);
                var why = await SleepTabNowAsync(tab); log.Add("sleep " + path + " -> " + (why ?? "ASLEEP") + " dormant=" + tab.IsDormant + " label=" + tab.MemoryLabel);
            }
            log.Add("sleep active -> " + await SleepTabNowAsync(activeTab!));
            var pinned = await Open("plain?pinned"); made.Add(pinned); pinned.IsPinned = true; log.Add("sleep pinned -> " + await SleepTabNowAsync(pinned)); pinned.IsPinned = false;
            SavePicture(MakeTabNote("This tab stays awake", "Something is embedded in it (an ad, a video or a sign-in) that could be busy."), Path.Combine(folder, "tabnote.png"));
            ShowTabNote(made[1], "This tab stays awake", "Something was typed or chosen on it that would be lost."); await Task.Delay(400);
            log.Add("note open " + (tabNote?.IsOpen == true)); if (tabNote is { } note) SaveLive((FrameworkElement)note.Child, Path.Combine(folder, "tabnote-live.png"));
            await Task.Delay(5200); log.Add("note closed by itself " + (tabNote is null));
        });

        await Step("sound and strips", async () =>
        {
            foreach (var tab in tabs.Where(tab => tab != activeTab).ToArray()) CloseTab(tab);
            made.Clear(); await Task.Delay(1500);
            var napper = await Open("plain?d=600&napper"); made.Add(napper); log.Add("sleep napper -> " + (await SleepTabNowAsync(napper) ?? "ASLEEP"));
            var sound = await Open("plain?d=600&sound"); made.Add(sound); sound.IsAudioPlaying = true;
            var muted = await Open("plain?d=600&muted"); made.Add(muted); ToggleTabSound(new Button { DataContext = muted }, new RoutedEventArgs(ButtonBase.ClickEvent));
            log.Add("speaker muted " + muted.IsMuted + " label=" + muted.SoundLabel);
            var both = await Open("plain?d=600&mutedasleep"); made.Add(both); log.Add("sleep muted -> " + (await SleepTabNowAsync(both) ?? "ASLEEP")); both.IsMuted = true;
            await Task.Delay(500); SaveLive(TabStrip, Path.Combine(folder, "strip.png"));
            ToggleTabSound(new Button { DataContext = muted }, new RoutedEventArgs(ButtonBase.ClickEvent)); log.Add("speaker again " + muted.IsMuted);
            WakeTab(napper); await Task.Delay(140); SaveLive(TabStrip, Path.Combine(folder, "strip-wake.png")); await Task.Delay(2500);
            log.Add("woken count=" + napper.WakeCount + " dormant=" + napper.IsDormant + " address=" + napper.Browser.Address + " loading=" + napper.Browser.IsLoading);
        });

        await Step("vertical", async () =>
        {
            var one = await Open("plain?d=600&v1", true); made.Add(one); log.Add("sleep vertical -> " + (await SleepTabNowAsync(one) ?? "ASLEEP"));
            var two = await Open("plain?d=600&v2", true); made.Add(two); two.IsAudioPlaying = true;
            var three = await Open("plain?d=600&v3", true); made.Add(three); three.IsMuted = true;
            var four = await Open("plain?d=600&v4", true); made.Add(four); log.Add("sleep vertical pinned later -> " + (await SleepTabNowAsync(four) ?? "ASLEEP")); four.IsPinned = true;
            SetVerticalSidebarOpen(true); await Task.Delay(1200); SaveLive(VerticalSidebar, Path.Combine(folder, "vertical.png"));
            WakeTab(one); await Task.Delay(140); SaveLive(VerticalSidebar, Path.Combine(folder, "vertical-wake.png"));
            four.IsPinned = false; SetVerticalSidebarOpen(false); await Task.Delay(600);
        });

        await Step("extension buttons", () =>
        {
            InstalledExtension Fake(char id, string name) => new(new string(id, 32), name, "1.0", false, 3, "https://x/p.html", null, "tabs", null);
            var rows = new StackPanel(); var status = FlyoutText(""); InstalledExtension[] list = [Fake('a', "A"), Fake('b', "B"), Fake('c', "C"), Fake('d', "D"), Fake('e', "E"), Fake('f', "F"), Fake('g', "G")];
            FillExtensionRows(rows, list, status);
            IEnumerable<Button> Buttons(DependencyObject part) { foreach (var child in LogicalTreeHelper.GetChildren(part).OfType<DependencyObject>()) { if (child is Button button) yield return button; foreach (var deeper in Buttons(child)) yield return deeper; } }
            void Press(string name)
            {
                var button = Buttons(rows).FirstOrDefault(entry => AutomationProperties.GetName(entry) == name);
                if (button is null || !button.IsEnabled) { log.Add("press " + name + " -> " + (button is null ? "no such button" : "greyed out")); return; }
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                string Short(string[] ids) => string.Concat(ids.Select(id => id[0]));
                log.Add("press " + name + " -> pins=" + Short(settings.Current.PinnedExtensions) + " order=" + Short(settings.Current.ExtensionOrder) + " shown=" + string.Concat(OrderedExtensions(list).Select(item => item.Name)) + " toolbar=" + string.Concat(PinnedExtensionToolstrip.Children.OfType<Button>().Select(entry => entry.ToolTip)) + " says=" + status.Text);
            }
            try
            {
                foreach (var name in new[] { "Pin: C", "Pin: A", "Move up: A", "Move up: A", "Move down: A", "Move up: E", "Move down: G", "Unpin: C", "Pin: B", "Pin: C", "Pin: D", "Pin: E", "Pin: F", "Pin: G" }) Press(name);
            }
            finally { settings.Update("pinnedExtensions", Array.Empty<object>()); settings.Update("extensionOrder", Array.Empty<object>()); PinnedExtensionToolstrip.Children.Clear(); }
            return Task.CompletedTask;
        });

        await Step("real extensions", async () => log.Add("installed " + string.Join(", ", (await ExtensionSupport.ReadInstalledAsync(activeTab!.Session)).Select(item => item.Name))));

        await Step("retry that works", async () =>
        {
            DownloadSnapshot[] Ours() => services.Downloads.GetSnapshot(downloadWindowScope, IsPrivateWindow).Where(item => item.FileName.Contains("corion-test-once", StringComparison.Ordinal)).ToArray();
            string State() => string.Join(", ", Ours().Select(item => item.State + " " + item.ReceivedBytes));
            activeTab!.Browser.StartDownload(TestHost + "a/corion-test-once.pdf?s=300000&t=800&once=1");
            for (var k = 0; k < 40 && !Ours().Any(item => item.State is DownloadState.Interrupted or DownloadState.Cancelled); k++) await Task.Delay(250);
            log.Add("first " + State());
            if (Ours().FirstOrDefault(item => item.State is DownloadState.Interrupted or DownloadState.Cancelled) is not { } failed) return;
            using (var web = new System.Net.Http.HttpClient()) await web.GetStringAsync(TestHost + "heal");
            log.Add("retry " + RetryDownload(failed));
            for (var k = 0; k < 40 && !Ours().Any(item => item.State == DownloadState.Complete); k++) await Task.Delay(250);
            log.Add("after " + State() + " files " + string.Join(", ", Ours().Select(item => Path.GetFileName(item.FullPath) + " " + (File.Exists(item.FullPath) ? new FileInfo(item.FullPath).Length : -1))));
            foreach (var item in Ours()) if (Path.GetFileName(item.FullPath).StartsWith("corion-test-once", StringComparison.Ordinal) && File.Exists(item.FullPath)) File.Delete(item.FullPath);
        });

        await Step("shield", async () =>
        {
            var before = protection.Stats.Totals();
            var tab = AddTab("https://example.com/", select: false)!; made.Add(tab); await Task.Delay(5000);
            tab.Browser.ExecuteScriptAsync("for (const u of ['www.google-analytics.com/collect?v=1','ad.doubleclick.net/ddm/x.gif','pagead2.googlesyndication.com/pagead/js/adsbygoogle.js','static.criteo.net/js/ld/ld.js','bat.bing.com/bat.js','connect.facebook.net/en_US/fbevents.js','cdn.taboola.com/libtrc/x/loader.js','www.google-analytics.com/collect?v=2']) new Image().src = 'https://' + u;");
            await Task.Delay(4000);
            const string host = "example.com";
            log.Add("blocked " + string.Join(", ", protection.Stats.Blocked(host, null).Select(entry => entry.Host + " x" + entry.Count)));
            log.Add("totals " + before + " -> " + protection.Stats.Totals());
            FillShieldWall(host, null, true, protection.Stats.Blocked(host, null).Sum(entry => entry.Count)); shieldSwing = -1; shieldWall!.Redraw();
            SavePicture((Border)ShieldPopup.Child, Path.Combine(folder, "shield-real.png"));
            protection.Stats.Save(); var file = ProfilePaths.FilePath("shield-totals.json"); log.Add("saved " + (File.Exists(file) ? File.ReadAllText(file) : "no file"));
            using var again = new ShieldStats(file); log.Add("read back " + again.Totals());
        });

        await Step("weather", async () =>
        {
            log.Add("weather " + (await HomeWeather.ReadAsync("London"))); log.Add("cached " + ReferenceEquals(await HomeWeather.ReadAsync("London"), HomeWeather.Latest));
            log.Add("no such place " + (await HomeWeather.ReadAsync("Zzqxvwk Nowhere") is null));
        });

        await Step("palette", async () =>
        {
            var view = MakeCommandPalette(); var hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            var entries = (IReadOnlyList<LocalSearchItem>)typeof(CommandPaletteWindow).GetField("entries", hidden)!.GetValue(view)!;
            var run = (Func<LocalSearchItem, Task>)typeof(CommandPaletteWindow).GetField("execute", hidden)!.GetValue(view)!;
            log.Add("rows " + string.Join(", ", entries.GroupBy(item => item.Source).Select(group => group.Key + " " + group.Count())));
            IReadOnlyList<LocalSearchItem> Find(string text) => (IReadOnlyList<LocalSearchItem>)typeof(CommandPaletteWindow).GetMethod("WithSuggestions", hidden)!.Invoke(view, [LocalLibrarySearch.Find(entries, text), text])!;
            foreach (var text in new[] { "why is the sky blue?", "shield", "test page", "cave paintings" }) log.Add("find '" + text + "' -> " + string.Join(" | ", Find(text).Take(4).Select(item => item.Source + ": " + item.DisplayTitle)));
            var first = activeTab!; var count = tabs.Count;
            async Task Pick(string what, LocalSearchItem? item) { if (item is null) { log.Add("pick " + what + " -> no row"); return; } await run(item); await Task.Delay(1800); log.Add("pick " + what + " -> " + activeTab!.Address.Split('/').Last() + " tabs " + count + "->" + tabs.Count); }
            await Pick("open tab", Find("test page").FirstOrDefault(item => item.Source == "Open tab"));
            await Pick("settings look", Find("appearance").FirstOrDefault(item => item.Source == "Settings"));
            made.Add(activeTab!);
            // Only ever ask the stand-in: a real agent (Claude Code, Codex, a key) must never get test questions.
            if (Hunting.Default == "ollama") await Pick("ask", Find("why is the sky blue?").FirstOrDefault(item => item.Source == "AI Hunting"));
            else log.Add("pick ask -> skipped, agent is '" + Hunting.Default + "', not the stand-in");
            view.Close(); log.Add("palette let go " + (commandPaletteWindow is null));
            for (var k = 0; k < 30; k++) await Task.Delay(200);
            // The page itself is read through the debug port afterwards.
            SelectTab(first);
        });

        await Step("fire out", async () =>
        {
            application.NewBrowserWindow(true); await Task.Delay(5000);
            var window = application.BrowserWindows.First(entry => entry.IsPrivateWindow); log.Add("private window at " + window.Left + "," + window.Top + " active=" + window.IsActive);
            window.Close(); await Task.Delay(2500);
            var fire = Application.Current.Windows.OfType<FireOutWindow>().FirstOrDefault(entry => entry.IsVisible); log.Add("fire out shown " + (fire is not null) + " at " + fire?.Left + "," + fire?.Top + " active=" + fire?.IsActive);
            if (fire is not null) SaveLive((FrameworkElement)fire.Content, Path.Combine(folder, "fireout-live.png"));
            await Task.Delay(7000); log.Add("fire out gone by itself " + !Application.Current.Windows.OfType<FireOutWindow>().Any(entry => entry.IsVisible));
        });

        watch.Stop();
        foreach (var tab in made.Distinct()) if (tabs.Contains(tab) && tab != activeTab) CloseTab(tab);
    }

    private static void SaveLive(FrameworkElement element, string path)
    {
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen()) { drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 16, 16)), null, new Rect(element.RenderSize)); drawing.DrawRectangle(new VisualBrush(element), null, new Rect(element.RenderSize)); }
        var picture = new RenderTargetBitmap(Math.Max(1, (int)(element.ActualWidth * 1.5)), Math.Max(1, (int)(element.ActualHeight * 1.5)), 144, 144, PixelFormats.Pbgra32);
        picture.Render(visual);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(picture));
        using var file = File.Create(path); png.Save(file);
    }
}
#endif
