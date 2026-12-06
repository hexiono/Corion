using System.IO;

namespace Corion.Shell;

internal static class BrowserBootstrap
{
    // Recognize the legacy bootstrap URL in this output folder for existing
    // address/Back guards; never navigate to that local document again.
    private static readonly Uri LegacyPage = new(Path.Combine(AppContext.BaseDirectory, "Pages", "bootstrap.html"));

    internal static bool IsBootstrapAddress(string? address) =>
        string.IsNullOrEmpty(address) || address.Equals("about:blank", StringComparison.OrdinalIgnoreCase) ||
        (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsFile &&
         string.Equals(uri.Host, LegacyPage.Host, StringComparison.OrdinalIgnoreCase) &&
         string.Equals(uri.LocalPath, LegacyPage.LocalPath, StringComparison.OrdinalIgnoreCase));
}
