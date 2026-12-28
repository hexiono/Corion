using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Corion.Shell;

namespace Corion.Updater.CrossPlatform;

/// <summary>
/// Engine checks that run without a display: CorionUpdater --engine-self-test.
/// Covers the signed-manifest reader (with a throwaway test key, never the production
/// path), the shared hash verification, install-state parsing, the single-instance guard,
/// and — on Linux — the full check, download, verify and install flow for zip and tar.gz
/// packages, plus tampered and wrong-version package rejection. All paths stay in temp.
/// </summary>
internal static class EngineSelfTest
{
    public static Task<int> RunAsync() => RunCoreAsync();

    private static async Task<int> RunCoreAsync()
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

        Check("display version", () =>
        {
            Assert(UpdaterTarget.Display(new Version(5, 0, 0)) == "5.0", "5.0.0 formatted wrong");
            Assert(UpdaterTarget.Display(new Version(5, 0, 1)) == "5.0.1", "5.0.1 formatted wrong");
            Assert(UpdaterTarget.Display(new Version(4, 12, 3)) == "4.12.3", "4.12.3 formatted wrong");
        });

        var root = Path.Combine(Path.GetTempPath(), "CorionUpdaterSelfTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // ---------- install-state parsing, managed location, channel ----------
            var stateDir = Path.Combine(root, "state");
            Directory.CreateDirectory(stateDir);
            await File.WriteAllTextAsync(Path.Combine(stateDir, "install-state.ini"),
                "[Corion]\nAppId=Corion\nVersion=5.0.0\nDesktopShortcut=1\nStartMenuShortcut=1\n");
            Check("read install state", () =>
            {
                var state = UpdaterTarget.ReadInstallState(stateDir);
                Assert(state.AppId == "Corion" && state.Version == new Version(5, 0, 0), "state mismatch");
            });
            Check("managed location", () =>
            {
                var local = Path.Combine(root, "local");
                Assert(UpdaterTarget.IsManagedLocation(Path.Combine(local, "Programs", "Corion"), "Corion", local), "expected managed");
                Assert(!UpdaterTarget.IsManagedLocation(Path.Combine(root, "elsewhere"), "Corion", local), "expected unmanaged");
            });
            Check("channel default, preview and fallback", () =>
            {
                var updates = Path.Combine(root, "updates");
                Directory.CreateDirectory(updates);
                Assert(UpdaterTarget.ReadChannel(updates) == "stable", "expected stable default");
                File.WriteAllText(Path.Combine(updates, "preferences.json"), "{\"Channel\":\"preview\"}");
                Assert(UpdaterTarget.ReadChannel(updates) == "preview", "expected preview");
                File.WriteAllText(Path.Combine(updates, "preferences.json"), "not json");
                Assert(UpdaterTarget.ReadChannel(updates) == "stable", "expected fallback to stable");
            });
            Check("missing install state rejected", () =>
            {
                try { UpdaterTarget.ReadInstallState(Path.Combine(root, "missing")); }
                catch (InvalidDataException) { return; }
                throw new Exception("expected InvalidDataException");
            });

            // ---------- signed manifest reader ----------
            using var rsa = RSA.Create(3072);
            var publicPem = rsa.ExportSubjectPublicKeyInfoPem();
            using var otherRsa = RSA.Create(3072);
            var endpoint = new Uri("https://corion.space/updates/stable.json");
            var packageUrl = OperatingSystem.IsWindows()
                ? "https://corion.space/files/Corion-5.0.1-win-x64-setup.exe"
                : "https://corion.space/files/Corion-5.0.1-linux-x64.zip";
            var wrongExtensionUrl = OperatingSystem.IsWindows()
                ? "https://corion.space/files/Corion-5.0.1-linux-x64.zip"
                : "https://corion.space/files/Corion-5.0.1-win-x64-setup.exe";
            var sha = new string('a', 64);

            byte[] SignManifest(string channel, string version, string url, long length, string sha256,
                DateTimeOffset expires, RSA? signingKey = null)
            {
                var payload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    Schema = 1, Channel = channel, Version = version, ExpiresUtc = expires,
                    Url = url, ByteLength = length, Sha256 = sha256,
                });
                var key = signingKey ?? rsa;
                var signature = key.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
                return JsonSerializer.SerializeToUtf8Bytes(new
                { Payload = Convert.ToBase64String(payload), Signature = Convert.ToBase64String(signature) });
            }
            void ExpectInvalid(byte[] bytes, string name)
            {
                try { ReleaseManifest.Read(bytes, publicPem, endpoint, "stable", new Version(5, 0, 0)); }
                catch (InvalidDataException) { return; }
                catch (CryptographicException) { return; }
                throw new Exception(name + ": expected rejection");
            }

            Check("reader accepts a valid signed manifest", () =>
            {
                var manifest = ReleaseManifest.Read(
                    SignManifest("stable", "5.0.1", packageUrl, 1234, sha, DateTimeOffset.UtcNow.AddDays(7)),
                    publicPem, endpoint, "stable", new Version(5, 0, 0));
                Assert(manifest.Version == "5.0.1" && manifest.ByteLength == 1234 && manifest.Sha256 == sha, "manifest fields wrong");
            });
            Check("reader rejects a bad signature", () =>
            {
                try
                {
                    ReleaseManifest.Read(
                        SignManifest("stable", "5.0.1", packageUrl, 1234, sha, DateTimeOffset.UtcNow.AddDays(7), otherRsa),
                        publicPem, endpoint, "stable", new Version(5, 0, 0));
                }
                catch (CryptographicException) { return; }
                throw new Exception("expected CryptographicException");
            });
            Check("reader rejects out-of-bounds manifests", () =>
            {
                ExpectInvalid(SignManifest("stable", "5.0.1", "http://corion.space/files/p.zip", 1234, sha, DateTimeOffset.UtcNow.AddDays(7)), "http package url");
                ExpectInvalid(SignManifest("preview", "5.0.1", packageUrl, 1234, sha, DateTimeOffset.UtcNow.AddDays(7)), "wrong channel");
                ExpectInvalid(SignManifest("stable", "5.0.1", packageUrl, 1234, sha, DateTimeOffset.UtcNow.AddDays(-1)), "expired");
                ExpectInvalid(SignManifest("stable", "5.0.1", packageUrl, 1234, sha, DateTimeOffset.UtcNow.AddDays(30)), "expiry too far");
                ExpectInvalid(SignManifest("stable", "4.9.0", packageUrl, 1234, sha, DateTimeOffset.UtcNow.AddDays(7)), "older than current");
                ExpectInvalid(SignManifest("stable", "5.0.1", "https://evil.example/files/p.zip", 1234, sha, DateTimeOffset.UtcNow.AddDays(7)), "different authority");
                ExpectInvalid(SignManifest("stable", "5.0.1", wrongExtensionUrl, 1234, sha, DateTimeOffset.UtcNow.AddDays(7)), "wrong package extension");
                ExpectInvalid(SignManifest("stable", "5.0.1", packageUrl, 0, sha, DateTimeOffset.UtcNow.AddDays(7)), "zero size");
                ExpectInvalid(SignManifest("stable", "5.0.1", packageUrl, 1234, "xyz", DateTimeOffset.UtcNow.AddDays(7)), "bad sha256");
                ExpectInvalid(new byte[70 * 1024], "oversized manifest");
                ExpectInvalid(Encoding.UTF8.GetBytes("not json"), "malformed json");
            });

            // ---------- shared hash verification (AutomaticUpdateSecurity) ----------
            await CheckAsync("shared hash verification", async () =>
            {
                var file = Path.Combine(root, "hash.bin");
                var bytes = Encoding.UTF8.GetBytes("corion-payload");
                await File.WriteAllBytesAsync(file, bytes);
                var manifest = new AutomaticUpdateManifest(1, "stable", "5.0.1", DateTimeOffset.UtcNow.AddDays(1),
                    packageUrl, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
                await AutomaticUpdateSecurity.VerifyHashAsync(file, manifest, CancellationToken.None);
                var bad = manifest with { Sha256 = new string('b', 64) };
                try { await AutomaticUpdateSecurity.VerifyHashAsync(file, bad, CancellationToken.None); }
                catch (CryptographicException) { return; }
                throw new Exception("expected CryptographicException");
            });

            // ---------- single instance ----------
            Check("single instance guard", () =>
            {
                var first = SingleInstance.TryAcquire("CorionSelfTest");
                Assert(first is not null, "first acquire failed");
                var second = SingleInstance.TryAcquire("CorionSelfTest");
                Assert(second is null, "second acquire should have failed");
                first!.Dispose();
                var third = SingleInstance.TryAcquire("CorionSelfTest");
                Assert(third is not null, "reacquire after dispose failed");
                third!.Dispose();
                Console.WriteLine("      single-instance mechanism: " + (first.UsesMutex ? "named mutex" : "lock file"));
            });

            // ---------- end-to-end engine flow ----------
            if (!OperatingSystem.IsWindows())
            {
                await CheckAsync("check, download and install a zip package", () => RunFlowCaseAsync(root, ".zip"));
                await CheckAsync("check, download and install a tar.gz package", () => RunFlowCaseAsync(root, ".tar.gz"));
                await CheckAsync("tampered package rejected, install unchanged", () => RunTamperCaseAsync(root));
                await CheckAsync("wrong-version package rejected before the swap", () => RunWrongVersionCaseAsync(root));
                await CheckAsync("preview mode check", async () =>
                {
                    var previewArgs = UpdaterArguments.Parse(new[] { "--preview" });
                    using var previewEngine = new UpdaterEngine(UpdaterEngine.PreviewTarget, previewArgs);
                    var found = await previewEngine.CheckAsync(CancellationToken.None);
                    Assert(found is not null && found.Version == "5.0.1", "preview manifest wrong");
                    Assert(previewEngine.Preview, "preview flag wrong");
                });
            }
            else Console.WriteLine("SKIP package flow tests on Windows (the Windows path runs the verified setup /S /D=).");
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

    // ---------- flow cases ----------

    private static async Task RunFlowCaseAsync(string root, string extension)
    {
        var caseRoot = Path.Combine(root, "flow" + extension.Replace(".", "-"));
        Directory.CreateDirectory(caseRoot);
        var installDir = Path.Combine(caseRoot, "install");
        Directory.CreateDirectory(installDir);
        var updatesDir = Path.Combine(caseRoot, "updates");
        await File.WriteAllTextAsync(Path.Combine(installDir, "Corion"), "old-apphost");
        await File.WriteAllTextAsync(Path.Combine(installDir, "old-only.dll"), "old");
        await File.WriteAllTextAsync(Path.Combine(installDir, "install-state.ini"), "[Corion]\nAppId=Corion\nVersion=5.0.0\n");

        var staging = Path.Combine(caseRoot, "staging");
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(staging, "Corion"), "new-apphost");
        await File.WriteAllTextAsync(Path.Combine(staging, "new-file.dll"), "new");
        await File.WriteAllTextAsync(Path.Combine(staging, "install-state.ini"), "[Corion]\nAppId=Corion\nVersion=5.0.1\n");

        var packagePath = Path.Combine(caseRoot, "package" + extension);
        if (extension == ".zip") ZipFile.CreateFromDirectory(staging, packagePath);
        else CreateTarGz(staging, packagePath);
        var packageBytes = await File.ReadAllBytesAsync(packagePath);
        var feedBytes = SignForTest("stable", "5.0.1",
            "https://corion.space/files/Corion-5.0.1-linux-x64" + extension,
            packageBytes.Length, Convert.ToHexString(SHA256.HashData(packageBytes)));
        var feedPath = Path.Combine(caseRoot, "feed.json");
        await File.WriteAllBytesAsync(feedPath, feedBytes);

        var args = UpdaterArguments.Parse(new[] { "--test-feed", feedPath, "--test-package", packagePath });
        var target = new UpdaterTarget
        {
            InstallDirectory = installDir, AppId = "Corion", AppName = "Corion",
            Current = new Version(5, 0, 0), Channel = "stable",
            Feed = new Uri("https://corion.space/updates/stable.json"), UpdatesDirectory = updatesDir,
        };
        using var engine = new UpdaterEngine(target, args, GetTestPublicKeyPem());
        var manifest = await engine.CheckAsync(CancellationToken.None);
        Assert(manifest is not null && manifest.Version == "5.0.1", "expected update 5.0.1");
        var downloaded = await engine.DownloadAsync(manifest!, new InlineProgress<(long Done, long Total)>(_ => { }), CancellationToken.None);
        Assert(File.Exists(downloaded), "download missing");
        await engine.InstallAsync(downloaded, manifest!, CancellationToken.None);
        Assert(await File.ReadAllTextAsync(Path.Combine(installDir, "Corion")) == "new-apphost", "app host not updated");
        Assert(!File.Exists(Path.Combine(installDir, "old-only.dll")), "old file should be gone after the swap");
        Assert((await File.ReadAllTextAsync(Path.Combine(installDir, "install-state.ini"))).Contains("Version=5.0.1"), "state version not updated");
        Assert(File.Exists(engine.LastResultPath), "last-result.txt missing");
        Assert(!Directory.EnumerateDirectories(updatesDir, "backup-*").Any(), "backup folder not cleaned");
        Assert(!Directory.EnumerateDirectories(updatesDir, "staging-*").Any(), "staging folder not cleaned");
    }

    private static async Task RunTamperCaseAsync(string root)
    {
        var caseRoot = Path.Combine(root, "tamper");
        Directory.CreateDirectory(caseRoot);
        var installDir = Path.Combine(caseRoot, "install");
        Directory.CreateDirectory(installDir);
        await File.WriteAllTextAsync(Path.Combine(installDir, "Corion"), "old-apphost");
        await File.WriteAllTextAsync(Path.Combine(installDir, "install-state.ini"), "[Corion]\nAppId=Corion\nVersion=5.0.0\n");
        var (packagePath, feedPath) = await BuildCasePackageAsync(caseRoot, "5.0.1");

        var args = UpdaterArguments.Parse(new[] { "--test-feed", feedPath, "--test-package", packagePath });
        var target = new UpdaterTarget
        {
            InstallDirectory = installDir, AppId = "Corion", AppName = "Corion",
            Current = new Version(5, 0, 0), Channel = "stable",
            Feed = new Uri("https://corion.space/updates/stable.json"), UpdatesDirectory = Path.Combine(caseRoot, "updates"),
        };
        using var engine = new UpdaterEngine(target, args, GetTestPublicKeyPem());
        var manifest = await engine.CheckAsync(CancellationToken.None);
        Assert(manifest is not null, "expected an update");
        var downloaded = await engine.DownloadAsync(manifest!, new InlineProgress<(long Done, long Total)>(_ => { }), CancellationToken.None);
        // Flip a byte after the download: the install must re-verify the hash and refuse.
        var bytes = await File.ReadAllBytesAsync(downloaded);
        bytes[0] ^= 0xFF;
        await File.WriteAllBytesAsync(downloaded, bytes);
        try { await engine.InstallAsync(downloaded, manifest!, CancellationToken.None); }
        catch (CryptographicException)
        {
            Assert(await File.ReadAllTextAsync(Path.Combine(installDir, "Corion")) == "old-apphost", "install changed after tampering");
            return;
        }
        throw new Exception("expected CryptographicException");
    }

    private static async Task RunWrongVersionCaseAsync(string root)
    {
        var caseRoot = Path.Combine(root, "wrongversion");
        Directory.CreateDirectory(caseRoot);
        var installDir = Path.Combine(caseRoot, "install");
        Directory.CreateDirectory(installDir);
        await File.WriteAllTextAsync(Path.Combine(installDir, "Corion"), "old-apphost");
        await File.WriteAllTextAsync(Path.Combine(installDir, "install-state.ini"), "[Corion]\nAppId=Corion\nVersion=5.0.0\n");

        // The package says 9.9.9 while the signed manifest promises 5.0.1.
        var staging = Path.Combine(caseRoot, "staging");
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(staging, "Corion"), "new-apphost");
        await File.WriteAllTextAsync(Path.Combine(staging, "install-state.ini"), "[Corion]\nAppId=Corion\nVersion=9.9.9\n");
        var packagePath = Path.Combine(caseRoot, "package.zip");
        ZipFile.CreateFromDirectory(staging, packagePath);
        var packageBytes = await File.ReadAllBytesAsync(packagePath);
        var feedBytes = SignForTest("stable", "5.0.1", "https://corion.space/files/Corion-5.0.1-linux-x64.zip",
            packageBytes.Length, Convert.ToHexString(SHA256.HashData(packageBytes)));
        var feedPath = Path.Combine(caseRoot, "feed.json");
        await File.WriteAllBytesAsync(feedPath, feedBytes);

        var args = UpdaterArguments.Parse(new[] { "--test-feed", feedPath, "--test-package", packagePath });
        var target = new UpdaterTarget
        {
            InstallDirectory = installDir, AppId = "Corion", AppName = "Corion",
            Current = new Version(5, 0, 0), Channel = "stable",
            Feed = new Uri("https://corion.space/updates/stable.json"), UpdatesDirectory = Path.Combine(caseRoot, "updates"),
        };
        using var engine = new UpdaterEngine(target, args, GetTestPublicKeyPem());
        var manifest = await engine.CheckAsync(CancellationToken.None);
        Assert(manifest is not null, "expected an update");
        var downloaded = await engine.DownloadAsync(manifest!, new InlineProgress<(long Done, long Total)>(_ => { }), CancellationToken.None);
        try { await engine.InstallAsync(downloaded, manifest!, CancellationToken.None); }
        catch (InvalidDataException)
        {
            Assert(await File.ReadAllTextAsync(Path.Combine(installDir, "Corion")) == "old-apphost", "install changed for a wrong-version package");
            return;
        }
        throw new Exception("expected InvalidDataException");
    }

    private static async Task<(string PackagePath, string FeedPath)> BuildCasePackageAsync(string caseRoot, string version)
    {
        var staging = Path.Combine(caseRoot, "staging");
        Directory.CreateDirectory(staging);
        await File.WriteAllTextAsync(Path.Combine(staging, "Corion"), "new-apphost");
        await File.WriteAllTextAsync(Path.Combine(staging, "install-state.ini"), "[Corion]\nAppId=Corion\nVersion=" + version + "\n");
        var packagePath = Path.Combine(caseRoot, "package.zip");
        ZipFile.CreateFromDirectory(staging, packagePath);
        var packageBytes = await File.ReadAllBytesAsync(packagePath);
        var feedBytes = SignForTest("stable", version, "https://corion.space/files/Corion-" + version + "-linux-x64.zip",
            packageBytes.Length, Convert.ToHexString(SHA256.HashData(packageBytes)));
        var feedPath = Path.Combine(caseRoot, "feed.json");
        await File.WriteAllBytesAsync(feedPath, feedBytes);
        return (packagePath, feedPath);
    }

    // ---------- test-key signing (throwaway key, only for these in-process checks) ----------

    private static RSA? _testKey;
    private static string? _testPublicKeyPem;

    private static RSA GetTestKey() => _testKey ??= RSA.Create(3072);

    private static string GetTestPublicKeyPem() => _testPublicKeyPem ??= GetTestKey().ExportSubjectPublicKeyInfoPem();

    private static byte[] SignForTest(string channel, string version, string url, long length, string sha256)
    {
        var key = GetTestKey();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Schema = 1, Channel = channel, Version = version, ExpiresUtc = DateTimeOffset.UtcNow.AddDays(7),
            Url = url, ByteLength = length, Sha256 = sha256,
        });
        var signature = key.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        return JsonSerializer.SerializeToUtf8Bytes(new
        { Payload = Convert.ToBase64String(payload), Signature = Convert.ToBase64String(signature) });
    }

    private static void CreateTarGz(string staging, string packagePath)
    {
        using var file = File.Create(packagePath);
        using var gzip = new GZipStream(file, CompressionLevel.Optimal);
        using var writer = new TarWriter(gzip);
        foreach (var path in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
            writer.WriteEntry(path, Path.GetRelativePath(staging, path).Replace('\\', '/'));
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;
        public InlineProgress(Action<T> action) => _action = action;
        public void Report(T value) => _action(value);
    }
}
