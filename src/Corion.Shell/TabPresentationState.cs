namespace Corion.Shell;

/// <summary>Rejects reveal completions belonging to a previous navigation.</summary>
internal sealed class TabPresentationState
{
    internal int Version { get; private set; }
    internal string ExpectedAddress { get; private set; } = string.Empty;
    internal bool IsWaiting { get; private set; }
    internal string? DocumentId { get; private set; }
    private bool? homepageActive;
    private bool? homepageMotion;
    private int? probingVersion;
    private bool probeAgain;
    private bool probeDegraded;

    internal int Begin(string address)
    {
        Version++;
        ExpectedAddress = address;
        DocumentId = null;
        homepageActive = homepageMotion = null;
        probingVersion = null;
        probeAgain = false;
        probeDegraded = false;
        IsWaiting = true;
        return Version;
    }

    internal bool TryComplete(int version, string documentId)
    {
        if (!IsWaiting || Version != version || string.IsNullOrWhiteSpace(documentId) || documentId.Length > 80)
            return false;
        DocumentId = documentId;
        IsWaiting = false;
        return true;
    }

    internal bool TrySetHomepageActivity(int version, bool active, bool motion)
    {
        if (IsWaiting || Version != version || DocumentId is null ||
            (homepageActive == active && homepageMotion == motion)) return false;
        homepageActive = active;
        homepageMotion = motion;
        return true;
    }

    internal void ResetHomepageActivity(int version)
    {
        if (Version == version) homepageActive = homepageMotion = null;
    }

    internal bool TryBeginProbe(int version, bool allowDegraded)
    {
        if (!IsWaiting || Version != version) return false;
        if (probingVersion == version)
        {
            probeAgain = true;
            probeDegraded |= allowDegraded;
            return false;
        }
        probingVersion = version;
        return true;
    }

    internal bool EndProbe(int version, out bool allowDegraded)
    {
        allowDegraded = false;
        if (probingVersion != version) return false;
        probingVersion = null;
        var retry = probeAgain && IsWaiting && Version == version;
        probeAgain = false;
        allowDegraded = probeDegraded;
        probeDegraded = false;
        return retry;
    }
}
