namespace Corion.Shell;

/// <summary>Corion's entry point: put the saved window picture on screen before WPF and Chromium load.</summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        StartupTrace.Mark("Main");
        StartupSnapshot.TryShow(args);
        WpfNoD3D.TryApply();
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
