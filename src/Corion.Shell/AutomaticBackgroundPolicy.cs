namespace Corion.Shell;

internal static class AutomaticBackgroundPolicy
{
    // This controls optional discovery only. Existing playback/controller loops continue independently.
    internal static bool PollMusicDiscovery(bool enabled, bool visible, bool active, bool minimized,
        bool hasAudioCandidate, bool hasController) => enabled && visible && active && !minimized && hasAudioCandidate && !hasController;
}
