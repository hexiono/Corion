using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>
/// Small notice for the media player (nothing to play, player could not open, widget switched off) in the
/// installer's frame instead of a plain Windows message box.
/// </summary>
internal sealed class PlayerNoticeWindow : CorionStyledWindow
{
    internal PlayerNoticeWindow(Window owner, string heading, string message) : base(owner, "Corion player", 480, 300)
    {
        SetVeil(1);
        var layout = new Grid { Margin = new Thickness(40, 4, 36, 26) };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var badge = new Grid { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14) };
        badge.Children.Add(new Border { CornerRadius = new CornerRadius(13), Background = Frozen("#14FFFFFF"), BorderBrush = Frozen("#2EFFFFFF"), BorderThickness = new Thickness(1) });
        badge.Children.Add(new Path
        {
            Data = Geometry.Parse("M3,5 L21,5 L21,17 L3,17 Z M10,8.5 L15,11 L10,13.5 Z M8,20 L16,20"), Stroke = Ink, StrokeThickness = 1.6,
            Width = 20, Height = 20, Stretch = Stretch.Uniform, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        });
        body.Children.Add(badge);
        body.Children.Add(Heading(heading, 22));
        var text = Body(message, Muted, 13.5); text.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(text);
        layout.Children.Add(body);
        var ok = Primary("OK", Close); ok.IsDefault = true; ok.IsCancel = true; ok.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(ok, 1); layout.Children.Add(ok);
        Show(layout);
        Stagger(body, 60, 60);
        NativeToolAccessibility.Attach(this, layout);
        Loaded += (_, _) => ok.Focus();
    }
}

public partial class MainWindow
{
    /// <summary>Shows a player notice over this window; never throws.</summary>
    private void ShowPlayerNotice(string heading, string? message)
    {
        if (closed) return;
        try { new PlayerNoticeWindow(this, heading, string.IsNullOrWhiteSpace(message) ? "Something went wrong. Try again." : message).ShowDialog(); }
        catch (Exception error) { CrashLog.Write("Player notice could not be shown", error); }
    }
}
