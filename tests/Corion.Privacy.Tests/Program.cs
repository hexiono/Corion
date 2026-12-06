using System.Net;
using Corion.Shell;

try
{
    var secret = "https://private.example/?token=TOP_SECRET C:\\Users\\PrivateName private-profile";
    var file = CrashLog.Write("Fixture", new InvalidOperationException(secret), secret)!;
    var log = File.ReadAllText(file);
    Check(!log.Contains("TOP_SECRET") && !log.Contains("PrivateName") && !log.Contains("private-profile"), "Sensitive context omitted");
    Check(log.Contains("InvalidOperationException"), "Exception type retained");
    File.WriteAllText(file, new string('x', CrashLog.MaximumLogBytes));
    CrashLog.Write("Bounded log");
    Check(new FileInfo(file).Length < CrashLog.MaximumLogBytes, "Log size bounded");
    var handler = new RedirectFixture();
    using var http = new HttpClient(handler);
    Uri Validate(string value)
    {
        var uri = new Uri(value);
        if (uri.Scheme != "https" || uri.Host != "trusted.example") throw new InvalidDataException("Untrusted destination");
        return uri;
    }
    using (var response = await TrustedFilterDownload.SendAsync(http, new Uri("https://trusted.example/start"), Validate, default))
        Check(response.StatusCode == HttpStatusCode.OK && handler.Requests.SequenceEqual(new[] { "/start", "/end" }), "Relative trusted redirect succeeds");
    handler.Requests.Clear();
    try { using var unexpected = await TrustedFilterDownload.SendAsync(http, new Uri("https://trusted.example/escape"), Validate, default); throw new Exception("Untrusted redirect accepted"); }
    catch (InvalidDataException) { Check(handler.Requests.SequenceEqual(new[] { "/escape" }), "Untrusted host never contacted"); }
    handler.Requests.Clear();
    try { using var unexpected = await TrustedFilterDownload.SendAsync(http, new Uri("https://trusted.example/loop"), Validate, default); throw new Exception("Redirect loop accepted"); }
    catch (InvalidDataException) { Check(handler.Requests.Count == 6, "Redirect loop bounded"); }
}
finally { Directory.Delete(ProfilePaths.Root, recursive: true); }
static void Check(bool condition, string name) { if (!condition) throw new Exception(name); Console.WriteLine("PASS " + name); }
sealed class RedirectFixture : HttpMessageHandler
{
    internal readonly List<string> Requests = [];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!.AbsolutePath);
        var response = new HttpResponseMessage(request.RequestUri.AbsolutePath == "/end" ? HttpStatusCode.OK : HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(request.RequestUri.AbsolutePath == "/escape" ? "https://untrusted.example/" : request.RequestUri.AbsolutePath == "/loop" ? "/loop" : "/end", UriKind.RelativeOrAbsolute);
        return Task.FromResult(response);
    }
}
namespace Corion.Shell
{
    internal sealed class App { }
    internal static class ProfilePaths
    {
        internal static readonly string Root = Path.Combine(Path.GetTempPath(), "CorionPrivacyFixture-" + Guid.NewGuid().ToString("N"));
        internal static string? CurrentId => null;
        internal static string FilePath(string name) => Path.Combine(Root, name);
    }
}
