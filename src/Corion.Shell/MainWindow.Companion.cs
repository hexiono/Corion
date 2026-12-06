using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Corion.Shell;

// The caveman friend belongs to the normal window used last; there is only ever one of him.
public partial class MainWindow
{
    private static CaveCompanion? companion;
    private static MainWindow? companionHome;
    private static string companionLook = "";
    private bool companionWatched;

    internal bool CompanionVoice => settings.Current.CompanionVoice;
    internal bool CompanionHasAgent => settings.Current.AiHunting && Hunting.AnyConnected && !ProfileRules.IsOff("hunting");

    private void UpdateCompanion()
    {
        if (!companionWatched)
        {
            companionWatched = true;
            Activated += (_, _) => UpdateCompanion();
            StateChanged += (_, _) => Dispatcher.BeginInvoke(UpdateCompanion, System.Windows.Threading.DispatcherPriority.Background);
            LocationChanged += (_, _) => SettleCompanion();
            SizeChanged += (_, _) => { SettleCompanion(); Dispatcher.BeginInvoke(UpdateCompanion, System.Windows.Threading.DispatcherPriority.Background); };
            Closed += (_, _) => { if (companionHome == this) { companion = null; companionHome = null; } };
        }
        var wanted = settings.Current.Companion && !IsPrivateWindow && !closed && IsVisible && !isFullscreen && pageFullscreenTab is null && WindowState != WindowState.Minimized;
        var look = settings.Current.CompanionSize + settings.Current.CompanionFurs;
        if (companionHome == this && (!wanted || companionLook != look)) { var going = companion; companion = null; companionHome = null; going?.Close(); }
        if (!wanted || companionHome == this || companionHome is { IsActive: true }) return;
        companion?.Close();
        companionHome = this; companionLook = look;
        companion = new CaveCompanion(this, settings.Current.CompanionSize, int.TryParse(settings.Current.CompanionFurs, out var furs) ? furs : 0);
        companion.Show();
    }

    private void SettleCompanion() { if (companionHome == this) companion?.Settle(); }

    /// <summary>Whether any agent is working in this profile, and whether it waits for a yes.</summary>
    internal static (bool Busy, bool Waiting) HuntingState()
    {
        bool busy = false, waiting = false;
        foreach (var window in Application.Current.Windows.OfType<MainWindow>())
            foreach (var view in window.huntingViews.Values) { busy |= view.Asking is not null; waiting |= view.Confirm is { Task.IsCompleted: false }; }
        return (busy, waiting);
    }

    internal void ShowWorkingHunt()
    {
        foreach (var window in Application.Current.Windows.OfType<MainWindow>())
            foreach (var (tab, view) in window.huntingViews)
                if (view.Asking is not null && window.tabs.Contains(tab)) { window.SelectTab(tab); window.Activate(); return; }
        OpenAiHunting();
    }

    internal void OpenCompanionSettings() => OpenSettingsTab("companion");
    internal void SendCompanionHome() { try { settings.Update("companion", false); } catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException) { CrashLog.Write("The companion could not be turned off", error); } }

    internal void OpenCompanionTask(CaveCompanion from)
    {
        if (closed || clearingBrowsingData) return;
        if (!CompanionHasAgent) { OpenAiHunting("#connect"); return; }
        var window = new CompanionTaskWindow(this, AiHunting.NameOf(Hunting.Default));
        if (window.ShowDialog() != true || window.Task.Length == 0) return;
        from.TaskGiven();
        OpenAiHunting("#ask=" + Uri.EscapeDataString(window.Task));
    }
}

/// <summary>"What is the task?" A few words, straight to the connected agent.</summary>
internal sealed class CompanionTaskWindow : CorionStyledWindow
{
    private readonly TextBox words = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 4000, Height = 110, Padding = new Thickness(12, 9, 12, 9), FontSize = 14, Background = System.Windows.Media.Brushes.Transparent, Foreground = Ink, CaretBrush = Ink, BorderThickness = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    internal string Task { get; private set; } = "";

    internal CompanionTaskWindow(Window owner, string agent) : base(owner, "Caveman friend", 480, 336)
    {
        var body = new StackPanel { Margin = new Thickness(28, 2, 28, 22) };
        body.Children.Add(Heading("What is the task?", 24));
        var lead = Body("Code, work or a question. " + agent + " does the thinking; he sharpens the axe until it is done.", Muted, 13.5); lead.Margin = new Thickness(0, 4, 0, 14); body.Children.Add(lead);
        AutomationProperties.SetName(words, "Task"); body.Children.Add(Round(words));
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = Secondary("Cancel", Close); cancel.Margin = new Thickness(0, 0, 10, 0); row.Children.Add(cancel);
        row.Children.Add(Primary("Go hunt", () => { Task = words.Text.Trim(); if (Task.Length > 0) DialogResult = true; else words.Focus(); }));
        body.Children.Add(row);
        words.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control) { e.Handled = true; Task = words.Text.Trim(); if (Task.Length > 0) DialogResult = true; } };
        Show(body);
        Loaded += (_, _) => words.Focus();
    }
}
