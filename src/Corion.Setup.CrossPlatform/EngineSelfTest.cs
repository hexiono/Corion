using System.Security.Cryptography;
using System.Text.Json;

namespace Corion.Setup.CrossPlatform;

/// <summary>
/// Engine checks that run without a display: CorionSetup --engine-self-test.
/// Exercises folder validation, a fresh install, an update that removes old files, a
/// mid-install failure with rollback, reserved-name and hash-mismatch rejection, and
/// crash recovery of an interrupted transaction. All paths stay in a temp directory.
/// </summary>
internal static class EngineSelfTest
{
    public static int Run() => RunCore().GetAwaiter().GetResult();

    private static async Task<int> RunCore()
    {
        var failures = 0;
        void Check(string name, Action test)
        {
            try { test(); Console.WriteLine("PASS " + name); }
            catch (Exception error) { failures++; Console.WriteLine("FAIL " + name + ": " + error.Message); }
        }
        async Task CheckAsync(string name, Func<Task> test)
        {
            try { await test(); Console.WriteLine("PASS " + name); }
            catch (Exception error) { failures++; Console.WriteLine("FAIL " + name + ": " + error.Message); }
        }
        static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

        var root = Path.Combine(Path.GetTempPath(), "CorionSetupSelfTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var payloadDir = Path.Combine(root, "payload");
            Directory.CreateDirectory(payloadDir);
            await WriteAsync(payloadDir, "Corion", "fake-apphost-v1");
            await WriteAsync(payloadDir, "Pages/start.html", "<html>v1</html>");
            await WriteAsync(payloadDir, "lib/libcorion.so", "native-v1");
            var manifestV1 = BuildManifest(payloadDir, "5.0.0", "Corion", "Pages/start.html", "lib/libcorion.so");
            await File.WriteAllTextAsync(Path.Combine(payloadDir, "payload-files.json"), JsonSerializer.Serialize(manifestV1));

            var logPath = Path.Combine(root, "logs", "setup.log");
            var recoveryRoot = Path.Combine(root, "recovery");
            var applicationsDir = Path.Combine(root, "applications");
            var desktopDir = Path.Combine(root, "desktop");
            Directory.CreateDirectory(applicationsDir);
            Directory.CreateDirectory(desktopDir);
            var engine = new SetupEngine(
                SetupArguments.Parse(new[] { "--payload-dir", payloadDir }),
                logPath, recoveryRoot, applicationsDir, desktopDir);
            var target = Path.Combine(root, "install");
            var shortcutsSupported = engine.ShortcutsSupported;
            var shortcutFlag = shortcutsSupported ? "1" : "0";

            Check("folder text rules", () =>
            {
                Assert(engine.CheckFolderText("  ", out _) is not null, "empty folder accepted");
                Assert(engine.CheckFolderText("relative/path", out _) is not null, "relative folder accepted");
                Assert(engine.CheckFolderText(target, out var accepted) is null && accepted == target, "absolute folder rejected: " + target);
                Assert(engine.CheckFolderText(Path.GetPathRoot(target)!, out _) is not null, "system root accepted");
            });

            await CheckAsync("fresh install", async () =>
            {
                await engine.ValidateAsync(target, desktop: true, startMenu: true, CancellationToken.None);
                var reports = new List<EngineProgress>();
                await engine.InstallAsync(target, desktop: true, startMenu: true,
                    new Program.InlineProgress<EngineProgress>(p => reports.Add(p)), CancellationToken.None);
                Assert(await File.ReadAllTextAsync(Path.Combine(target, "Corion")) == "fake-apphost-v1", "Corion content wrong");
                Assert(File.Exists(Path.Combine(target, "Pages", "start.html")), "start.html missing");
                Assert(File.Exists(Path.Combine(target, "lib", "libcorion.so")), "libcorion.so missing");
                var state = await File.ReadAllTextAsync(Path.Combine(target, "install-state.ini"));
                Assert(state.Contains("AppId=Corion") && state.Contains("Version=5.0.0"), "install-state content: " + state);
                Assert(state.Contains("DesktopShortcut=" + shortcutFlag) && state.Contains("StartMenuShortcut=" + shortcutFlag), "shortcut flags wrong");
                var installed = InstalledFiles.Read(Path.Combine(target, "installed-files.json"));
                Assert(installed is { AppId: "Corion" } && installed.Files.Count == 3, "installed-files.json wrong");
                Assert(reports.Count > 0 && reports.Last().Files == reports.Last().Total, "progress did not complete");
                Assert(File.Exists(Path.Combine(applicationsDir, "Corion.desktop")) == shortcutsSupported, "applications shortcut presence wrong");
                Assert(File.Exists(Path.Combine(desktopDir, "Corion.desktop")) == shortcutsSupported, "desktop shortcut presence wrong");
                Assert(File.Exists(logPath), "setup log missing");
            });

            Check("existing install detected", () =>
            {
                var existing = engine.ReadExistingInstall(target);
                Assert(existing.IsUpdate && existing.Version == "5.0.0" && existing.Desktop == shortcutsSupported && existing.StartMenu == shortcutsSupported, "existing install mismatch");
            });

            // Update to 5.0.1: change Corion, drop lib, add helper.dll.
            await WriteAsync(payloadDir, "Corion", "fake-apphost-v2");
            await WriteAsync(payloadDir, "helper.dll", "helper-v2");
            File.Delete(Path.Combine(payloadDir, "lib", "libcorion.so"));
            var manifestV2 = BuildManifest(payloadDir, "5.0.1", "Corion", "Pages/start.html", "helper.dll");
            await File.WriteAllTextAsync(Path.Combine(payloadDir, "payload-files.json"), JsonSerializer.Serialize(manifestV2));

            await CheckAsync("update replaces and removes files", async () =>
            {
                await engine.InstallAsync(target, desktop: true, startMenu: true,
                    new Program.InlineProgress<EngineProgress>(_ => { }), CancellationToken.None);
                Assert(await File.ReadAllTextAsync(Path.Combine(target, "Corion")) == "fake-apphost-v2", "Corion not updated");
                Assert(!File.Exists(Path.Combine(target, "lib", "libcorion.so")), "old payload file not removed");
                Assert(File.Exists(Path.Combine(target, "helper.dll")), "new file missing");
                Assert(InstallState.Read(target).Version == "5.0.1", "install-state version not updated");
            });

            // Mid-install failure: a directory blocks one payload file. Everything must roll back.
            await WriteAsync(payloadDir, "Corion", "fake-apphost-v3");
            await WriteAsync(payloadDir, "Blocker", "blocker-v3");
            var manifestV3 = BuildManifest(payloadDir, "5.0.2", "Corion", "Blocker");
            await File.WriteAllTextAsync(Path.Combine(payloadDir, "payload-files.json"), JsonSerializer.Serialize(manifestV3));
            Directory.CreateDirectory(Path.Combine(target, "Blocker"));

            await CheckAsync("failed install rolls back", async () =>
            {
                try
                {
                    await engine.InstallAsync(target, desktop: true, startMenu: true,
                        new Program.InlineProgress<EngineProgress>(_ => { }), CancellationToken.None);
                    throw new Exception("expected the install to fail");
                }
                catch (SetupException) { }
                Assert(await File.ReadAllTextAsync(Path.Combine(target, "Corion")) == "fake-apphost-v2", "rollback did not restore Corion");
                Assert(await File.ReadAllTextAsync(Path.Combine(target, "helper.dll")) == "helper-v2", "rollback did not restore a removed file");
                Assert(File.Exists(Path.Combine(target, "Pages", "start.html")), "rollback did not restore start.html");
                Assert(InstallState.Read(target).Version == "5.0.1", "rollback did not restore install-state.ini");
            });
            Directory.Delete(Path.Combine(target, "Blocker"));

            Check("reserved payload name rejected", () =>
            {
                var bad = new PayloadManifest(1, "Corion", "9.9.9",
                    new List<PayloadFileEntry> { new("install-state.ini", new string('a', 64), 10) });
                var path = Path.Combine(root, "bad-manifest.json");
                File.WriteAllText(path, JsonSerializer.Serialize(bad));
                try { PayloadManifest.Read(path); }
                catch (InvalidDataException) { return; }
                throw new Exception("expected InvalidDataException");
            });

            await CheckAsync("payload hash mismatch rejected before writing", async () =>
            {
                await WriteAsync(payloadDir, "Corion", "tampered");
                var untouched = Path.Combine(root, "untouched");
                try
                {
                    await engine.ValidateAsync(untouched, desktop: true, startMenu: true, CancellationToken.None);
                    throw new Exception("expected validation to fail");
                }
                catch (SetupException) { }
                Assert(!Directory.Exists(untouched), "the target folder was created");
            });

            await CheckAsync("interrupted transaction is restored on the next install", async () =>
            {
                // Restore the good v2 payload, then simulate a crashed transaction whose
                // backup holds the v2 Corion while the target holds garbage.
                await WriteAsync(payloadDir, "Corion", "fake-apphost-v2");
                File.Delete(Path.Combine(payloadDir, "Blocker"));
                await File.WriteAllTextAsync(Path.Combine(payloadDir, "payload-files.json"), JsonSerializer.Serialize(manifestV2));

                var transaction = Path.Combine(recoveryRoot, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(transaction);
                var oldBytes = await File.ReadAllBytesAsync(Path.Combine(target, "Corion"));
                await File.WriteAllBytesAsync(Path.Combine(transaction, "0.bin"), oldBytes);
                await File.WriteAllTextAsync(Path.Combine(target, "Corion"), "interrupted-garbage");
                var journal = new
                {
                    schema = 1, appId = "Corion", target, phase = "prepared",
                    files = new[] { new { path = Path.Combine(target, "Corion"), backup = "0.bin", present = true } },
                };
                await File.WriteAllTextAsync(Path.Combine(transaction, "transaction.json"), JsonSerializer.Serialize(journal));

                await engine.InstallAsync(target, desktop: true, startMenu: true,
                    new Program.InlineProgress<EngineProgress>(_ => { }), CancellationToken.None);
                Assert(await File.ReadAllTextAsync(Path.Combine(target, "Corion")) == "fake-apphost-v2", "install after recovery failed");
                Assert(!Directory.EnumerateDirectories(recoveryRoot).Any(), "recovery folder not cleaned");
                var log = await File.ReadAllTextAsync(logPath);
                Assert(log.Contains("interrupted"), "recovery was not logged");
            });

            Check("shortcut file content", () =>
            {
                var content = ShortcutService.BuildDesktopFile("Corion", target);
                Assert(content.Contains("Exec=" + Path.Combine(target, "Corion")), "Exec line wrong");
                Assert(content.Contains("Name=Corion"), "Name line wrong");
                var paths = ShortcutService.Paths("Corion", target, desktop: true, startMenu: true, applicationsDir, desktopDir);
                Assert(paths.Count == (shortcutsSupported ? 2 : 0), "expected platform shortcuts");
            });
        }
        finally
        {
            if (failures == 0)
            {
                try { Directory.Delete(root, recursive: true); } catch (IOException) { }
            }
            else Console.WriteLine("temp kept for inspection: " + root);
        }
        Console.WriteLine(failures == 0 ? "ALL PASS" : failures + " FAILURE(S)");
        return failures;
    }

    private static async Task WriteAsync(string directory, string relative, string content)
    {
        var path = Path.Combine(directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
    }

    private static PayloadManifest BuildManifest(string payloadDir, string version, params string[] files) =>
        new(1, "Corion", version, files.Select(file =>
        {
            var bytes = File.ReadAllBytes(Path.Combine(payloadDir, file));
            return new PayloadFileEntry(file.Replace(Path.DirectorySeparatorChar, '/'),
                Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);
        }).ToList());
}
