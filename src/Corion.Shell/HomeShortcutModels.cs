namespace Corion.Shell;

internal sealed record ShortcutAppearance
{
    public string Kind { get; init; } = "icon";
    public string? AssetId { get; init; }
    public double FocalX { get; init; } = .5;
    public double FocalY { get; init; } = .5;
    public double Zoom { get; init; } = 1;
    public string Playback { get; init; } = "automatic";
    public bool Repeat { get; init; } = true;
}

internal sealed record HomeShortcut
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public string DeckId { get; init; } = "default";
    public string? FolderId { get; init; }
    public string? Icon { get; init; }
    public string? IconData { get; init; }
    public string? IconOrigin { get; init; }
    public ShortcutAppearance Appearance { get; init; } = new();
}

internal sealed record HomeShortcutDeck(string Id, string Name);
internal sealed record HomeShortcutFolder
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string DeckId { get; init; } = "default";
    public ShortcutAppearance Appearance { get; init; } = new();
    public bool ShowInSidebar { get; init; }
}
internal sealed record HomeShortcutDocument
{
    public int SchemaVersion { get; init; } = 2;
    public long Revision { get; init; }
    public HomeShortcut[] Links { get; init; } = [];
    public HomeShortcutFolder[] Folders { get; init; } = [];
    public HomeShortcutDeck[] Decks { get; init; } = [new("default", "Quick links")];
    public string SelectedDeck { get; init; } = "default";
    public string Size { get; init; } = "regular";
    public string Shape { get; init; } = "soft";
    public string Spacing { get; init; } = "regular";
    public string Labels { get; init; } = "below";
    public string Playback { get; init; } = "automatic";
    // Zero means all visible; the existing total link limit bounds this at 28.
    public int Concurrency { get; init; }
    public bool BatterySaver { get; init; }
    public string BatteryPlayback { get; init; } = "still";
}

internal sealed record ShortcutAsset(string Id, string Kind, int Width, int Height,
    double Duration, long Bytes, string CoverFile, string? ClipFile = null);
internal sealed record ShortcutImportOptions(double Start = 0, double Duration = 10, double Poster = 0);
