namespace Corion.Platform;

internal sealed class LinuxPlatformAdapter : IPlatformServices
{
    private readonly IProcessRunner _processRunner;

    public LinuxPlatformAdapter()
        : this(new ProcessRunner(), Environment.GetEnvironmentVariable, Environment.GetFolderPath)
    {
    }

    internal LinuxPlatformAdapter(
        IProcessRunner processRunner,
        Func<string, string?> getEnvironmentVariable,
        Func<Environment.SpecialFolder, string> getFolderPath)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        ArgumentNullException.ThrowIfNull(getFolderPath);

        var home = getFolderPath(Environment.SpecialFolder.UserProfile);
        ConfigDirectory = Path.Combine(
            ResolveXdgDirectory(getEnvironmentVariable("XDG_CONFIG_HOME"), home, ".config"), "Corion");
        DataDirectory = Path.Combine(
            ResolveXdgDirectory(getEnvironmentVariable("XDG_DATA_HOME"), home, ".local/share"), "Corion");
        CacheDirectory = Path.Combine(
            ResolveXdgDirectory(getEnvironmentVariable("XDG_CACHE_HOME"), home, ".cache"), "Corion");
    }

    public string ConfigDirectory { get; }
    public string DataDirectory { get; }
    public string CacheDirectory { get; }

    public async Task NotifyAsync(string title, string message, CancellationToken cancellationToken = default)
    {
        PlatformServiceValidation.Notification(title, message);
        await _processRunner.RunAsync("notify-send", new[] { "--", title, message }, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task OpenUriAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        PlatformServiceValidation.ExternalUri(uri);
        await _processRunner.RunAsync("xdg-open", new[] { uri.AbsoluteUri }, cancellationToken)
            .ConfigureAwait(false);
    }

    internal static string ResolveXdgDirectory(string? configured, string? home, string fallback)
    {
        // The freedesktop specification requires XDG paths to be absolute.
        if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathRooted(configured))
            return Path.GetFullPath(configured);
        if (string.IsNullOrWhiteSpace(home))
            throw new InvalidOperationException("Cannot resolve an XDG directory because the home directory is unavailable.");

        return Path.GetFullPath(Path.Combine(home, fallback));
    }
}
