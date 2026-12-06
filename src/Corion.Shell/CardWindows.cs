using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Security.Credentials;
using Path = System.Windows.Shapes.Path;

namespace Corion.Shell;

/// <summary>Windows Hello: fingerprint, face or the Windows PIN. The key is a signature only this PC's Hello can make.</summary>
internal static class HelloKey
{
    private static string Name => "Corion.Cards." + (ProfilePaths.CurrentId ?? "default") + (AppEdition.Id == "Corion" ? "" : "." + AppEdition.Id);
    internal static async Task<bool> IsReadyAsync() { try { return await KeyCredentialManager.IsSupportedAsync(); } catch (Exception error) when (error is COMException or InvalidOperationException or NotSupportedException) { return false; } }

    /// <summary>The key for this salt, or what went wrong. "create" makes a new Hello credential and checks that signing repeats.</summary>
    internal static async Task<(byte[]? Key, string? Problem)> AskAsync(byte[] salt, bool create)
    {
        using var front = new BringPromptForward();
        try
        {
            KeyCredentialRetrievalResult found;
            found = await KeyCredentialManager.OpenAsync(Name);
            if (found.Status != KeyCredentialStatus.Success)
            {
                if (!create) return (null, "Windows no longer knows this key. Use another way in.");
                found = await KeyCredentialManager.RequestCreateAsync(Name, KeyCredentialCreationOption.FailIfExists);
            }
            if (found.Status != KeyCredentialStatus.Success) return (null, Words(found.Status));
            var challenge = Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(salt);
            async Task<(byte[]?, string?)> Sign()
            {
                var signed = await found.Credential.RequestSignAsync(challenge);
                if (signed.Status != KeyCredentialStatus.Success) return (null, Words(signed.Status));
                Windows.Security.Cryptography.CryptographicBuffer.CopyToByteArray(signed.Result, out var bytes); return (bytes, null);
            }
            var (first, problem) = await Sign();
            if (first is null) return (null, problem);
            if (create)
            {
                var (second, again) = await Sign();
                if (second is null) return (null, again);
                if (!CryptographicOperations.FixedTimeEquals(first, second)) return (null, "This PC's Windows Hello can't hold a key like this. Use a password instead.");
                CryptographicOperations.ZeroMemory(second);
            }
            try { return (CardVault.KeyFromSignature(first, salt), null); } finally { CryptographicOperations.ZeroMemory(first); }
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException) { return (null, "Windows Hello could not be used. " + error.Message); }
    }

    internal static async Task ForgetAsync() { try { await KeyCredentialManager.DeleteAsync(Name); } catch (Exception error) when (error is COMException or InvalidOperationException) { } }

    private static string Words(KeyCredentialStatus status) => status switch
    {
        KeyCredentialStatus.UserCanceled => "Cancelled.", KeyCredentialStatus.UserPrefersPassword => "Use a password instead.",
        KeyCredentialStatus.SecurityDeviceLocked => "Windows Hello is locked for now. Sign in to Windows again.", _ => "Windows Hello is not set up on this PC."
    };

    // Windows opens this prompt behind a desktop program; it belongs in front.
    private sealed class BringPromptForward : IDisposable
    {
        private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
        private int tries;
        internal BringPromptForward() { timer.Tick += (_, _) => { if (FindWindow("Credential Dialog Xaml Host", null) is var prompt && prompt != 0) { SetForegroundWindow(prompt); timer.Stop(); } else if (++tries > 60) timer.Stop(); }; timer.Start(); }
        public void Dispose() => timer.Stop();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string name, string? title);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint window);
    }
}

internal static class ComputerPassword
{
    /// <summary>Whether Windows accepts this as the signed-in account's password. Asked once, when the way is added.</summary>
    internal static bool IsRight(string password)
    {
        foreach (var kind in new[] { 2, 3 }) // interactive, then network
            if (LogonUser(Environment.UserName, Environment.UserDomainName, password, kind, 0, out var token)) { CloseHandle(token); return true; }
        return false;
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "LogonUserW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool LogonUser(string user, string domain, string password, int type, int provider, out nint token);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(nint handle);
}

/// <summary>Shared look of the vault's windows: a cave closed by a boulder, with him in front of it.</summary>
internal abstract class VaultWindow : CorionStyledWindow
{
    protected readonly TextBlock Notice = new() { Foreground = CaveStage.Ochre, FontSize = 13, TextWrapping = TextWrapping.Wrap, MinHeight = 20, Margin = new Thickness(0, 10, 0, 0) };
    protected bool Opening, Wrong;
    private readonly DispatcherTimer leave = new() { Interval = TimeSpan.FromMinutes(2) };

    protected VaultWindow(Window owner, string title, double width, double height) : base(owner, title, width, height)
    {
        AutomationProperties.SetLiveSetting(Notice, AutomationLiveSetting.Assertive);
        // Left alone for two minutes it closes, and the vault with it.
        leave.Tick += (_, _) => Close(); PreviewMouseMove += (_, _) => Stay(); PreviewKeyDown += (_, _) => Stay();
        Loaded += (_, _) => leave.Start(); Closed += (_, _) => leave.Stop();
    }

    // Typing in a window opened from the vault (add, edit) is not leaving the vault alone.
    private void Stay() { leave.Stop(); leave.Start(); (Owner as VaultWindow)?.Stay(); }

    protected Border Scene(double width)
    {
        var slide = 0.0;
        var stage = new CaveStage(width, 132, 116, scene =>
        {
            scene.Children.Add(new Path { Data = Geometry.Parse($"M0,116 C100,112 {width - 120},120 {width},116 L{width},132 L0,132 Z"), Fill = CaveStage.Dark });
            if (Opening) slide = Math.Min(70, slide + 14);
            scene.Add(new Path { Data = Geometry.Parse("M0,98 C2,40 28,8 60,6 C94,8 118,40 122,98 Z"), Fill = Frozen("#F0090706"), Stroke = CaveStage.StoneGrey, StrokeThickness = 5 }, width / 2 + 6, 18);
            var boulder = CaveStage.Rock(11, 96, CaveStage.StoneGrey); scene.Add(boulder, width / 2 + 20 + slide, 30);
            for (var k = 0; k < 3; k++) scene.Add(new Path { Data = Geometry.Parse("M0,0 L8,9 L5,16"), Stroke = CaveStage.Dark, StrokeThickness = 1.6 }, width / 2 + 46 + k * 18 + slide, 50 + k * 10);
            scene.Man(Opening ? CavePoses.Throw() : Wrong && scene.Tick % 20 < 10 ? CavePoses.Windup() : CavePoses.Stand(), width / 2 - 70);
        }) { ManScale = .6 };
        var wall = new Border { Width = width, Height = 132, CornerRadius = new CornerRadius(12), Background = stage.Background, Child = stage }; stage.Background = null;
        Closed += (_, _) => stage.Moving = false;
        return wall;
    }

    protected static PasswordBox Secret(string name)
    {
        var box = new PasswordBox { MaxLength = 200, FontSize = 16, Height = 46, Padding = new Thickness(13, 4, 13, 4), VerticalContentAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Foreground = Ink, CaretBrush = Ink, BorderThickness = new Thickness(0) };
        AutomationProperties.SetName(box, name); return box;
    }

    protected static TextBox Field(string name, int longest, double size = 15)
    {
        var box = new TextBox { MaxLength = longest, FontSize = size, Height = 44, Padding = new Thickness(13, 4, 13, 4), VerticalContentAlignment = VerticalAlignment.Center, Background = Brushes.Transparent, Foreground = Ink, CaretBrush = Ink, BorderThickness = new Thickness(0) };
        AutomationProperties.SetName(box, name); return box;
    }

    protected static TextBlock Small(string text, double top = 12) => new() { Text = text, Foreground = Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 6) };

    /// <summary>A row to pick: drawing, name, a few words.</summary>
    protected static Border Choice(string drawing, string title, string text, Action run, bool enabled = true)
    {
        var icon = new Path { Data = Geometry.Parse(drawing), Width = 24, Height = 24, Stretch = Stretch.Uniform, Stroke = CaveStage.Ochre, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Center };
        var words = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = title, Foreground = Ink, FontSize = 14, FontWeight = FontWeights.SemiBold });
        words.Children.Add(new TextBlock { Text = text, Foreground = Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
        var line = new DockPanel(); DockPanel.SetDock(icon, Dock.Left); line.Children.Add(icon); line.Children.Add(words);
        var row = new Border { Child = line, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), BorderBrush = Line, Background = Card, Padding = new Thickness(16, 11, 16, 11), Margin = new Thickness(0, 0, 0, 8), Cursor = Cursors.Hand, Focusable = enabled, IsEnabled = enabled, Opacity = enabled ? 1 : .45, FocusVisualStyle = null };
        AutomationProperties.SetName(row, title + ". " + text);
        void Edge(bool on) => row.BorderBrush = on ? Ink : Line;
        row.MouseEnter += (_, _) => Edge(true); row.MouseLeave += (_, _) => Edge(row.IsKeyboardFocused); row.GotKeyboardFocus += (_, _) => Edge(true); row.LostKeyboardFocus += (_, _) => Edge(row.IsMouseOver);
        row.MouseLeftButtonUp += (_, e) => { e.Handled = true; run(); };
        row.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; run(); } };
        return row;
    }

    internal static string Drawing(string kind) => kind switch
    {
        CardVault.Hello => "M12,4 A7,7 0 0 1 19,11 L19,14 M5,16 C5,14 5,12 5,11 A7,7 0 0 1 9,4.6 M8.5,19 C9,16 8.5,13 8.5,11 A3.5,3.5 0 0 1 15.5,11 C15.5,15 15,18 14,20.5 M12,11 C12,15 12,18 11,21",
        CardVault.Computer => "M3,5 L21,5 L21,16 L3,16 Z M9,20 L15,20 M12,16 L12,20", CardVault.Words => "M4,18 L9,6 L14,18 M6,14 L12,14 M16,18 A3,3 0 1 1 20,14 L20,18",
        "code" => "M7,3 L17,3 L17,21 L7,21 Z M11,18 L13,18 M10,7 L14,7 M10,10 L14,10", _ => "M6,11 L18,11 L18,20 L6,20 Z M8.5,11 L8.5,8 A3.5,3.5 0 0 1 15.5,8 L15.5,11 M12,14.500 L12,17"
    };
}

/// <summary>Opens the vault: the ways that were set up, then the authenticator's code if there is one.</summary>
internal sealed class VaultUnlockWindow : VaultWindow
{
    private readonly CardVault vault; private readonly StackPanel body = new() { Width = 400, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly string why; private bool busy;
    internal OpenVault? Opened { get; private set; }

    private VaultUnlockWindow(Window owner, CardVault vault, string why) : base(owner, "Payment cards", 460, 560)
    {
        this.vault = vault; this.why = why;
        Show(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 4, 0, 16) });
        var ways = vault.Look().Ways;
        if (ways.Length == 1) Ask(ways[0]); else Choose(ways);
        Closed += (_, _) => { if (DialogResult != true) { Opened?.Dispose(); Opened = null; } };
    }

    internal static OpenVault? Open(Window owner, CardVault vault, string why)
    {
        var window = new VaultUnlockWindow(owner, vault, why);
        return window.ShowDialog() == true ? window.Opened : null;
    }

    private void Head(string title, string text)
    {
        body.Children.Clear(); Notice.Text = "";
        if (Notice.Parent is Panel old) old.Children.Remove(Notice);
        body.Children.Add(Scene(400));
        var heading = Heading(title, 22); heading.Margin = new Thickness(0, 14, 0, 4); body.Children.Add(heading);
        body.Children.Add(Small(text, 0));
    }

    private void Choose(UnlockWay[] ways)
    {
        Head("Open the vault", why);
        foreach (var way in ways) body.Children.Add(Choice(Drawing(way.Kind), way.Title, Hint(way.Kind), () => Ask(way)));
        body.Children.Add(Notice);
    }

    private static string Hint(string kind) => kind switch { CardVault.Hello => "Windows Hello on this PC", CardVault.Computer => "What you sign in to Windows with", CardVault.Words => "Your secret words", _ => "The one you made for this vault" };

    private async void Ask(UnlockWay way)
    {
        Head("Open the vault", why);
        if (way.Kind == CardVault.Hello)
        {
            body.Children.Add(Small("Windows asks for your fingerprint, face or PIN.", 4)); body.Children.Add(Notice); Buttons("Ask again", () => Ask(way));
            if (busy) return;
            busy = true; var (key, problem) = await HelloKey.AskAsync(vault.SaltOf(way.Id), create: false); busy = false;
            if (key is null) { Notice.Text = problem; return; }
            Try(way, key); return;
        }
        var secret = Secret(way.Title); body.Children.Add(Round(secret)); body.Children.Add(Notice);
        Buttons("Open", async () =>
        {
            if (busy || secret.Password.Length == 0) return;
            if (vault.Wait() is { } left) { Notice.Text = "Too many wrong tries. Wait " + Math.Ceiling(left.TotalSeconds) + " seconds."; return; }
            busy = true; Notice.Text = "Opening…"; var typed = way.Kind == CardVault.Words ? VaultSetupWindow.Tidy(secret.Password) : secret.Password; var salt = vault.SaltOf(way.Id);
            var key = await Task.Run(() => CardVault.KeyFromText(typed, salt)); busy = false;
            Try(way, key); if (Opened is null) { secret.Clear(); secret.Focus(); }
        });
        _ = Dispatcher.BeginInvoke(() => secret.Focus(), DispatcherPriority.Input);
    }

    private void Buttons(string go, Action run)
    {
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var ways = vault.Look().Ways;
        if (ways.Length > 1) { var other = Secondary("Another way", () => Choose(ways)); DockPanel.SetDock(other, Dock.Left); row.Children.Add(other); }
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = Secondary("Cancel", Close); cancel.Margin = new Thickness(0, 0, 10, 0); right.Children.Add(cancel);
        var button = Primary(go, run); button.IsDefault = true; right.Children.Add(button); row.Children.Add(right);
        body.Children.Add(row);
    }

    private void Try(UnlockWay way, byte[] key)
    {
        try { Opened = vault.Open(way.Id, key); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or CryptographicException or System.Text.Json.JsonException) { Notice.Text = error is CryptographicException ? "The vault could not be read on this Windows account." : error.Message; return; }
        if (Opened is null) { Wrong = true; Notice.Text = vault.Wait() is not null ? "Wrong again. Wait 30 seconds." : "That is not it."; return; }
        if (Opened.Passed) { Done(); return; }
        Head("And the code", "The six digits your authenticator app shows now.");
        var code = Field("Code", 6, 22); code.HorizontalContentAlignment = HorizontalAlignment.Center; body.Children.Add(Round(code)); body.Children.Add(Notice);
        Buttons("Open", () => { if (Opened is { } open && open.CheckCode(CardNumbers.Digits(code.Text))) Done(); else { Wrong = true; Notice.Text = "That code is not right. Codes change every 30 seconds."; code.Clear(); code.Focus(); } });
        _ = Dispatcher.BeginInvoke(() => code.Focus(), DispatcherPriority.Input);
    }

    private async void Done() { Opening = true; await Task.Delay(Motion ? 420 : 0); if (IsVisible) DialogResult = true; }
}

/// <summary>Adds a way in: for a new vault, or one more for an open one.</summary>
internal sealed class VaultSetupWindow : VaultWindow
{
    private readonly CardVault vault; private readonly OpenVault? open;
    private readonly StackPanel body = new() { Width = 420, HorizontalAlignment = HorizontalAlignment.Center };
    internal OpenVault? Made { get; private set; }

    private VaultSetupWindow(Window owner, CardVault vault, OpenVault? open) : base(owner, "Payment cards", 480, 650)
    {
        this.vault = vault; this.open = open;
        Show(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 4, 0, 16) });
        Choose();
        Closed += (_, _) => { if (DialogResult != true) Made?.Dispose(); };
    }

    /// <summary>A new vault, opened; null when the person stopped.</summary>
    internal static OpenVault? Create(Window owner, CardVault vault) { var window = new VaultSetupWindow(owner, vault, null); return window.ShowDialog() == true ? window.Made : null; }
    internal static bool Add(Window owner, CardVault vault, OpenVault open) => new VaultSetupWindow(owner, vault, open).ShowDialog() == true;
#if DEBUG
    internal static VaultSetupWindow ForPicture(Window owner, CardVault vault) => new(owner, vault, null);
#endif

    private void Head(string title, string text)
    {
        body.Children.Clear(); Notice.Text = "";
        if (Notice.Parent is Panel old) old.Children.Remove(Notice);
        body.Children.Add(Scene(420));
        var heading = Heading(title, 22); heading.Margin = new Thickness(0, 14, 0, 4); body.Children.Add(heading);
        var lead = Small(text, 0); lead.Margin = new Thickness(0, 0, 0, 14); body.Children.Add(lead);
    }

    private async void Choose()
    {
        Head(open is null ? "How should it open?" : "Another way in", open is null ? "Your cards can only be read with what you choose here. There is no reset and no way around it: lose every way in and the cards are gone." : "Any one of the ways opens the vault.");
        var hello = Choice(Drawing(CardVault.Hello), "Fingerprint, face or Windows PIN", "Windows Hello on this PC", SetHello); body.Children.Add(hello);
        body.Children.Add(Choice(Drawing(CardVault.Password), "Password", "A new one, only for this vault", () => SetText(CardVault.Password, "Password")));
        body.Children.Add(Choice(Drawing(CardVault.Words), "Letter password", "Words you can remember, letters only", () => SetText(CardVault.Words, "Letter password")));
        body.Children.Add(Choice(Drawing(CardVault.Computer), "Computer password", "The one you sign in to Windows with", () => SetText(CardVault.Computer, "Computer password")));
        if (open is { Authenticator: null }) body.Children.Add(Choice(Drawing("code"), "Authenticator app", "Asked on top: a six-digit code from your phone", SetCode));
        body.Children.Add(Notice);
        if (!await HelloKey.IsReadyAsync()) { hello.IsEnabled = false; hello.Opacity = .45; hello.Focusable = false; AutomationProperties.SetHelpText(hello, "Not set up in Windows"); }
    }

    private async void SetHello()
    {
        Head("Windows Hello", "Windows asks a few times: to make the key, and to check that it can be used again.");
        body.Children.Add(Notice);
        var salt = CardVault.NewSalt(); var (key, problem) = await HelloKey.AskAsync(salt, create: true);
        if (key is null) { Notice.Text = problem; var back = Secondary("Back", Choose); back.HorizontalAlignment = HorizontalAlignment.Right; body.Children.Add(back); return; }
        Keep(CardVault.Hello, "Fingerprint, face or Windows PIN", salt, key);
    }

    internal static string Tidy(string words) => string.Join(" ", words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    private void SetText(string kind, string title)
    {
        Head(title, kind switch { CardVault.Computer => "Windows checks it now. If you change it in Windows later, this way in keeps the old one.", CardVault.Words => "At least four words, letters only. Capitals and extra spaces don't matter.", _ => "At least 10 characters. The longer, the better." });
        var first = Secret(title); body.Children.Add(Round(first));
        var second = Secret(title + " again"); if (kind != CardVault.Computer) { body.Children.Add(Small("Once more")); body.Children.Add(Round(second)); }
        body.Children.Add(Notice);
        var busy = false;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var back = Secondary("Back", Choose); back.Margin = new Thickness(0, 0, 10, 0); row.Children.Add(back);
        var go = Primary("Use this", async () =>
        {
            if (busy) return;
            var text = kind == CardVault.Words ? Tidy(first.Password) : first.Password;
            var problem = kind switch
            {
                CardVault.Words when !text.All(letter => char.IsLetter(letter) || letter == ' ') => "Letters only.", CardVault.Words when text.Split(' ').Length < 4 || text.Length < 14 => "Use at least four words.",
                CardVault.Password when text.Length < 10 => "Use at least 10 characters.", CardVault.Computer when text.Length == 0 => "Type your Windows password.", _ => null
            };
            if (problem is null && kind != CardVault.Computer && first.Password != second.Password) problem = "The two are not the same.";
            if (problem is not null) { Notice.Text = problem; return; }
            busy = true; Notice.Text = "Making the key…";
            if (kind == CardVault.Computer && !await Task.Run(() => ComputerPassword.IsRight(text))) { busy = false; Notice.Text = "Windows did not accept it. If you only use a PIN, choose fingerprint, face or Windows PIN instead."; first.Clear(); first.Focus(); return; }
            var salt = CardVault.NewSalt(); var key = await Task.Run(() => CardVault.KeyFromText(text, salt)); busy = false;
            Keep(kind, title, salt, key);
        }); go.IsDefault = true; row.Children.Add(go); body.Children.Add(row);
        _ = Dispatcher.BeginInvoke(() => first.Focus(), DispatcherPriority.Input);
    }

    private void Keep(string kind, string title, byte[] salt, byte[] key)
    {
        try { if (open is null) Made = vault.Create(kind, title, salt, key); else open.AddWay(kind, title, salt, key); DialogResult = true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { Notice.Text = error.Message; }
    }

    private void SetCode()
    {
        var secret = Totp.NewSecret(); var text = Totp.Base32(secret);
        Head("Authenticator app", "Scan this with your authenticator app, then type the code it shows. It is asked on top of your way in, every time.");
        using (var data = QRCoder.QRCodeGenerator.GenerateQrCode("otpauth://totp/Corion:Payment%20cards?secret=" + text + "&issuer=Corion", QRCoder.QRCodeGenerator.ECCLevel.M))
        using (var drawer = new QRCoder.PngByteQRCode(data))
        {
            var picture = new BitmapImage(); picture.BeginInit(); picture.StreamSource = new MemoryStream(drawer.GetGraphic(6, true)); picture.CacheOption = BitmapCacheOption.OnLoad; picture.EndInit(); picture.Freeze();
            body.Children.Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(12), Padding = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Center, Child = new Image { Source = picture, Width = 168, Height = 168 } });
        }
        var typed = new TextBox { Text = CardNumbers.Grouped(text), IsReadOnly = true, Background = Brushes.Transparent, Foreground = Muted, BorderThickness = new Thickness(0), FontSize = 12, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 8) }; AutomationProperties.SetName(typed, "Key to type by hand"); body.Children.Add(typed);
        var code = Field("Code", 6, 20); code.HorizontalContentAlignment = HorizontalAlignment.Center; body.Children.Add(Round(code)); body.Children.Add(Notice);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        var back = Secondary("Back", Choose); back.Margin = new Thickness(0, 0, 10, 0); row.Children.Add(back);
        var go = Primary("Turn on", () =>
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30; var given = CardNumbers.Digits(code.Text);
            for (var step = now - 1; step <= now + 1; step++) if (Totp.Code(secret, step) == given) { open!.SetAuthenticator(secret, step); DialogResult = true; return; }
            Notice.Text = "That code is not right. Check that your phone's clock is right."; code.Clear(); code.Focus();
        }); go.IsDefault = true; row.Children.Add(go); body.Children.Add(row);
    }
}

/// <summary>One card, drawn.</summary>
internal sealed class CardFace : Border
{
    private readonly TextBlock number;
    private readonly SavedCard card;
    internal CardFace(SavedCard card, double width = 300)
    {
        this.card = card; Width = width; Height = width * .6; CornerRadius = new CornerRadius(16); Padding = new Thickness(20, 16, 20, 16); BorderThickness = new Thickness(1); BorderBrush = CorionStyledWindow.Frozen("#40EFE5C8");
        Background = CaveStage.Wall(card.Brand switch { "Visa" => "bhimbetka-horse.jpg", "Mastercard" => "bhimbetka-boar.jpg", _ => "bhimbetka-hunt.jpg" });
        var veil = new Border { CornerRadius = new CornerRadius(15), Background = CorionStyledWindow.Frozen("#4D0E0B09"), Margin = new Thickness(-20, -16, -20, -16) };
        number = new TextBlock { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = width / 17, Foreground = CaveStage.Cream, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 22, 0, 0) };
        TextBlock Text(string text, double size, HorizontalAlignment across, VerticalAlignment down) => new() { Text = text, FontSize = size, Foreground = CaveStage.Cream, FontWeight = FontWeights.SemiBold, HorizontalAlignment = across, VerticalAlignment = down, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = width - 110 };
        var chip = new Border { Width = 34, Height = 26, CornerRadius = new CornerRadius(6), Background = CorionStyledWindow.Frozen("#D9B679"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 30, 0, 0) };
        var grid = new Grid(); grid.Children.Add(veil);
        grid.Children.Add(Text(card.Label.Length > 0 ? card.Label : "Card", 13, HorizontalAlignment.Left, VerticalAlignment.Top)); grid.Children.Add(Text(card.Brand, 15, HorizontalAlignment.Right, VerticalAlignment.Top)); grid.Children.Add(chip); grid.Children.Add(number);
        grid.Children.Add(Text(card.Name.ToUpperInvariant(), 12.5, HorizontalAlignment.Left, VerticalAlignment.Bottom)); grid.Children.Add(Text(card.Month.ToString("00") + "/" + (card.Year % 100).ToString("00"), 13, HorizontalAlignment.Right, VerticalAlignment.Bottom));
        Child = grid; Show(false);
        AutomationProperties.SetName(this, card.Brand + " ending in " + card.Last4);
    }
    internal void Show(bool all) => number.Text = all ? CardNumbers.Grouped(card.Number) : CardNumbers.Hidden(card.Number);
}

internal sealed class CardEditWindow : VaultWindow
{
    internal SavedCard? Result { get; private set; }
    internal CardEditWindow(Window owner, SavedCard? start, string title) : base(owner, "Payment cards", 460, 500)
    {
        var number = Field("Card number", 23, 18); number.FontFamily = new FontFamily("Cascadia Mono, Consolas"); var name = Field("Name on the card", 80); var month = Field("Month", 2); var year = Field("Year", 4); var label = Field("Your name for it", 40);
        var brand = new TextBlock { Foreground = CaveStage.Ochre, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), IsHitTestVisible = false };
        if (start is not null) { number.Text = CardNumbers.Grouped(start.Number); name.Text = start.Name; month.Text = start.Month > 0 ? start.Month.ToString("00") : ""; year.Text = start.Year > 0 ? start.Year.ToString() : ""; label.Text = start.Label; }
        var changing = false;
        void Tidy()
        {
            if (changing) return;
            changing = true; var digits = CardNumbers.Digits(number.Text); if (digits.Length > 19) digits = digits[..19];
            var before = CardNumbers.Digits(number.Text[..Math.Min(number.CaretIndex, number.Text.Length)]).Length; var next = CardNumbers.Grouped(digits);
            if (number.Text != next) { number.Text = next; var at = 0; for (var seen = 0; at < next.Length && seen < before; at++) if (char.IsAsciiDigit(next[at])) seen++; number.CaretIndex = at; }
            brand.Text = digits.Length >= 2 ? CardNumbers.Brand(digits) : ""; changing = false;
        }
        number.TextChanged += (_, _) => Tidy();
        foreach (var box in new[] { number, month, year }) box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit);
        var body = new StackPanel { Width = 400, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 18) };
        body.Children.Add(Heading(title, 22)); body.Children.Add(Small("Card number")); var first = new Grid(); first.Children.Add(Round(number)); first.Children.Add(brand); body.Children.Add(first);
        body.Children.Add(Small("Name on the card")); body.Children.Add(Round(name));
        var dates = new Grid(); foreach (var wide in new[] { 1.0, 0.14, 1.0, 0.14, 2.0 }) dates.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(wide, GridUnitType.Star) });
        void Part(int column, string text, Control box) { var part = new StackPanel(); part.Children.Add(Small(text)); part.Children.Add(Round(box)); Grid.SetColumn(part, column); dates.Children.Add(part); }
        Part(0, "Month", month); Part(2, "Year", year); Part(4, "Your name for it", label); body.Children.Add(dates);
        body.Children.Add(Small("The security code on the back is never kept. You type it when you pay.")); body.Children.Add(Notice);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        var cancel = Secondary("Cancel", Close); cancel.Margin = new Thickness(0, 0, 10, 0); row.Children.Add(cancel);
        var save = Primary("Save", () =>
        {
            var digits = CardNumbers.Digits(number.Text); var now = DateTime.Now; var full = int.TryParse(year.Text, out var y) ? y < 100 ? 2000 + y : y : 0; int.TryParse(month.Text, out var m);
            var problem = !CardNumbers.IsValid(digits) ? "That card number is not right." : m is < 1 or > 12 ? "The month is 1 to 12." : full < now.Year || full > now.Year + 30 || full == now.Year && m < now.Month ? "That date has passed or is not right." : null;
            if (problem is not null) { Notice.Text = problem; return; }
            Result = new SavedCard(start?.Id is { Length: > 0 } id ? id : Guid.NewGuid().ToString("N"), label.Text.Trim(), name.Text.Trim(), digits, m, full); DialogResult = true;
        }); save.IsDefault = true; row.Children.Add(save); body.Children.Add(row);
        Show(body); Tidy(); Loaded += (_, _) => number.Focus();
    }
}

/// <summary>The open vault: every card, and what can be done with it. Closing it locks it.</summary>
internal sealed class CardVaultWindow : VaultWindow
{
    private readonly OpenVault open; private readonly WrapPanel cards = new();
    internal CardVaultWindow(Window owner, OpenVault open) : base(owner, "Payment cards", 720, 620)
    {
        this.open = open;
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        var add = Primary("Add a card", () => Edit(null)); DockPanel.SetDock(add, Dock.Right); head.Children.Add(add);
        var words = new StackPanel(); words.Children.Add(Heading("Your cards", 26)); words.Children.Add(Small("Locks when you close this window, or after two minutes.", 2)); head.Children.Add(words);
        var layout = new DockPanel { Margin = new Thickness(30, 2, 18, 20) }; DockPanel.SetDock(head, Dock.Top); layout.Children.Add(head);
        layout.Children.Add(new ScrollViewer { Content = cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Show(layout); Fill();
        Closed += (_, _) => open.Dispose();
    }

    private void Fill()
    {
        cards.Children.Clear();
        if (open.Cards.Count == 0) { cards.Children.Add(Small("No cards yet. Add one, or Corion asks after your next purchase.")); return; }
        foreach (var card in open.Cards)
        {
            var face = new CardFace(card); var shown = false;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            Button Small_(string text, Action run) { var button = Secondary(text, run); button.MinWidth = 0; button.Height = 32; button.Padding = new Thickness(13, 0, 13, 0); button.Margin = new Thickness(0, 0, 8, 0); button.FontSize = 12.5; return button; }
            Button? show = null; show = Small_("Show", () => { shown = !shown; face.Show(shown); show!.Content = shown ? "Hide" : "Show"; }); row.Children.Add(show);
            row.Children.Add(Small_("Edit", () => Edit(card)));
            row.Children.Add(Small_("Delete", () => { if (CorionMessageBox.Show(this, "Delete the " + card.Brand + " card ending in " + card.Last4 + "?", "Payment cards", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) Do(() => open.Remove(card.Id)); }));
            var item = new StackPanel { Margin = new Thickness(0, 0, 18, 22) }; item.Children.Add(face); item.Children.Add(row); cards.Children.Add(item);
        }
    }

    private void Edit(SavedCard? card) { var window = new CardEditWindow(this, card, card is null ? "Add a card" : "Edit card"); if (window.ShowDialog() == true && window.Result is { } made) Do(() => open.Put(made)); }
    private void Do(Action change) { try { change(); Fill(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { CorionMessageBox.Show(this, error.Message, "Payment cards", MessageBoxButton.OK, MessageBoxImage.Warning); } }
}

/// <summary>Which card to pay with.</summary>
internal sealed class CardPickWindow : VaultWindow
{
    internal SavedCard? Picked { get; private set; }
    internal CardPickWindow(Window owner, IReadOnlyList<SavedCard> list, string site) : base(owner, "Payment cards", 420, Math.Min(660, 210 + list.Count * 216))
    {
        var body = new StackPanel { Width = 320, HorizontalAlignment = HorizontalAlignment.Center }; body.Children.Add(Heading("Pay with", 22)); body.Children.Add(Small("On " + site + ". The security code stays yours to type.", 2));
        foreach (var card in list)
        {
            var face = new CardFace(card, 320) { Margin = new Thickness(0, 6, 0, 8), Cursor = Cursors.Hand, Focusable = true };
            face.MouseLeftButtonUp += (_, e) => { e.Handled = true; Picked = card; DialogResult = true; }; face.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; Picked = card; DialogResult = true; } };
            face.MouseEnter += (_, _) => face.BorderBrush = Ink; face.MouseLeave += (_, _) => face.BorderBrush = Frozen("#40EFE5C8"); body.Children.Add(face);
        }
        Show(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 4, 0, 16) });
    }
}

/// <summary>After a purchase: keep this card?</summary>
internal sealed class CardOfferWindow : VaultWindow
{
    internal bool Never { get; private set; }
    internal CardOfferWindow(Window owner, SavedCard card, string site) : base(owner, "Payment cards", 420, 420)
    {
        var body = new StackPanel { Width = 320, HorizontalAlignment = HorizontalAlignment.Center };
        body.Children.Add(Heading("Keep this card?", 22)); body.Children.Add(Small("You just used it on " + site + ". It is encrypted, and only opens with the way you choose.", 2)); body.Children.Add(new CardFace(card, 320) { Margin = new Thickness(0, 8, 0, 18) });
        // Three full buttons don't fit in 320: "Never here" is the quiet choice, so it is a link (like "Discard backup").
        var row = new DockPanel(); var never = Link("Never here", () => { Never = true; Close(); }); never.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(never, Dock.Left); row.Children.Add(never);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; var no = Secondary("No", Close); no.MinWidth = 70; no.Margin = new Thickness(0, 0, 10, 0); right.Children.Add(no); right.Children.Add(Primary("Keep it", () => DialogResult = true)); row.Children.Add(right); body.Children.Add(row);
        Show(body);
    }
}
