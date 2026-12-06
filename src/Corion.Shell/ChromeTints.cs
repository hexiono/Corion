using System.Windows.Media;
using Microsoft.Win32;

namespace Corion.Shell;

/// <summary>Tint colours from Settings → Corion Mods. Mixed into the frame's greys; text and icons keep theirs.</summary>
internal static class ChromeTints
{
    internal static readonly string[] Names = ["none", "river", "moss", "ochre", "clay", "dusk"];
    private static Color? Of(string name) => name switch
    {
        "river" => Color.FromRgb(0x4F, 0x7F, 0xB0), "moss" => Color.FromRgb(0x5E, 0x8F, 0x5A), "ochre" => Color.FromRgb(0xB8, 0x8A, 0x3C),
        "clay" => Color.FromRgb(0xB0, 0x5A, 0x45), "dusk" => Color.FromRgb(0x7D, 0x68, 0xB0), _ => null
    };

    internal static Color Mix(Color color, string tint, bool light)
    {
        if (Of(tint) is not { } wash) return color;
        var amount = light ? .14 : .17;
        byte Blend(byte from, byte to) => (byte)Math.Round(from + (to - from) * amount);
        return Color.FromRgb(Blend(color.R, wash.R), Blend(color.G, wash.G), Blend(color.B, wash.B));
    }
}

/// <summary>The light/dark choice in Windows Settings → Personalisation → Colours (apps).</summary>
internal static class WindowsTheme
{
    internal static bool IsLight
    {
        get
        {
            try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) is int and not 0; }
            catch (Exception error) when (error is System.Security.SecurityException or System.IO.IOException) { return false; }
        }
    }
    internal static string Preset(string darkTheme) => IsLight ? "light" : darkTheme;
}
