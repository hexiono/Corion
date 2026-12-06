using System.IO;
using System.Net.Http;
using System.Net;
using System.Reflection;
using Corion.Shell;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        _ = new System.Windows.Application();
        Run().GetAwaiter().GetResult();
    }
    private static async Task Run()
    {
        try
        {
            using (var service = Create(out var handler))
            {
                var changes = 0;
                service.Changed += () => Interlocked.Increment(ref changes);
                var first = service.ResolveAsync("https://same.example/a", ["https://icons.example/icon"], true, "scope", default);
                var second = service.ResolveAsync("https://same.example/b", ["https://icons.example/icon"], true, "scope", default);
                Check(handler.Count == 1, "Concurrent declarations share one download");
                handler.Release.TrySetResult();
                var images = await Task.WhenAll(first, second);
                Check(images.All(image => !ReferenceEquals(image, FaviconService.GlobeIcon)) && ReferenceEquals(images[0], images[1]) && changes == 1, "Shared work decodes and publishes one real image");
            }
            using (var service = Create(out var handler))
            {
                handler.IgnoreCancellation = true;
                var request = service.ResolveAsync("https://private.example/a", ["https://icons.example/icon"], true, "closed", default);
                service.ForgetPrivateScope("closed");
                handler.Release.TrySetResult();
                await request;
                Check(ReferenceEquals(service.GetCached("https://private.example/", true, "closed"), FaviconService.GlobeIcon), "Retired private request cannot repopulate cache");
            }
            using (var service = Create(out var handler))
            {
                var retired = service.ResolveAsync("https://concurrent-scopes.example/", ["https://icons.example/icon"], true, "retired", default);
                var live = service.ResolveAsync("https://concurrent-scopes.example/", ["https://icons.example/icon"], true, "live", default);
                service.ForgetPrivateScope("retired");
                handler.Release.TrySetResult();
                Check(ReferenceEquals(await retired, FaviconService.GlobeIcon) && !ReferenceEquals(await live, FaviconService.GlobeIcon) && handler.Count == 2, "Scope cancellation preserves another scope's active request");
            }
            using (var service = Create(out var handler))
            {
                using var cancelled = new CancellationTokenSource();
                var first = service.ResolveAsync("https://waiters.example/", ["https://icons.example/icon"], true, "scope", cancelled.Token);
                var second = service.ResolveAsync("https://waiters.example/", ["https://icons.example/icon"], true, "scope", default);
                cancelled.Cancel();
                Check(ReferenceEquals(await first, FaviconService.GlobeIcon), "Cancelled waiter exits promptly");
                handler.Release.TrySetResult();
                Check(!ReferenceEquals(await second, FaviconService.GlobeIcon) && handler.Count == 1, "Other waiter keeps shared work alive");
            }
            using (var service = Create(out var handler))
            {
                using var cancelled = new CancellationTokenSource();
                var request = service.ResolveAsync("https://last-waiter.example/", ["https://icons.example/icon"], true, "scope", cancelled.Token);
                cancelled.Cancel();
                await request;
                await handler.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
                Check(true, "Last waiter cancellation aborts network work");
            }
            using (var service = Create(out var handler))
            {
                handler.IgnoreCancellation = true;
                var request = service.ResolveAsync("https://purge.example/", ["https://icons.example/icon"], false, "", default);
                await service.ClearCacheAsync();
                handler.Release.TrySetResult();
                await request;
                Check(ReferenceEquals(service.GetCached("https://purge.example/"), FaviconService.GlobeIcon) && !Directory.Exists(ProfilePaths.FilePath("Favicons")), "Clear rejects late download and disk write");
            }
            using (var service = Create(out var handler))
            {
                handler.IgnoreCancellation = true;
                var request = service.ResolveAsync("https://forget.example/", ["https://icons.example/icon"], false, "", default);
                await service.ForgetOriginAsync("https://forget.example/");
                handler.Release.TrySetResult();
                await request;
                Check(ReferenceEquals(service.GetCached("https://forget.example/"), FaviconService.GlobeIcon), "Origin purge rejects late completion");
            }
            using (var service = Create(out var handler))
            {
                var request = service.ResolveAsync("https://dispose.example/", ["https://icons.example/icon"], true, "scope", default);
                service.Dispose();
                handler.Release.TrySetResult();
                await request;
                Check(ReferenceEquals(service.GetCached("https://dispose.example/", true, "scope"), FaviconService.GlobeIcon), "Disposed service cannot retain late images");
            }
            using (var service = Create(out var handler))
            {
                handler.Status = HttpStatusCode.NotFound;
                handler.Release.TrySetResult();
                for (var i = 0; i < 300; i++)
                    await service.ResolveAsync($"https://missing-{i}.example/", ["https://icons.example/icon"], true, "missing", default);
                var count = handler.Count;
                await service.ResolveAsync("https://missing-299.example/", ["https://icons.example/icon"], true, "missing", default);
                Check(handler.Count == count && FieldCount(service, "misses") == 256, "Repeated failed declaration is skipped and misses are bounded");
                await service.ResolveAsync("https://missing-299.example/", ["https://icons.example/changed"], true, "missing", default);
                Check(handler.Count == count + 1, "Changed icon declaration retries immediately");
                service.ForgetPrivateScope("missing");
                Check(FieldCount(service, "misses") == 0, "Private retirement clears negative cache");
            }
            using (var service = Create(out var handler))
            {
                handler.Release.TrySetResult();
                await service.ResolveAsync("https://isolated.example/", ["https://icons.example/icon"], true, "one", default);
                Check(ReferenceEquals(service.GetCached("https://isolated.example/"), FaviconService.GlobeIcon) && ReferenceEquals(service.GetCached("https://isolated.example/", true, "two"), FaviconService.GlobeIcon), "Private cache is isolated from public and other scopes");
                await service.ResolveAsync("https://isolated.example/", ["https://icons.example/icon"], true, "two", default);
                service.ForgetPrivateScope("one");
                Check(!ReferenceEquals(service.GetCached("https://isolated.example/", true, "two"), FaviconService.GlobeIcon), "Private retirement preserves other scopes");
                var count = handler.Count;
                await service.ResolveAsync("https://no-scope.example/", ["https://icons.example/icon"], true, "", default);
                Check(handler.Count == count, "Private requests require an isolated scope");
            }
            using (var service = new FaviconService((_, _, _) => throw new ApplicationException("Fixture callback failure")))
            {
                try
                {
                    await service.ResolveAsync("https://callback.example/", ["https://icons.example/icon"], true, "callback", default);
                    throw new Exception("Shared work hid an unexpected failure");
                }
                catch (ApplicationException) { Check(true, "Shared work forwards unexpected failures to its callers"); }
            }
            using (var service = Create(out _))
            {
                await service.ResolveAsync("https://large-declaration.example/", ["data:image/png;base64," + new string('A', 300000)], true, "large", default);
                var entries = (System.Collections.IDictionary)typeof(FaviconService).GetField("misses", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!;
                Check(entries.Keys.Cast<(string, string, string)>().Single().Item3.Length <= 64, "Negative cache retains a digest instead of large icon declarations");
            }
            using (var service = Create(out var handler))
            {
                var tasks = Enumerable.Range(0, 300).Select(i => service.ResolveAsync($"https://queued-{i}.example/", ["https://icons.example/icon"], true, "queue", default)).ToArray();
                Check(FieldCount(service, "pending") == 256 && handler.Count == 4, "Pending requests and active downloads are bounded");
                service.ForgetPrivateScope("queue");
                await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(2));
                Check(FieldCount(service, "pending") == 0 && FieldCount(service, "cache") == 0, "Scope retirement releases queued work");
            }
            using (var service = Create(out var handler))
            {
                handler.Release.TrySetResult();
                for (var i = 0; i < 300; i++)
                    await service.ResolveAsync($"https://image-{i}.example/", ["https://icons.example/icon"], true, "images", default);
                Check(FieldCount(service, "cache") == 256 && ReferenceEquals(service.GetCached("https://image-0.example/", true, "images"), FaviconService.GlobeIcon), "Image cache evicts least recent entries at 256");
                Check(!Directory.Exists(ProfilePaths.FilePath("Favicons")), "Private icons never create disk files");
            }
            using (var service = Create(out var handler))
            {
                handler.Release.TrySetResult();
                var images = await Task.WhenAll(
                    service.ResolveAsync("https://disk.example/a", ["https://icons.example/icon"], false, "", default),
                    service.ResolveAsync("https://disk.example/b", ["https://icons.example/icon"], false, "", default));
                Check(images.All(image => !ReferenceEquals(image, FaviconService.GlobeIcon)) && Directory.GetFiles(ProfilePaths.FilePath("Favicons"), "*.icon").Length == 1, "Public icons persist one bounded disk entry");
            }
            using (var service = Create(out var handler))
            {
                var result = await service.ResolveAsync("https://disk.example/", ["https://icons.example/icon"], false, "", default);
                Check(!ReferenceEquals(result, FaviconService.GlobeIcon) && handler.Count == 0, "Saved icon decodes without a network request");
                await service.ClearCacheAsync();
                Check(Directory.GetFiles(ProfilePaths.FilePath("Favicons"), "*.icon").Length == 0 && FieldCount(service, "cache") == 0, "Full clear removes public disk and memory entries");
            }
        }
        finally { if (Directory.Exists(ProfilePaths.Root)) Directory.Delete(ProfilePaths.Root, true); }
    }
    private static FaviconService Create(out Fixture handler)
    {
        var service = new FaviconService((url, _, _) => url);
        handler = new Fixture();
        var field = typeof(FaviconService).GetField("client", BindingFlags.Instance | BindingFlags.NonPublic)!;
        ((HttpClient)field.GetValue(service)!).Dispose();
        field.SetValue(service, new HttpClient(handler));
        return service;
    }
    private static int FieldCount(FaviconService service, string field) => ((System.Collections.IDictionary)typeof(FaviconService).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!).Count;
    private static void Check(bool condition, string name) { if (!condition) throw new Exception(name); Console.WriteLine("PASS " + name); }
    private sealed class Fixture : HttpMessageHandler
    {
        internal int Count;
        internal bool IgnoreCancellation;
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal TaskCompletionSource Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Count);
            using var registration = cancellationToken.Register(() => Cancelled.TrySetResult());
            try { await Release.Task.WaitAsync(IgnoreCancellation ? default : cancellationToken); }
            catch (OperationCanceledException) { Cancelled.TrySetResult(); throw; }
            return new HttpResponseMessage(Status) { Content = new ByteArrayContent(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aJe0AAAAASUVORK5CYII=")) };
        }
    }
}
namespace Corion.Shell
{
    internal static class ReleaseInfo { internal const string Number = "4.00"; }
    internal static class ProfilePaths
    {
        internal static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CorionFaviconFixture-" + Guid.NewGuid().ToString("N"));
        internal static string FilePath(string name) => Path.Combine(Root, name);
    }
}

