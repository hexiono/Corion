using System.Globalization;
using System.Text.Json.Serialization;

namespace Corion.Shell;

internal sealed record ReleaseArtifact([property: JsonRequired] string Os, [property: JsonRequired] string Architecture,
    [property: JsonRequired] string Kind, [property: JsonRequired] decimal Version, [property: JsonRequired] string Url,
    [property: JsonRequired] long ByteLength, [property: JsonRequired] string Sha256);
internal sealed record ReleaseFeedDocument([property: JsonRequired] int SchemaVersion, [property: JsonRequired] string Channel,
    [property: JsonRequired] decimal AppVersion, [property: JsonRequired] string DisplayName,
    [property: JsonRequired] DateTimeOffset PublishedUtc, [property: JsonRequired] string ReleaseNotes,
    [property: JsonRequired] ReleaseArtifact[] Artifacts);
internal enum UpdateCheckState { Unconfigured, Current, Available, NewerDevelopment, InstallerNotPublished, Offline, Invalid, Cancelled }
internal sealed record UpdateCheckResult(UpdateCheckState State, string Message, ReleaseFeedDocument? Release,
    DateTimeOffset? LastSuccessUtc, bool IsCached, string? CacheError = null);
internal sealed record ReleaseFeedCache([property: JsonRequired] int SchemaVersion, [property: JsonRequired] string Endpoint,
    [property: JsonRequired] DateTimeOffset CheckedUtc, [property: JsonRequired] ReleaseFeedDocument Release);

internal static class ReleaseVersion
{
    internal static int Hundredths(decimal version)
    {
        if (version is < 0 or > 10000 || version * 100 != decimal.Truncate(version * 100))
            throw new ArgumentException("Release versions must be nonnegative integer hundredths.");
        return decimal.ToInt32(version * 100);
    }
    internal static string Display(decimal version) => version.ToString("0.00", CultureInfo.InvariantCulture);
    internal static decimal Installed => decimal.Parse(ReleaseInfo.Number, CultureInfo.InvariantCulture);
}
