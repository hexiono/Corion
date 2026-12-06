using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Corion.Shell;

/// <summary>
/// Brings saved logins from a browser that locks them to itself (Edge, Brave, Chrome "v20"; Firefox).
/// The person exports them in that browser (it asks for their Windows PIN); Corion reads the exported
/// file once, saves the logins in its own encrypted vault and offers to delete the file.
/// </summary>
internal sealed class LoginImportWindow : CorionStyledWindow
{
    private static readonly (string Id, string Name, string Exe, string Address)[] Browsers =
    {
        ("edge", "Microsoft Edge", "msedge.exe", "edge://settings/passwords"),
        ("brave", "Brave", "brave.exe", "brave://password-manager/settings"),
        ("chrome", "Google Chrome", "chrome.exe", "chrome://password-manager/settings"),
        ("vivaldi", "Vivaldi", "vivaldi.exe", "vivaldi://password-manager/settings"),
        ("opera", "Opera", "opera.exe", "opera://settings/passwords"),
        ("operagx", "Opera GX", "opera.exe", "opera://settings/passwords"),
        ("firefox", "Firefox", "firefox.exe", "about:logins"),
    };

    private readonly LoginVault vault;
    private readonly TextBlock status;

    /// <param name="locked">Browsers (id, number of logins) to show; empty shows every one found on this PC.</param>
    internal LoginImportWindow(Window owner, LoginVault vault, IReadOnlyList<(string Id, int Count)> locked) : base(owner, "Bring your saved logins", 560, 420)
    {
        this.vault = vault;
        SizeToContent = SizeToContent.Height; MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 60);
        SetVeil(1);
        var layout = new StackPanel { Margin = new Thickness(40, 6, 36, 28) };
        layout.Children.Add(Heading("Bring your saved logins", 24));
        var why = Body("These browsers let nobody else open their passwords, so export them there once. Windows asks for your PIN, then Corion takes the file.", Muted, 13.5);
        why.Margin = new Thickness(0, 6, 0, 16);
        layout.Children.Add(why);

        foreach (var browser in Browsers)
        {
            var count = locked.FirstOrDefault(entry => entry.Id == browser.Id).Count;
            var exe = Find(browser.Exe, browser.Id);
            if (locked.Count > 0 ? count == 0 : exe is null) continue;
            layout.Children.Add(BrowserRow(browser.Name, browser.Address, exe, count));
        }

        var step = Body("Then choose the exported .csv file. It stays on this PC; nothing is sent anywhere.", Muted, 13.5);
        step.Margin = new Thickness(0, 8, 0, 0);
        layout.Children.Add(step);
        status = Body("", Ink, 13.5); status.Margin = new Thickness(0, 10, 0, 0); status.Visibility = Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status, System.Windows.Automation.AutomationLiveSetting.Polite);
        layout.Children.Add(status);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var done = Secondary("Done", Close); done.IsCancel = true; done.Margin = new Thickness(0, 0, 12, 0);
        var choose = Primary("Choose the file…", ChooseFile);
        actions.Children.Add(done); actions.Children.Add(choose);
        layout.Children.Add(actions);
        // Many browsers found on a short screen: the window stops at the screen height and the content scrolls.
        Show(new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        NativeToolAccessibility.Attach(this, layout);
        Loaded += (_, _) => choose.Focus();
    }

    private FrameworkElement BrowserRow(string name, string address, string? exe, int count)
    {
        var card = new Border { CornerRadius = new CornerRadius(14), Background = Card, BorderBrush = Hairline, BorderThickness = new Thickness(1), Padding = new Thickness(18, 12, 12, 12), Margin = new Thickness(0, 0, 0, 8) };
        var row = new DockPanel();
        var open = Secondary(exe is null ? "Copy address" : "Open " + name, () => OpenBrowser(name, address, exe));
        open.Height = 36; open.FontSize = 13; open.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(open, Dock.Right); row.Children.Add(open);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = count > 0 ? $"{name} · {count:N0} login{(count == 1 ? "" : "s")}" : name, Foreground = Ink, FontSize = 14, FontWeight = FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = address, Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 3, 0, 0) });
        row.Children.Add(text);
        card.Child = row;
        return card;
    }

    // Browsers don't open their own settings pages from outside, so the address goes on the clipboard.
    private void OpenBrowser(string name, string address, string? exe)
    {
        var copied = true;
        try { Clipboard.SetText(address); } catch (COMException) { copied = false; }
        if (exe is not null)
            try { using var _ = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false }); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { Say(name + " did not open. " + error.Message); return; }
        Say((copied ? $"The address is copied. In {name}, paste it into the address bar" : $"In {name}, open {address}") + ", choose Export passwords, then come back here.");
    }

    private void Say(string text) { status.Text = text; status.Visibility = Visibility.Visible; }

    private void ChooseFile()
    {
        var dialog = new OpenFileDialog { Title = "Choose the exported passwords", Filter = "Password export (*.csv)|*.csv", CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var (rows, skipped) = LoginCsv.Read(dialog.FileName);
            var added = 0;
            string? stopped = null;
            foreach (var row in rows)
            {
                try { vault.Save(row.Origin, row.Username, row.Password); added++; }
                catch (InvalidOperationException error) { stopped = error.Message; break; }
                catch (ArgumentException) { skipped++; }
            }
            rows.Clear(); // drop the plain passwords now
            var result = $"{added:N0} login{(added == 1 ? "" : "s")} brought in.";
            if (skipped > 0) result += $" {skipped:N0} skipped (not HTTPS, or no username or password).";
            if (stopped is not null) result += " " + stopped;
            Say(result);
            if (added > 0 && stopped is null) OfferDelete(dialog.FileName, result);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException or System.Security.Cryptography.CryptographicException)
        {
            Say("The file could not be read. " + error.Message);
        }
    }

    private void OfferDelete(string file, string result)
    {
        if (CorionMessageBox.Show(this, result + "\n\nDelete " + Path.GetFileName(file) + "? Anyone who opens it can read your passwords. It is deleted for good, not moved to the Recycle Bin.",
            "Delete the exported file", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) != MessageBoxResult.Yes) return;
        try { File.Delete(file); Say(result + " The exported file is deleted."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Say(result + " The file could not be deleted, please delete it yourself. " + error.Message); }
    }

    private static string? Find(string exe, string id)
    {
        if (id is "opera" or "operagx")
        {
            var opera = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", id == "opera" ? "Opera" : "Opera GX", "opera.exe");
            return File.Exists(opera) ? opera : null;
        }
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            try
            {
                using var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
                if ((key?.GetValue(null) as string)?.Trim('"') is { Length: > 0 } path && File.Exists(path)) return path;
            }
            catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return null;
    }
}

public partial class MainWindow
{
    internal void OpenLoginImport(IReadOnlyList<(string Id, int Count)>? locked = null)
    {
        if (closed || clearingBrowsingData || IsPrivateWindow) return;
        try { new LoginImportWindow(this, loginVault, locked ?? []).ShowDialog(); }
        catch (Exception error) when (error is InvalidOperationException or IOException) { CrashLog.Write("Login import window", error); }
    }
}
