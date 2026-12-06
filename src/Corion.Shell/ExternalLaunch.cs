using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Corion.Shell;

/// <summary>
/// Links and files handed to Corion by Windows or another app (QA COR-009).
/// Windows starts Corion with <c>--corion-url="%1"</c>; a plain address or
/// file path as the first argument works too.
/// </summary>
internal static class ExternalLaunch
{
    internal const string UrlSwitch = "corion-url";

    /// <summary>Returns a safe address to open, or null. Only web pages and local files are accepted.</summary>
    internal static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim().Trim('"').Trim();
        if (text.Length is 0 or > 8192) return null;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) return uri.AbsoluteUri;
            if (uri.IsFile) return File.Exists(uri.LocalPath) ? uri.AbsoluteUri : null;
            return null;
        }
        try
        {
            if (Path.IsPathFullyQualified(text) && File.Exists(text)) return new Uri(Path.GetFullPath(text)).AbsoluteUri;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { }
        return null;
    }

    /// <summary>The first argument that is not a switch, when it is an address or an existing file.</summary>
    internal static string? FromPositional(IEnumerable<string> arguments) =>
        arguments.Where(argument => !argument.StartsWith('-')).Select(Normalize).FirstOrDefault(url => url is not null);
}

/// <summary>
/// Per-user registration that lists Corion in Windows Settings → Default apps
/// for web links and web files. No administrator rights are needed (HKCU only).
/// </summary>
internal static class DefaultBrowserRegistration
{
    // A separate edition (Corion Early) registers under its own names, so it never
    // takes over the links of an installed Corion 4.x unless the user picks it.
    private static readonly string AppKey = @"Software\Clients\StartMenuInternet\" + AppEdition.Id;
    private static readonly string UrlProgId = AppEdition.Id + "URL";
    private static readonly string FileProgId = AppEdition.Id + "HTML";
    private static readonly string[] Protocols = ["http", "https"];
    private static readonly string[] FileTypes = [".htm", ".html", ".shtml", ".xht", ".xhtml", ".svg", ".pdf", ".webp"];

    private static string Executable => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Corion.exe");

    /// <summary>True when the user chose Corion for web links in Windows (https, then http).</summary>
    internal static bool IsDefault()
    {
        try
        {
            foreach (var protocol in new[] { "https", "http" })
            {
                using var choice = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\{protocol}\UserChoice");
                if (choice?.GetValue("ProgId") is not string progId || !string.Equals(progId, UrlProgId, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    /// <summary>True when Windows already lists this exact Corion.exe.</summary>
    internal static bool IsRegisteredHere()
    {
        using var command = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{UrlProgId}\shell\open\command");
        return command?.GetValue(null) is string value && value.StartsWith(Quote(Executable), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Refreshes the registration when Corion runs from an installed location, so
    /// moving or updating the app never leaves Windows pointing at an old file.
    /// Development builds register only when the user asks (Set as default).
    /// </summary>
    internal static void RefreshIfInstalled()
    {
        try
        {
            var exe = Path.GetFullPath(Executable);
            var installed = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\Programs\",
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\",
            }.Any(root => root.Length > 1 && exe.StartsWith(root, StringComparison.OrdinalIgnoreCase));
            if (installed && !IsRegisteredHere()) Register();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { CrashLog.Write("Default-browser registration refresh failed", error); }
    }

    internal static void Register()
    {
        var exe = Executable;
        var open = Quote(exe) + " --" + ExternalLaunch.UrlSwitch + "=\"%1\"";
        var icon = Quote(exe) + ",0";
        using (var app = Registry.CurrentUser.CreateSubKey(AppKey))
        {
            app.SetValue(null, AppEdition.DisplayName);
            using (var key = app.CreateSubKey("DefaultIcon")) key.SetValue(null, icon);
            using (var key = app.CreateSubKey(@"shell\open\command")) key.SetValue(null, Quote(exe));
            using var capabilities = app.CreateSubKey("Capabilities");
            capabilities.SetValue("ApplicationName", AppEdition.DisplayName);
            capabilities.SetValue("ApplicationDescription", "Corion web browser");
            capabilities.SetValue("ApplicationIcon", icon);
            using (var key = capabilities.CreateSubKey("StartMenu")) key.SetValue("StartMenuInternet", AppEdition.Id);
            using (var key = capabilities.CreateSubKey("URLAssociations")) foreach (var protocol in Protocols) key.SetValue(protocol, UrlProgId);
            using (var key = capabilities.CreateSubKey("FileAssociations")) foreach (var type in FileTypes) key.SetValue(type, FileProgId);
        }
        WriteProgId(UrlProgId, AppEdition.DisplayName + " URL", open, icon, isProtocol: true);
        WriteProgId(FileProgId, AppEdition.DisplayName + " web document", open, icon, isProtocol: false);
        using (var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            registered.SetValue(AppEdition.Id, AppKey + @"\Capabilities");
        // Let Explorer and Settings pick up the new handler without a sign-out.
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private static void WriteProgId(string progId, string name, string open, string icon, bool isProtocol)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{progId}");
        key.SetValue(null, name);
        if (isProtocol) key.SetValue("URL Protocol", string.Empty);
        using (var app = key.CreateSubKey("Application")) { app.SetValue("ApplicationName", AppEdition.DisplayName); app.SetValue("ApplicationIcon", icon); }
        using (var defaultIcon = key.CreateSubKey("DefaultIcon")) defaultIcon.SetValue(null, icon);
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue(null, open);
    }

    private static string Quote(string path) => "\"" + path + "\"";

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
