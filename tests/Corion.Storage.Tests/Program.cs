using Corion.Storage;

internal static class Program
{
    private static int _assertions;

    private static void Check(bool condition, string message)
    {
        _assertions++;
        if (!condition) throw new Exception("FAIL: " + message);
    }

    private static void Throws<T>(Action action, string message) where T : Exception
    {
        _assertions++;
        try { action(); }
        catch (T) { return; }
        catch (Exception error)
        {
            throw new Exception("FAIL: " + message + " (wrong exception: " + error.GetType().Name + ")");
        }
        throw new Exception("FAIL: " + message + " (no exception)");
    }

    private static int Main()
    {
        try
        {
            if (OperatingSystem.IsWindows()) TestWindows();
            else if (OperatingSystem.IsLinux()) TestLinux();
            else Throws<PlatformNotSupportedException>(() => { _ = SecretStorage.Create(); }, "unsupported OS factory");

            Throws<ArgumentNullException>(() => SecretStorageExtensions.Set(null!, "name", "value"), "null storage");
            Console.WriteLine($"All {_assertions} assertions passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAIL: " + error.GetType().Name);
            return 1;
        }
    }

    private static void TestWindows()
    {
        Throws<PlatformNotSupportedException>(() => new LibSecretStorage(), "libsecret on Windows");
        var directory = Path.Combine(Path.GetTempPath(), "corion-storage-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new DpapiSecretStorage(directory);
            TestValidation(storage);
            RoundTrip(storage, "corion-storage-test-" + Guid.NewGuid().ToString("N"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static void TestLinux()
    {
        Throws<PlatformNotSupportedException>(() => new DpapiSecretStorage(Path.GetTempPath()), "DPAPI on Linux");
        if (!LibSecretStorage.IsAvailable)
        {
            Throws<PlatformNotSupportedException>(() => { _ = SecretStorage.Create(); }, "missing libsecret factory");
            return;
        }

        Check(SecretStorage.Create() is LibSecretStorage, "Linux factory selects libsecret");
        var storage = new LibSecretStorage();
        TestValidation(storage);
        var name = "corion-storage-test-" + Guid.NewGuid().ToString("N");
        try
        {
            RoundTrip(storage, name);
        }
        catch (InvalidOperationException error) when (IsSecretServiceUnavailable(error))
        {
            Console.WriteLine("SKIP: Linux Secret Service is unavailable; native round-trip not run.");
        }
    }

    private static bool IsSecretServiceUnavailable(InvalidOperationException error)
    {
        return error.Message.Contains("Could not connect", StringComparison.OrdinalIgnoreCase) ||
               error.Message.Contains("No such file or directory", StringComparison.OrdinalIgnoreCase) ||
               error.Message.Contains("org.freedesktop.secrets", StringComparison.OrdinalIgnoreCase) ||
               error.Message.Contains("was not provided", StringComparison.OrdinalIgnoreCase);
    }

    private static void TestValidation(ISecretStorage storage)
    {
        Throws<ArgumentException>(() => storage.Set("", new byte[] { 1 }), "empty name");
        Throws<ArgumentException>(() => storage.Set("bad\nname", new byte[] { 1 }), "control character in name");
        Throws<ArgumentException>(() => storage.Set("name", new byte[64 * 1024 * 1024 + 1]), "oversized secret");
        Throws<ArgumentException>(() => { _ = storage.Get(""); }, "empty name read");
        Throws<ArgumentException>(() => storage.Delete(""), "empty name delete");
        Throws<ArgumentNullException>(() => storage.Set("name", (string)null!), "null text secret");
    }

    private static void RoundTrip(ISecretStorage storage, string name)
    {
        var binary = new byte[] { 0, 1, 2, 0, 255, 128, 65 };
        storage.Set(name, binary);
        try
        {
            var read = storage.Get(name);
            Check(read is not null && read.SequenceEqual(binary), "binary round-trip");
            Check(!ReferenceEquals(read, binary), "read returns an owned copy");
        }
        finally { storage.Delete(name); }
        Check(storage.Get(name) is null, "deleted secret is absent");

        storage.Set(name, "Corion test credential");
        try { Check(storage.GetString(name) == "Corion test credential", "UTF-8 text round-trip"); }
        finally { storage.Delete(name); }
        Check(storage.Get(name) is null, "text secret cleanup");
    }
}
