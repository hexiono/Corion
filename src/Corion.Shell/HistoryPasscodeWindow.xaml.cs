using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Corion.Shell;

public partial class HistoryPasscodeWindow : Window
{
    private readonly HistoryPasscodeAction action;
    private readonly Func<string, string, Task> apply;
    private bool busy;

    internal HistoryPasscodeWindow(HistoryPasscodeAction action, Func<string, string, Task> apply)
    {
        InitializeComponent();
        InstallerToolChrome.Adopt(this); // UI preview: installer style
        this.action = action;
        this.apply = apply;
        Heading.Text = action switch
        {
            HistoryPasscodeAction.Enable => "Lock Search History",
            HistoryPasscodeAction.Change => "Change history passcode",
            HistoryPasscodeAction.Disable => "Remove history lock",
            _ => "Unlock Search History"
        };
        Title = Heading.Text + " — Corion";
        SubmitButton.Content = action switch { HistoryPasscodeAction.Enable => "Enable lock", HistoryPasscodeAction.Change => "Save code",
            HistoryPasscodeAction.Disable => "Remove lock", _ => "Unlock" };
        CurrentGroup.Visibility = action == HistoryPasscodeAction.Enable ? Visibility.Collapsed : Visibility.Visible;
        NewGroup.Visibility = action is HistoryPasscodeAction.Enable or HistoryPasscodeAction.Change ? Visibility.Visible : Visibility.Collapsed;
        if (action == HistoryPasscodeAction.Unlock) CurrentLabel.Content = "_Passcode";
        foreach (var box in new[] { CurrentBox, NewBox, ConfirmBox }) DataObject.AddPastingHandler(box, PasteDigitsOnly);
        Loaded += (_, _) => { if (action == HistoryPasscodeAction.Enable) NewBox.Focus(); else CurrentBox.Focus(); };
        Closed += (_, _) => { CurrentBox.Clear(); NewBox.Clear(); ConfirmBox.Clear(); };
    }
    private void DigitsOnly(object sender, TextCompositionEventArgs e) => e.Handled = e.Text.Any(character => character is < '0' or > '9');
    private void PasteDigitsOnly(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || text.Length is 0 or > 5 ||
            text.Any(character => character is < '0' or > '9')) e.CancelCommand();
    }
    protected override void OnClosing(CancelEventArgs e) { if (busy) e.Cancel = true; base.OnClosing(e); }
    private async void SubmitClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        try
        {
            if (action != HistoryPasscodeAction.Enable) HistoryLockStore.ValidateCode(CurrentBox.Password);
            if (action is HistoryPasscodeAction.Enable or HistoryPasscodeAction.Change)
            {
                HistoryLockStore.ValidateCode(NewBox.Password);
                if (NewBox.Password != ConfirmBox.Password) throw new ArgumentException("The new passcodes do not match.");
            }
            busy = true;
            CurrentBox.IsEnabled = NewBox.IsEnabled = ConfirmBox.IsEnabled = CancelButton.IsEnabled = SubmitButton.IsEnabled = false;
            ErrorMessage.Text = "Checking…";
            await apply(CurrentBox.Password, NewBox.Password);
            busy = false;
            DialogResult = true;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        { ErrorMessage.Text = error.Message; CurrentBox.Clear(); }
        catch { ErrorMessage.Text = "The history lock could not be saved. Check access to your local Corion data folder."; }
        finally
        {
            busy = false;
            CurrentBox.IsEnabled = NewBox.IsEnabled = ConfirmBox.IsEnabled = CancelButton.IsEnabled = SubmitButton.IsEnabled = true;
            // The boxes were disabled while checking, which moved keyboard focus off them; put it back so the code can be retyped.
            if (DialogResult != true) (action == HistoryPasscodeAction.Enable ? NewBox : CurrentBox).Focus();
        }
    }
}
