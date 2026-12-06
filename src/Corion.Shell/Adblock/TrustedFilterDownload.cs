using System.IO;
using System.Net.Http;

namespace Corion.Shell;

internal static class TrustedFilterDownload
{
    // The supplied client must have automatic redirects disabled. Validate
    // every hop before sending it, including relative Location headers.
    internal static async Task<HttpResponseMessage> SendAsync(HttpClient client, Uri initial,
        Func<string, Uri> validate, CancellationToken cancellation)
    {
        var destination = validate(initial.AbsoluteUri);
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, destination);
            request.Headers.UserAgent.ParseAdd("Corion-FilterUpdater/1.0");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            try
            {
                if (redirects >= 5 || response.Headers.Location is not { } location)
                    throw new InvalidDataException("Filter redirect limit exceeded or destination missing.");
                destination = validate(new Uri(destination, location).AbsoluteUri);
            }
            finally { response.Dispose(); }
        }
    }
}
