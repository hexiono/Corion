using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>The Shield dropdown's wall: one smashed stone for every host stopped on this page.</summary>
public partial class MainWindow
{
    private CaveStage? shieldWall;
    private (string Host, long Count)[] shieldBlocked = [];
    private long shieldWallCount;
    private int shieldSwing = -1;

    private void UpdateShieldWall(string? site, string? privateSession, bool enabled, long count)
    {
        if (!ShieldPopup.IsOpen) return;
        FillShieldWall(site, privateSession, enabled, count);
    }

    private void FillShieldWall(string? site, string? privateSession, bool enabled, long count)
    {
        if (shieldWall is null)
        {
            shieldWall = new CaveStage(308, 124, 110, DrawShieldWall) { ManScale = .56 };
            CaveStage.RoundCorners(ShieldWallHost);
            ShieldWallHost.Background = shieldWall.Background; shieldWall.Background = null; ShieldWallHost.Child = shieldWall;
        }
        if (count > shieldWallCount && shieldSwing < 0) shieldSwing = 0;
        shieldWallCount = count;
        shieldBlocked = site is null ? [] : protection.Stats.Blocked(site, privateSession);
        ShieldBlockedList.Children.Clear();
        foreach (var (host, times) in shieldBlocked.Take(5))
        {
            var row = new Grid { Margin = new Thickness(0, 5, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) }); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var stone = CaveStage.Rock(Seed(host), 12, CaveStage.StoneGrey); stone.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(stone);
            var name = new TextBlock { Text = host, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = host }; name.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); Grid.SetColumn(name, 1); row.Children.Add(name);
            var number = new TextBlock { Text = times.ToString("N0", CultureInfo.CurrentCulture), FontSize = 12, Margin = new Thickness(10, 0, 0, 0) }; number.SetResourceReference(TextBlock.ForegroundProperty, "ChromeSecondaryText"); Grid.SetColumn(number, 2); row.Children.Add(number);
            ShieldBlockedList.Children.Add(row);
        }
        if (shieldBlocked.Length > 5)
        {
            var more = new TextBlock { Text = $"and {shieldBlocked.Length - 5} more", FontSize = 11.5, Margin = new Thickness(20, 5, 0, 0) }; more.SetResourceReference(TextBlock.ForegroundProperty, "ChromeMutedText"); ShieldBlockedList.Children.Add(more);
        }
        var totals = protection.Stats.Totals();
        ShieldToday.Text = totals.Today.ToString("N0", CultureInfo.CurrentCulture); ShieldWeek.Text = totals.Week.ToString("N0", CultureInfo.CurrentCulture); ShieldAll.Text = totals.All.ToString("N0", CultureInfo.CurrentCulture);
        shieldWall.Moving = enabled;
        shieldWall.Redraw();
    }

    private static int Seed(string text) => text.Aggregate(17, (sum, letter) => (sum * 31 + letter) & 0xFFFF);

    private void DrawShieldWall(CaveStage stage)
    {
        stage.Children.Add(new Path { Data = Geometry.Parse($"M0,{stage.Ground} C90,{stage.Ground - 3} 200,{stage.Ground + 3} {stage.Width},{stage.Ground} L{stage.Width},{stage.Height} L0,{stage.Height} Z"), Fill = CaveStage.Dark });
        // Broken stones, newest nearest to him. Each is split in two with the mark of the blow.
        var shown = Math.Min(shieldBlocked.Length, 27);
        for (var k = 0; k < shown; k++)
        {
            var seed = Seed(shieldBlocked[k].Host); var column = k % 9; var layer = k / 9;
            var x = 116 + column * 20 + layer * 9; var size = 17 + seed % 5; var y = stage.Ground - size * .8 - layer * 15 + 2;
            if (x > stage.Width - 18) continue;
            var half = CaveStage.Rock(seed, size, CaveStage.StoneGrey); half.Clip = new RectangleGeometry(new Rect(0, 0, size * .48, size)); half.RenderTransform = new RotateTransform(-9, size / 2, size);
            var other = CaveStage.Rock(seed, size, CaveStage.StoneGrey); other.Clip = new RectangleGeometry(new Rect(size * .52, 0, size * .5, size)); other.RenderTransform = new RotateTransform(11, size / 2, size);
            stage.Add(half, x, y); stage.Add(other, x + 1.5, y);
            stage.Add(new Path { Data = Geometry.Parse("M0,0 l3,4 l-2,3 l3,5"), Stroke = CaveStage.OchreDark, StrokeThickness = 1.3 }, x + size * .42, y + 1);
        }
        if (!stage.Moving) { stage.Man(CavePoses.Slump(), 60); return; }
        if (shieldSwing >= 0)
        {
            var at = shieldSwing++; if (shieldSwing > 9) shieldSwing = -1;
            stage.Man(at < 4 ? CavePoses.Windup() : at < 6 ? CavePoses.Throw() : CavePoses.Follow(), 66);
            if (at is >= 5 and < 9) for (var k = 0; k < 6; k++) stage.Add(new Rectangle { Width = 3, Height = 3, Fill = CaveStage.StoneGrey, RenderTransform = new RotateTransform(k * 30) }, 112 + Math.Cos(k) * (at - 4) * 7, stage.Ground - 14 - Math.Sin(k + .6) * (at - 4) * 8);
            return;
        }
        stage.Man(CavePoses.Stand(CaveTool.Club), 64);
    }
}
