using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Corion.Shell;

public partial class MainWindow
{
    private PhoneHandoffWindow? phoneHandoffWindow;
    private BrowserTab? phoneHandoffTab;

    private void ClosePhoneHandoff(BrowserTab? source = null)
    {
        if (source is null || ReferenceEquals(source, phoneHandoffTab)) phoneHandoffWindow?.Close();
    }

    private void SharePageToPhone(BrowserTab? source = null)
    {
        var tab = source ?? activeTab;
        if (!CanUsePageTools(tab)) return;
        var page = CurrentPage(tab!.Session.SessionId);
        if (page is null) return;
        CloseAllPopups();
        phoneHandoffWindow?.Close();
        var browser = tab.Browser;
        bool Current() => !IsShellClosed && !clearingBrowsingData && IsCurrentBrowser(tab, browser) && IsCurrent(page);
        var dialog = new PhoneHandoffWindow(this, PhoneHandoffService.Preview(page.Address), Current,
            CopyBrowserToolText, tab.IsPrivate);
        phoneHandoffWindow = dialog;
        phoneHandoffTab = tab;
        EventHandler changed = (_, _) => { if (!Current()) dialog.Close(); };
        BrowserAddressDescriptor.AddValueChanged(browser, changed);
        dialog.Closed += (_, _) =>
        {
            try { BrowserAddressDescriptor.RemoveValueChanged(browser, changed); }
            catch (Exception error) when (error is ObjectDisposedException or ArgumentException) { }
            if (ReferenceEquals(phoneHandoffWindow, dialog)) { phoneHandoffWindow = null; phoneHandoffTab = null; }
            if (!IsShellClosed && MenuButton.IsVisible) MenuButton.Focus();
        };
        dialog.Show();
    }
}

/// <summary>Owned native sharing dialog; URL/PNG stay in memory unless explicitly saved.</summary>
internal sealed class PhoneHandoffWindow : Window
{
    private readonly PhoneHandoffPreview preview;
    private readonly Func<bool> stillCurrent;
    private readonly TextBlock status;
    private readonly Image qrImage;
    private readonly Button save;
    private readonly Button generate;
    private readonly CheckBox confirmation;
    private byte[]? png;
    private int modules;
    private bool closed;
    private bool generating;
    private bool saving;
    private long operationRevision;
    private readonly CancellationTokenSource lifetime = new();

    internal PhoneHandoffWindow(MainWindow owner, PhoneHandoffPreview preview, Func<bool> stillCurrent,
        Func<string, bool> copy, bool isPrivate)
    {
        this.preview = preview;
        this.stillCurrent = stillCurrent;
        Owner = owner; Title = "Share page to phone"; Icon = owner.Icon; FontFamily = owner.FontFamily;
        Resources.MergedDictionaries.Add(owner.Resources); // before the glass, so a light theme can't override it
        InstallerToolChrome.Adopt(this); // UI preview: installer style
       
        Width = 470; MinWidth = 400; Height = 650; MinHeight = 420; ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "ChromePanel");
        SetResourceReference(ForegroundProperty, "ChromeText");
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(Label("Share page to phone", 21));
        panel.Children.Add(Label("Scan with your phone camera. Only this link is sent; accounts and cookies stay on this computer."));
        if (isPrivate) panel.Children.Add(Label("Private link: Corion keeps this code in memory only. Saving the PNG creates a file you control."));
        var address = new TextBox { Text = preview.Destination, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            MaxHeight = 100, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Style = (Style)FindResource("BookmarkDialogInput"), Margin = new Thickness(0, 0, 0, 12) };
        AutomationProperties.SetName(address, "Exact destination to share");
        panel.Children.Add(address);
        confirmation = new CheckBox { Content = "I want to share this potentially sensitive link", IsChecked = false,
            Margin = new Thickness(0, 0, 0, 10), Visibility = preview.RequiresConfirmation ? Visibility.Visible : Visibility.Collapsed };
        confirmation.SetResourceReference(ForegroundProperty, "ChromeText");
        AutomationProperties.SetName(confirmation, "Confirm sharing a potentially sensitive link");
        if (preview.RequiresConfirmation)
            panel.Children.Add(Label("This address may contain a sign-in token or signed access. Anyone who scans it may gain that access."));
        panel.Children.Add(confirmation);
        qrImage = new Image { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Center,
            UseLayoutRounding = true, SnapsToDevicePixels = true };
        RenderOptions.SetBitmapScalingMode(qrImage, BitmapScalingMode.NearestNeighbor);
        AutomationProperties.SetName(qrImage, "QR code for the displayed website link");
        panel.Children.Add(new Border { Background = Brushes.White, Padding = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Center, Child = qrImage, Margin = new Thickness(0, 0, 0, 10) });
        status = Label(preview.Error ?? "Preparing local QR code…");
        panel.Children.Add(status);
        var actions = new WrapPanel();
        generate = Button("Generate QR", async () => await GenerateAsync());
        generate.IsEnabled = preview.Error is null && !preview.RequiresConfirmation;
        generate.Visibility = preview.RequiresConfirmation ? Visibility.Visible : Visibility.Collapsed;
        actions.Children.Add(generate);
        var copyButton = Button("Copy link", () =>
        {
            if (!stillCurrent()) { Close(); return Task.CompletedTask; }
            if (preview.RequiresConfirmation && confirmation.IsChecked != true)
            { status.Text = "Confirm sharing this potentially sensitive link before copying it."; return Task.CompletedTask; }
            if (copy(preview.Destination)) status.Text = "Link copied.";
            return Task.CompletedTask;
        });
        copyButton.IsEnabled = preview.CanCopy;
        actions.Children.Add(copyButton);
        save = Button("Save PNG…", SaveAsync); save.IsEnabled = false; actions.Children.Add(save);
        confirmation.Checked += (_, _) => UpdateActions();
        confirmation.Unchecked += (_, _) =>
        {
            // Revoking consent retires every pending operation, even if it is granted again.
            operationRevision++;
            png = null; modules = 0; qrImage.Source = null;
            UpdateActions();
        };
        actions.Children.Add(Button("Close", () => { Close(); return Task.CompletedTask; }));
        panel.Children.Add(actions);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        NativeToolAccessibility.Attach(this, panel, qrImage);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        DpiChanged += (_, _) => UpdateQrSize();
        SizeChanged += (_, _) => UpdateQrSize();
        Closed += (_, _) => { closed = true; operationRevision++; lifetime.Cancel(); png = null; qrImage.Source = null; };
        Loaded += async (_, _) => { if (preview.Error is null && !preview.RequiresConfirmation) await GenerateAsync(); };
    }

    private async Task GenerateAsync()
    {
        if (generating || saving) return;
        if (closed || !stillCurrent()) { Close(); return; }
        var confirmed = confirmation.IsChecked == true;
        if (preview.RequiresConfirmation && !confirmed) return;
        var revision = ++operationRevision;
        generating = true;
        png = null; modules = 0; qrImage.Source = null;
        UpdateActions(); status.Text = "Preparing local QR code…";
        try
        {
            var encoded = await Task.Run(() => PhoneHandoffService.GeneratePng(preview, confirmed), lifetime.Token);
            if (!IsOperationCurrent(revision)) return;
            using var stream = new MemoryStream(encoded, writable: false);
            var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream; image.EndInit(); image.Freeze();
            png = encoded; modules = image.PixelWidth / PhoneHandoffService.PixelsPerModule;
            qrImage.Source = image; UpdateQrSize();
            status.Text = "Scan this code with your phone camera. It works without a Corion account.";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or QRCoder.Exceptions.DataTooLongException)
        { if (IsOperationCurrent(revision)) status.Text = "Could not generate this QR code. Copy the link instead. " + error.Message; }
        finally { generating = false; UpdateActions(); }
    }

    // These checks and the destination commit run on the dialog's UI thread.
    private bool IsOperationCurrent(long revision) => !closed && revision == operationRevision &&
        stillCurrent() && (!preview.RequiresConfirmation || confirmation.IsChecked == true);

    private void UpdateActions()
    {
        if (closed) return;
        var available = !generating && !saving && (!preview.RequiresConfirmation || confirmation.IsChecked == true);
        generate.IsEnabled = available && preview.Error is null;
        save.IsEnabled = available && png is not null;
    }

    private void UpdateQrSize()
    {
        if (modules <= 0) return;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var physicalWidth = Math.Min(320, Math.Max(180, ActualWidth - 70)) * scale;
        var pixels = Math.Max(1, Math.Floor(physicalWidth / modules));
        qrImage.Width = qrImage.Height = modules * pixels / scale;
    }

    private async Task SaveAsync()
    {
        if (generating || saving || png is null || !IsOperationCurrent(operationRevision)) return;
        var bytes = png;
        var revision = operationRevision;
        saving = true;
        UpdateActions();
        string? temporary = null;
        try
        {
            var picker = new SaveFileDialog { Title = "Save page QR code", Filter = "PNG image (*.png)|*.png",
                FileName = "corion-page-qr.png", DefaultExt = ".png", AddExtension = true, OverwritePrompt = true };
            // The native modal picker pumps UI events, so validate the original snapshot again.
            if (picker.ShowDialog(this) != true || !IsOperationCurrent(revision) || !ReferenceEquals(png, bytes)) return;
            var destination = Path.GetFullPath(picker.FileName);
            var temporaryPath = destination + ".corion-" + Guid.NewGuid().ToString("N") + ".tmp";
            temporary = temporaryPath;
            await Task.Run(() =>
            {
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            }, lifetime.Token);
            // No await between this fence and the move: consent cannot change through UI reentry.
            if (!IsOperationCurrent(revision) || !ReferenceEquals(png, bytes)) return;
            File.Move(temporaryPath, destination, overwrite: true);
            status.Text = "QR image saved.";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { if (IsOperationCurrent(revision)) status.Text = "Could not save the image. " + error.Message; }
        finally
        {
            try { if (temporary is not null && File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            saving = false;
            UpdateActions();
        }
    }

    private TextBlock Label(string text, double size = 13)
    {
        var label = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "ChromeText"); return label;
    }
    private Button Button(string text, Func<Task> action)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 6),
            Style = (Style)FindResource("BookmarkDialogButton") };
        AutomationProperties.SetName(button, text);
        // An async void click handler must not let an unexpected failure reach the fatal dispatcher handler.
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (IsLoaded) status.Text = "That action could not finish. " + error.Message; CrashLog.Write(text + " failed", error); }
        };
        return button;
    }
}
