namespace Corion.Platform;

/// <summary>Creates the platform adapter for the current operating system.</summary>
public static class PlatformServices
{
    public static IPlatformServices Create()
    {
        if (OperatingSystem.IsLinux())
            return new LinuxPlatformAdapter();
        if (OperatingSystem.IsWindows())
            return new WindowsPlatformAdapter();

        throw new PlatformNotSupportedException("Corion platform services currently support only Linux and Windows.");
    }
}
