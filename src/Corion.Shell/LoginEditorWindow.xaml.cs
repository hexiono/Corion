using System.Windows;

namespace Corion.Shell;

public partial class LoginEditorWindow : Window
{
    private readonly Action<string, string, string> save;

    internal LoginEditorWindow(string origin, string username, string password,
        bool lockSite, Action<string, string, string> save)
    {
        InitializeComponent();
        InstallerToolChrome.Adopt(this); // UI preview: installer style
        this.save = save;
        SiteBox.Text = origin;
        SiteBox.IsReadOnly = lockSite;
        UsernameBox.Text = username;
        SecretBox.Password = password;
        Loaded += (_, _) => { if (origin.Length == 0) SiteBox.Focus(); else UsernameBox.Focus(); };
        Closed += (_, _) => SecretBox.Clear();
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            save(SiteBox.Text, UsernameBox.Text, SecretBox.Password);
            SecretBox.Clear();
            DialogResult = true;
        }
        catch (ArgumentException error) { ErrorMessage.Text = error.Message; }
        catch { ErrorMessage.Text = "The login could not be saved. Check access to your local Corion data folder."; }
    }
}
