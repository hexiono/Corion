namespace Corion.Shell;

internal sealed record PerformanceTabRow(string Title, string State, long? HeapBytes = null)
{
    public string Description => Title + "  ·  " + State + (HeapBytes is { } bytes ? "  ·  page memory " + (bytes / (1024d * 1024)).ToString("F0") + " MB" : string.Empty);
}

internal sealed record BrowserHealthSummary(int Total, int Active, int Sleeping, int Transitioning)
{
    internal string Description => $"This window: {Total} {(Total == 1 ? "tab" : "tabs")} · {Active} awake · {Sleeping} sleeping · {Transitioning} changing state";
    internal static BrowserHealthSummary From(IReadOnlyList<PerformanceTabRow> tabs)
    {
        var sleeping = tabs.Count(tab => State(tab) == "Sleeping");
        var active = tabs.Count(tab => State(tab) is "Ready" or "Loading" or "Starting");
        return new(tabs.Count, active, sleeping, tabs.Count - sleeping - active);
    }
    private static string State(PerformanceTabRow tab) => tab.State.StartsWith("Private · ", StringComparison.Ordinal) ? tab.State[10..] : tab.State;
}
