using CefSharp;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Corion.Shell;

/// <summary>Read-only catalogue of Chromium-owned extension installations.</summary>
internal static class ExtensionSupport
{
    internal const string ManagerAddress = "chrome://extensions/";
    internal const string StoreAddress = "https://chromewebstore.google.com/category/extensions";
    private const int MaximumEntries = 256;
    private const int MaximumManifestBytes = 512 * 1024;

    internal static bool IsManagerPage(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        uri.Scheme == "chrome" && uri.Host == "extensions" && uri.Port == -1 &&
        uri.UserInfo.Length == 0 && uri.AbsolutePath == "/";

    internal static bool IsExtensionId(string? id) =>
        id is { Length: 32 } && id.All(character => character is >= 'a' and <= 'p');

    internal static bool IsExtensionPage(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        uri.Scheme == "chrome-extension" && IsExtensionId(uri.Host) &&
        uri.Port == -1 && uri.UserInfo.Length == 0;

    internal static async Task<IReadOnlyList<InstalledExtension>> ReadInstalledAsync(TabSession session)
    {
        if (session.IsPrivate) throw new InvalidOperationException("Private tabs do not expose normal extensions.");
        var snapshot = await Cef.UIThreadTaskFactory.StartNew(() =>
        {
            if (session.IsDisposed) throw new ObjectDisposedException(nameof(TabSession));
            var context = session.Context;
            if (!context.HasPreference("extensions.settings"))
                throw new InvalidOperationException("Chromium's extension catalogue is not available in this profile.");
            var value = context.GetPreference("extensions.settings");
            if (value is not IDictionary<string, object> entries)
                throw new InvalidOperationException("Chromium returned an unreadable extension catalogue.");
            var result = new List<ExtensionRecord>();
            foreach (var (id, raw) in entries)
            {
                if (result.Count >= MaximumEntries) break;
                if (!IsExtensionId(id) || raw is not IDictionary<string, object> entry) continue;
                var location = Number(entry, "location");
                // Chromium component extensions are runtime infrastructure.
                if (location is 5 or 10) continue;
                var manifest = entry.TryGetValue("manifest", out var manifestValue)
                    ? manifestValue as IDictionary<string, object> : null;
                if (manifest?.ContainsKey("theme") == true || manifest?.ContainsKey("app") == true) continue;
                result.Add(new ExtensionRecord(id, IsDisabled(entry), manifest,
                    Text(entry, "path", 32767), session.CacheDirectory));
            }
            return result;
        }).WaitObservedAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        // Unpacked installs deliberately have no cached manifest in Chromium's
        // preferences. Read their engine-recorded paths off both UI threads.
        return await Task.Run(() => (IReadOnlyList<InstalledExtension>)snapshot
            .Select(ReadManifest).Where(extension => extension is not null).Cast<InstalledExtension>()
            .OrderBy(extension => extension.Name, StringComparer.CurrentCultureIgnoreCase).ToArray())
            .WaitObservedAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
    }

    private sealed record ExtensionRecord(string Id, bool IsDisabled,
        IDictionary<string, object>? Manifest, string InstallationPath, string? CacheDirectory);

    private static InstalledExtension? ReadManifest(ExtensionRecord record)
    {
        var name = string.Empty;
        var version = string.Empty;
        var options = string.Empty;
        var popup = string.Empty;
        var icon = string.Empty;
        var permissions = string.Empty;
        var manifestVersion = -1;
        var directory = InstallationDirectory(record);
        try
        {
            JsonElement root;
            if (record.Manifest is { } manifest) root = JsonSerializer.SerializeToElement(manifest);
            else
            {
                if (directory is null) throw new IOException("The extension directory is unavailable.");
                using var stream = File.Open(Path.Combine(directory, "manifest.json"),
                    FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length is <= 0 or > MaximumManifestBytes) throw new IOException("Manifest size is invalid.");
                var bytes = new byte[(int)stream.Length]; stream.ReadExactly(bytes);
                var offset = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
                using var document = JsonDocument.Parse(bytes.AsMemory(offset), new JsonDocumentOptions
                    { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 64 });
                root = document.RootElement.Clone();
            }
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("theme", out _) || root.TryGetProperty("app", out _)) return null;
                name = JsonText(root, "name", 180); version = JsonText(root, "version", 80);
                options = JsonText(root, "options_page", 2048);
                if (root.TryGetProperty("options_ui", out var optionsUi) && optionsUi.ValueKind == JsonValueKind.Object)
                    options = JsonText(optionsUi, "page", 2048);
                foreach (var actionKey in new[] { "action", "browser_action", "page_action" })
                    if (root.TryGetProperty(actionKey, out var action) && action.ValueKind == JsonValueKind.Object)
                    { popup = JsonText(action, "default_popup", 2048); icon = IconPath(action, "default_icon"); break; }
                if (icon.Length == 0) icon = IconPath(root, "icons");
                if (root.TryGetProperty("manifest_version", out var number) && number.TryGetInt32(out var value))
                    manifestVersion = value;
                if (root.TryGetProperty("permissions", out var declared) && declared.ValueKind == JsonValueKind.Array)
                    permissions = string.Join(", ", declared.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String)
                        .Take(12).Select(p => new string(p.GetString()!.Take(100).Where(c => !char.IsControl(c)).ToArray())));
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or
            JsonException or ArgumentException or NotSupportedException or InvalidOperationException)
        { /* The engine's installed ID remains visible; its manager owns recovery. */ }
        if (name.Length == 0 || name.StartsWith("__MSG_", StringComparison.Ordinal)) name = record.Id;
        return new InstalledExtension(record.Id, name, version, record.IsDisabled, manifestVersion,
            OptionsAddress(record.Id, options), OptionsAddress(record.Id, popup), permissions, ReadIcon(directory, icon));
    }

    private static string IconPath(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var icons)) return string.Empty;
        if (icons.ValueKind == JsonValueKind.String) return JsonText(root, key, 2048);
        if (icons.ValueKind != JsonValueKind.Object) return string.Empty;
        foreach (var size in new[] { "32", "16", "48", "64", "128" })
            if (JsonText(icons, size, 2048) is { Length: > 0 } path) return path;
        return string.Empty;
    }

    private static string? InstallationDirectory(ExtensionRecord record)
    {
        try
        {
            if (Path.IsPathFullyQualified(record.InstallationPath))
                return Path.GetFullPath(record.InstallationPath);
            if (record.InstallationPath.Length == 0 || record.CacheDirectory is null) return null;
            foreach (var basePath in new[] { Path.Combine(record.CacheDirectory, "Extensions"),
                Path.Combine(record.CacheDirectory, "Default", "Extensions") })
            {
                var path = Path.GetFullPath(Path.Combine(basePath, record.InstallationPath));
                if (path.StartsWith(Path.GetFullPath(basePath) + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase) && Directory.Exists(path)) return path;
            }
        }
        catch (Exception failure) when (failure is IOException or ArgumentException or NotSupportedException) { }
        return null;
    }

    private static ImageSource? ReadIcon(string? directory, string icon)
    {
        if (directory is null || icon.Length == 0 || Path.IsPathRooted(icon) || icon.Contains(':')) return null;
        try
        {
            var path = Path.GetFullPath(Path.Combine(directory, icon.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) +
                Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
            // Reject links anywhere in the icon path, including its installation root.
            for (var current = path; current is not null; current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return null;
            using var source = File.OpenRead(path);
            if (source.Length is <= 0 or > 256 * 1024) return null;
            using var memory = new MemoryStream(); source.CopyTo(memory); memory.Position = 0;
            var decoder = BitmapDecoder.Create(memory, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames[0].PixelWidth > 1024 || decoder.Frames[0].PixelHeight > 1024) return null;
            memory.Position = 0;
            var image = new BitmapImage(); image.BeginInit(); image.StreamSource = memory;
            image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = 32; image.EndInit(); image.Freeze();
            return image;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or FileFormatException or InvalidOperationException) { return null; }
    }

    private static string JsonText(JsonElement source, string key, int limit) =>
        source.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? new string(value.GetString()!.Take(limit).Where(character => !char.IsControl(character)).ToArray()) : string.Empty;

    internal static async Task EnableDeveloperModeAsync(TabSession session)
    {
        if (session.IsPrivate) throw new InvalidOperationException("Install extensions in a normal window.");
        await Cef.UIThreadTaskFactory.StartNew(() =>
        {
            if (session.IsDisposed) throw new ObjectDisposedException(nameof(TabSession));
            if (!session.Context.SetPreference("extensions.ui.developer_mode", true, out var error))
                throw new InvalidOperationException("Developer mode could not be enabled: " + error);
        }).WaitObservedAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
    }

    private static string? OptionsAddress(string id, string path)
    {
        if (path.Length == 0 || !Uri.TryCreate(new Uri("chrome-extension://" + id + "/"), path, out var uri) ||
            !IsExtensionPage(uri.AbsoluteUri) || uri.Host != id) return null;
        return uri.AbsoluteUri;
    }

    private static string Text(IDictionary<string, object> source, string key, int limit) =>
        source.TryGetValue(key, out var value) && value is string text
            ? new string(text.Take(limit).Where(character => !char.IsControl(character)).ToArray()) : string.Empty;

    private static bool IsDisabled(IDictionary<string, object> entry) =>
        // Current Chromium stores disable reasons as a list; older profiles
        // may contain the previous integer bit mask. Missing reasons do not
        // prove that a worker is running, so the menu says Installed, not Active.
        entry.TryGetValue("disable_reasons", out var reasons) &&
        (reasons is System.Collections.ICollection { Count: > 0 } ||
         reasons is int and > 0 || reasons is long and > 0);

    private static int Number(IDictionary<string, object> source, string key) =>
        source.TryGetValue(key, out var value) && value is int number ? number :
        source.TryGetValue(key, out value) && value is long large && large is >= int.MinValue and <= int.MaxValue ? (int)large :
        -1;
}

internal sealed record InstalledExtension(string Id, string Name, string Version,
    bool IsDisabled, int ManifestVersion, string? OptionsAddress, string? PopupAddress,
    string Permissions, ImageSource? Icon);
