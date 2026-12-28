using System.ComponentModel;
using System.Diagnostics;
#if CORION_WINDOWS
using Microsoft.Toolkit.Uwp.Notifications;
#endif

namespace Corion.Platform;

internal sealed class WindowsPlatformAdapter : IPlatformServices
{
    public WindowsPlatformAdapter()
        : this(
            GetDirectory(Environment.SpecialFolder.ApplicationData),
            GetDirectory(Environment.SpecialFolder.LocalApplicationData),
            GetDirectory(Environment.SpecialFolder.LocalApplicationData))
    {
    }

    internal WindowsPlatformAdapter(string configDirectory, string dataDirectory, string cacheDirectory)
    {
        ConfigDirectory = configDirectory;
        DataDirectory = dataDirectory;
        CacheDirectory = cacheDirectory;
    }

    public string ConfigDirectory { get; }
    public string DataDirectory { get; }
    public string CacheDirectory { get; }

    public Task NotifyAsync(string title, string message, CancellationToken cancellationToken = default)
    {
        PlatformServiceValidation.Notification(title, message);
        cancellationToken.ThrowIfCancellationRequested();
#if CORION_WINDOWS
        try
        {
            new ToastContentBuilder()
                .AddText(title.Length > 200 ? title[..200] : title)
                .AddText(message.Length > 400 ? message[..400] : message)
                .Show(toast => toast.Group = "Corion");
            return Task.CompletedTask;
        }
        catch (Exception error)
        {
            throw new InvalidOperationException("Windows notification unavailable: " + error.Message, error);
        }
#else
        throw new PlatformNotSupportedException("Windows toast notifications are unavailable in this build.");
#endif
    }

    public Task OpenUriAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        PlatformServiceValidation.ExternalUri(uri);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            if (process is null)
                throw new InvalidOperationException($"The desktop could not open '{uri.AbsoluteUri}'.");
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            throw new InvalidOperationException($"The desktop could not open '{uri.AbsoluteUri}'.", error);
        }

        return Task.CompletedTask;
    }

    private static string GetDirectory(Environment.SpecialFolder folder)
    {
        var path = Environment.GetFolderPath(folder);
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException($"The Windows special folder '{folder}' is unavailable.");
        return Path.Combine(path, "Corion");
    }
}
