using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

// Chromium can open speculative sockets without sending a request. Never let one block another context.
internal sealed class SiteControlsFixtureServer : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource lifetime = new();
    internal string Address { get; }
    internal SiteControlsFixtureServer() { listener.Start(); Address = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/"; _ = Serve(lifetime.Token); }
    private async Task Serve(CancellationToken cancellation)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(cancellation);
                _ = Respond(client, cancellation);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException or IOException) { }
    }
    private static async Task Respond(TcpClient client, CancellationToken cancellation)
    {
        using (client)
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                var characters = 0;
                while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 } line)
                {
                    characters += line.Length;
                    if (characters > 16384) return;
                }
                const string body = "<!doctype html><meta charset=utf-8><title>Site clear fixture</title><p>Disposable site clear fixture</p>";
                var response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" + body);
                await stream.WriteAsync(response, deadline.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException or IOException) { }
        }
    }
    public void Dispose() { lifetime.Cancel(); listener.Stop(); lifetime.Dispose(); }
}
