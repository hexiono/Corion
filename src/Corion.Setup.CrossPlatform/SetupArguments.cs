namespace Corion.Setup.CrossPlatform;

/// <summary>
/// Command line: /S or --silent, /D=DIR or --install-dir DIR, --payload-dir DIR, and
/// --engine-self-test (runs the engine checks without opening a window).
/// </summary>
public sealed class SetupArguments
{
    public bool Silent { get; private set; }
    public bool SelfTest { get; private set; }
    public string? PayloadDir { get; private set; }
    public string? InstallDirectory { get; private set; }

    public static SetupArguments Parse(string[] args)
    {
        var result = new SetupArguments();
        for (var i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "/S":
                case "--silent": result.Silent = true; break;
                case "--engine-self-test": result.SelfTest = true; break;
                case "--payload-dir": result.PayloadDir = Next(); break;
                case "--install-dir": result.InstallDirectory = Next(); break;
                default:
                    // NSIS-style /D=C:\path arrives as one unquoted argument and must be last.
                    if (args[i].StartsWith("/D=", StringComparison.Ordinal)) result.InstallDirectory = args[i][3..];
                    break;
            }
        }
        return result;
    }
}
