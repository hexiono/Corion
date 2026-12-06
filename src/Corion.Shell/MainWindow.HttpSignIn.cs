using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using CefSharp;

namespace Corion.Shell;

/// <summary>
/// HTTP Basic / Digest sign-in (routers, intranets, staging sites). Without a GetAuthCredentials answer Chromium
/// refused every challenge and only the 401 page showed (Corion-UI issue 111). Nothing is saved: the page's own
/// session keeps the sign-in until the profile's data is cleared.
/// </summary>
public partial class MainWindow
{
    /// <summary>CEF IO thread. True: Corion asks and answers the callback later.</summary>
    private bool RequestHttpSignIn(TabWebBrowser browser, string originUrl, bool isProxy, string host, int port, IAuthCallback callback)
    {
        if (closed || Dispatcher.HasShutdownStarted) return false;
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            var answered = false;
            void Answer(string? user, string? password)
            {
                if (answered) return;
                answered = true;
                try { if (user is null) callback.Cancel(); else callback.Continue(user, password ?? ""); }
                catch (ObjectDisposedException) { }
                finally { callback.Dispose(); }
            }
            var tab = tabs.FirstOrDefault(entry => entry.Browser == browser);
            if (closed || tab is null || browser.IsDisposed) { Answer(null, null); return; }
            if (tab != activeTab) SelectTab(tab);
            var secure = Uri.TryCreate(originUrl, UriKind.Absolute, out var origin) && origin.Scheme == Uri.UriSchemeHttps;
            var window = new HttpSignInWindow(this, isProxy ? "The proxy " + host + ":" + port : (secure ? "https://" : "http://") + host + (port is 80 or 443 ? "" : ":" + port),
                isProxy, !isProxy && !secure);
            window.Answered += Answer;
            window.Closed += (_, _) => Answer(null, null);
            window.Show();
        }));
        return true;
    }

    private sealed class HttpSignInWindow : EverydayToolWindow
    {
        internal event Action<string?, string?>? Answered;

        internal HttpSignInWindow(Window owner, string site, bool proxy, bool plainHttp) : base(owner, "Sign in", 460, 430)
        {
            MinHeight = 380; ResizeMode = ResizeMode.NoResize;
            var panel = new StackPanel();
            panel.Children.Add(Label("Sign in", true));
            panel.Children.Add(Label(site + (proxy ? " needs a user name and password." : " asks for a user name and password.")));
            if (plainHttp) panel.Children.Add(Label("Your connection to this site is not private, so the password is sent without encryption."));
            var user = Input("User name", 256); user.Margin = new Thickness(0, 8, 0, 10);
            var password = new PasswordBox { MaxLength = 256, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 16) };
            password.SetResourceReference(BackgroundProperty, "ChromeInput"); password.SetResourceReference(ForegroundProperty, "ChromeText");
            password.SetResourceReference(PasswordBox.CaretBrushProperty, "ChromeText"); password.SetResourceReference(BorderBrushProperty, "ChromeDivider");
            AutomationProperties.SetName(password, "Password");
            panel.Children.Add(Label("User name")); panel.Children.Add(user);
            panel.Children.Add(Label("Password")); panel.Children.Add(password);
            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            var signIn = ActionButton("Sign in", () => { Answered?.Invoke(user.Text, password.Password); Close(); }); signIn.IsDefault = true;
            var cancel = ActionButton("Cancel", Close); cancel.IsCancel = true;
            buttons.Children.Add(signIn); buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Loaded += (_, _) => user.Focus();
        }
    }
}
