using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Corion.Shell;

/// <summary>
/// 5.0 "The new age": one shared style for small notices ("Copied", "Downloaded ..."): a plain rounded
/// card at the bottom centre of the page, icon + text, gone after about two seconds. A popup HWND so it
/// shows over the Chromium page. Never takes focus.
/// </summary>
public partial class MainWindow
{
    internal const string NoticeCopyGlyph = "M8,8 L19,8 L19,19 L8,19 Z M5,16 L5,5 L16,5";
    internal const string NoticeDoneGlyph = "M5,12.5 L10,17 L19,7";
    internal const string NoticeDownloadGlyph = "M12,4 L12,15 M7.5,10.5 L12,15 L16.5,10.5 M5,19.5 L19,19.5";

    private Popup? noticePopup;
    private TextBlock? noticeText;
    private Path? noticeIcon;
    private Border? noticeCard;
    private DispatcherTimer? noticeTimer;

    internal void ShowNotice(string text, string glyph = NoticeDoneGlyph)
    {
        if (closed || !IsLoaded || WindowState == WindowState.Minimized) return;
        if (noticePopup is null)
        {
            noticeText = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 420 };
            noticeText.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText");
            noticeIcon = new Path { Width = 14, Height = 14, Stretch = Stretch.Uniform, StrokeThickness = 1.6, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
            noticeIcon.SetResourceReference(Shape.StrokeProperty, "ChromeText");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(noticeIcon); row.Children.Add(noticeText);
            noticeCard = new Border { Child = row, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(14, 9, 16, 9), Margin = new Thickness(8) };
            noticeCard.SetResourceReference(Border.BackgroundProperty, "ChromeRaised");
            noticeCard.SetResourceReference(Border.BorderBrushProperty, "ChromeDivider");
            System.Windows.Automation.AutomationProperties.SetLiveSetting(noticeText, System.Windows.Automation.AutomationLiveSetting.Polite);
            noticePopup = new Popup { Child = noticeCard, AllowsTransparency = true, Placement = PlacementMode.Custom, StaysOpen = true, Focusable = false,
                PlacementTarget = BrowserWorkspace, IsHitTestVisible = false,
                CustomPopupPlacementCallback = (popup, target, _) => [new CustomPopupPlacement(new Point((target.Width - popup.Width) / 2, target.Height - popup.Height - 18), PopupPrimaryAxis.None)] };
            noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
            noticeTimer.Tick += (_, _) => HideNotice();
            Deactivated += (_, _) => HideNotice();
            LocationChanged += (_, _) => HideNotice();
        }
        noticeText!.Text = text;
        noticeIcon!.Data = Geometry.Parse(glyph);
        noticeCard!.BeginAnimation(OpacityProperty, null);
        noticeCard.Opacity = 1;
        if (noticePopup.IsOpen) { noticePopup.HorizontalOffset += 0.01; noticePopup.HorizontalOffset -= 0.01; } // re-centre for the new width
        else noticePopup.IsOpen = true;
        if (!ShellMotion.GetReduceMotion(this))
            noticeCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        noticeTimer!.Stop(); noticeTimer.Start();
    }

    private void HideNotice()
    {
        noticeTimer?.Stop();
        if (noticePopup is not { IsOpen: true } || noticeCard is null) return;
        if (ShellMotion.GetReduceMotion(this)) { noticePopup.IsOpen = false; return; }
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) => { if (noticeCard.Opacity < 0.05 && noticePopup is not null) noticePopup.IsOpen = false; };
        noticeCard.BeginAnimation(OpacityProperty, fade);
    }
}
