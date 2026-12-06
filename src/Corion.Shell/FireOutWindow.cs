using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>Shown for a few seconds after the last private window closes: the fire goes out, and what went with it.</summary>
internal sealed class FireOutWindow : CorionStyledWindow
{
    internal FireOutWindow(Window owner, int pages) : base(owner, "Private browsing", 420, 330)
    {
        ShowActivated = false; Focusable = false;
        TitleText.Text = "Private browsing";

        var stage = new CaveStage(380, 150, 132, scene =>
        {

            scene.Children.Add(new Path { Data = Geometry.Parse($"M0,132 C100,128 260,136 380,132 L380,150 L0,150 Z"), Fill = CaveStage.Dark });
            var flame = Math.Max(0, 1 - scene.Tick / 22.0);
            if (!ShellMotion.Enabled) flame = 0;
            scene.Fire(214, .8, flame);
            if (flame <= 0) for (var k = 0; k < 3; k++) { var life = ShellMotion.Enabled ? (scene.Tick / 26.0 + k / 3.0) % 1 : .5; scene.Add(new Path { Data = Geometry.Parse("M0,0 q6,-8 0,-16 t0,-16"), Stroke = CaveStage.StoneGrey, StrokeThickness = 2, Opacity = 1 - life }, 210 + k * 6, 122 - life * 60); }
            scene.Man(scene.Tick < 10 ? CavePoses.Windup() : scene.Tick < 22 ? CavePoses.Throw() : CavePoses.Stand(CaveTool.None), 130);
        }) { ManScale = .7 };
        var wall = new Border { Width = 380, Height = 150, CornerRadius = new CornerRadius(12), Background = stage.Background, Child = stage }; stage.Background = null;
        var body = new StackPanel { Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Width = 380 };
        body.Children.Add(wall);
        body.Children.Add(new TextBlock { Text = "The fire is out", FontFamily = Display, FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ink, Margin = new Thickness(0, 12, 0, 6) });
        body.Children.Add(new TextBlock { Text = "Gone: " + (pages == 1 ? "1 tab, its" : pages + " tabs, their") + " history, cookies, sign-ins and form data.\nKept: files you downloaded and bookmarks you made.", Foreground = Muted, TextWrapping = TextWrapping.Wrap, LineHeight = 20 });
        Show(body);
        var close = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        close.Tick += (_, _) => { close.Stop(); Close(); };
        Loaded += (_, _) => close.Start(); Closed += (_, _) => { close.Stop(); stage.Moving = false; };
    }
}
