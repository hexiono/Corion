namespace Corion.Shell;

public partial class MainWindow
{
    internal bool MotionEnabled => ShellMotion.Enabled && !settings.Current.ReduceMotion;
}
