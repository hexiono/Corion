using System.Text.Json;

namespace Corion.Shell;

internal sealed class ModsEditSession<T> where T : class
{
    private static T Clone(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    private string baselineSignature;
    private readonly object gate = new();
    private bool saving, retired, commitInProgress;
    internal bool IsSaving { get { lock (gate) return saving; } }
    internal T Baseline { get; private set; }
    internal T Draft { get; private set; }
    internal long SettingsRevision { get; }
    internal long ShortcutRevision { get; }
    internal bool IsDirty => JsonSerializer.Serialize(Draft) != baselineSignature;
    internal ModsEditSession(T baseline, long settingsRevision, long shortcutRevision)
    {
        Baseline = Clone(baseline); Draft = Clone(baseline);
        baselineSignature = JsonSerializer.Serialize(Baseline);
        SettingsRevision = settingsRevision; ShortcutRevision = shortcutRevision;
    }
    internal void Update(T value) { lock (gate) { RequireEditable(); Draft = Clone(value); } }
    internal void Discard() { lock (gate) { RequireEditable(); Draft = Clone(Baseline); } }
    private void RequireEditable()
    {
        if (saving || retired) throw new InvalidOperationException("Wait for Save to finish before editing or leaving.");
    }
    internal bool TryBeginSave()
    {
        lock (gate) { if (saving || retired) return false; saving = true; return true; }
    }
    internal void FinishSaving() { lock (gate) saving = false; }
    internal bool TryRetire()
    {
        lock (gate) { if (saving) return false; retired = true; return true; }
    }
    internal void Commit(long settingsRevision, long shortcutRevision, Action<T> write)
    {
        bool ownsSave; T committing;
        lock (gate)
        {
            if (retired || commitInProgress) throw new InvalidOperationException("This customization draft is closed or already saving.");
            commitInProgress = true;
            ownsSave = !saving; saving = true; committing = Clone(Draft);
        }
        try
        {
            if (settingsRevision != SettingsRevision || shortcutRevision != ShortcutRevision)
                throw new InvalidOperationException("Settings or shortcuts changed in another window. Reload the saved design before saving.");
            write(committing);
            lock (gate) { Baseline = Clone(committing); baselineSignature = JsonSerializer.Serialize(Baseline); }
        }
        finally { lock(gate) commitInProgress = false; if (ownsSave) FinishSaving(); }
    }
}
