namespace Corion.Updater.CrossPlatform;

/// <summary>
/// Command line: --background, --install-dir DIR, --relocated, --preview, --window-at X,Y
/// (tests), --test-feed FILE and --test-package FILE (local tests; the manifest must still
/// carry Corion's signature), and --engine-self-test (runs the engine checks without a window).
/// </summary>
public sealed class UpdaterArguments
{
    public bool Background { get; private set; }
    public bool Relocated { get; private set; }
    public bool Preview { get; private set; }
    public bool SelfTest { get; private set; }
    /// <summary>--window-at X,Y: where the window opens (tests use the second monitor).</summary>
    public (double X, double Y)? WindowAt { get; private set; }
    public string? InstallDirectory { get; private set; }
    public string? TestFeed { get; private set; }
    public string? TestPackage { get; private set; }

    public static UpdaterArguments Parse(string[] args)
    {
        var result = new UpdaterArguments();
        for (var i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--background": result.Background = true; break;
                case "--relocated": result.Relocated = true; break;
                case "--preview": result.Preview = true; break;
                case "--engine-self-test": result.SelfTest = true; break;
                case "--window-at":
                    var xy = Next()?.Split(',');
                    if (xy is { Length: 2 } && double.TryParse(xy[0], out var x) && double.TryParse(xy[1], out var y))
                        result.WindowAt = (x, y);
                    break;
                case "--install-dir": result.InstallDirectory = Next(); break;
                case "--test-feed": result.TestFeed = Next(); break;
                case "--test-package": result.TestPackage = Next(); break;
            }
        }
        return result;
    }
}
