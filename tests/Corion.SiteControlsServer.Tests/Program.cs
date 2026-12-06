using System.Net.Sockets;
using var server = new SiteControlsFixtureServer();
using var idle = new TcpClient();
await idle.ConnectAsync("127.0.0.1", new Uri(server.Address).Port);
await Task.Delay(100);
using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
var pages = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => http.GetStringAsync(server.Address + "context-" + i)));
if (pages.Any(page => !page.Contains("Disposable site clear fixture"))) throw new Exception("Concurrent fixture response missing.");
Console.WriteLine("PASS: idle Chromium preconnect socket cannot block concurrent normal/private fixture HTTP requests.");
