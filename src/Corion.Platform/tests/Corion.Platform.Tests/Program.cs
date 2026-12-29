using Corion.Platform;

internal static class Program
{
    private static int assertions;

    private static void Check(bool condition, string message)
    {
        assertions++;
        if (!condition)
            throw new Exception("FAIL: " + message);
    }

    private static async Task ThrowsAsync<T>(Func<Task> action, string message) where T : Exception
    {
        assertions++;
        try
        {
            await action();
        }
        catch (T)
        {
            return;
        }
        catch (Exception error)
        {
            throw new Exception($"FAIL: {message}; expected {typeof(T).Name}, got {error.GetType().Name}: {error.Message}", error);
        }

        throw new Exception($"FAIL: {message}; expected {typeof(T).Name}");
    }

    private static LinuxPlatformAdapter CreateLinux(
        IProcessRunner runner,
        IReadOnlyDictionary<string, string?> environment,
        string home = "/home/corion-test")
    {
        return new LinuxPlatformAdapter(
            runner,
            key => environment.TryGetValue(key, out var value) ? value : null,
            folder => folder == Environment.SpecialFolder.UserProfile ? home : string.Empty);
    }

    private static async Task<int> Main()
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var runner = new FakeProcessRunner();
                var linux = CreateLinux(runner, new Dictionary<string, string?>
                {
                    ["XDG_CONFIG_HOME"] = "/tmp/corion-config",
                    ["XDG_DATA_HOME"] = "/tmp/corion-data",
                    ["XDG_CACHE_HOME"] = "/tmp/corion-cache"
                });

                Check(linux.ConfigDirectory == Path.Combine("/tmp/corion-config", "Corion"), "XDG config path");
                Check(linux.DataDirectory == Path.Combine("/tmp/corion-data", "Corion"), "XDG data path");
                Check(linux.CacheDirectory == Path.Combine("/tmp/corion-cache", "Corion"), "XDG cache path");

                await linux.NotifyAsync("Title", "Body");
                Check(runner.Calls[0].FileName == "notify-send", "Linux notifications use libnotify's notify-send");
                Check(runner.Calls[0].Arguments.SequenceEqual(new[] { "--", "Title", "Body" }), "Notification arguments are passed literally");

                var uri = new Uri("https://example.com/a path");
                await linux.OpenUriAsync(uri);
                Check(runner.Calls[1].FileName == "xdg-open", "Linux desktop integration uses xdg-open");
                Check(runner.Calls[1].Arguments.SequenceEqual(new[] { uri.AbsoluteUri }), "URI is passed as one argument");

                await ThrowsAsync<ArgumentException>(() => linux.OpenUriAsync(new Uri("file:///tmp/not-external")),
                    "Non-external URI schemes are rejected");
                Check(runner.Calls.Count == 2, "Rejected operations do not invoke a process");

                var fallback = CreateLinux(new FakeProcessRunner(), new Dictionary<string, string?>
                {
                    ["XDG_CONFIG_HOME"] = "relative-is-invalid",
                    ["XDG_DATA_HOME"] = "",
                    ["XDG_CACHE_HOME"] = null
                });
                Check(fallback.ConfigDirectory == Path.Combine("/home/corion-test", ".config", "Corion"),
                    "Relative XDG config paths use the freedesktop fallback");
                Check(fallback.DataDirectory == Path.Combine("/home/corion-test", ".local", "share", "Corion"),
                    "Missing XDG data paths use the freedesktop fallback");
                Check(fallback.CacheDirectory == Path.Combine("/home/corion-test", ".cache", "Corion"),
                    "Missing XDG cache paths use the freedesktop fallback");
            }

            var windows = new WindowsPlatformAdapter("config", "data", "cache");
            Check(windows.ConfigDirectory == "config" && windows.DataDirectory == "data" && windows.CacheDirectory == "cache",
                "Windows paths are isolated in the Windows adapter");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await ThrowsAsync<OperationCanceledException>(() => windows.NotifyAsync("Title", "Body", cancelled.Token),
                "Notification cancellation is honored before platform integration");

            var missingCommand = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing-command");
            await ThrowsAsync<InvalidOperationException>(() => new ProcessRunner().RunAsync(missingCommand, Array.Empty<string>(), default),
                "Missing platform commands return an explicit error");

            if (OperatingSystem.IsLinux())
            {
                await ThrowsAsync<InvalidOperationException>(
                    () => new ProcessRunner().RunAsync("/bin/sh", new[] { "-c", "printf failure >&2; exit 7" }, default),
                    "Non-zero platform commands return an explicit error");
            }

            Console.WriteLine($"All {assertions} assertions passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private sealed record ProcessCall(string FileName, string[] Arguments);

    private sealed class FakeProcessRunner : IProcessRunner
    {
        public List<ProcessCall> Calls { get; } = [];

        public Task RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            Calls.Add(new ProcessCall(fileName, arguments.ToArray()));
            return Task.CompletedTask;
        }
    }
}
