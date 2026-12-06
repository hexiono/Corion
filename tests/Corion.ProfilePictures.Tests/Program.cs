using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Corion.Shell;

internal static class Program
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "Corion-profile-pictures-" + Guid.NewGuid().ToString("N"));
    private static Type storeType = null!, avatarType = null!;
    private static object NewStore() => Activator.CreateInstance(storeType, Flags, null,
        new object?[] { (Func<string?, string>)(id => Path.Combine(Root, id ?? "default")) }, null)!;
    private static object? Call(object target, string method, params object?[] arguments) => target.GetType().GetMethod(method, Flags)!.Invoke(target, arguments);
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Rejected(Action action)
    {
        try { action(); } catch (TargetInvocationException e) when (e.InnerException is ArgumentException or IOException or NotSupportedException) { return; }
        throw new Exception("Invalid image was accepted");
    }
    private static void Png(string path, int width = 80, int height = 40)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        { int i = (y * width + x) * 4; pixels[i + (x < width / 2 ? 2 : 1)] = 255; pixels[i + 3] = 255; }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        using var output = File.Create(path); encoder.Save(output);
    }
    [STAThread] private static int Main()
    {
        Directory.CreateDirectory(Root);
        try
        {
            storeType = typeof(App).Assembly.GetType("Corion.Shell.ProfilePictureStore")!;
            avatarType = typeof(App).Assembly.GetType("Corion.Shell.ProfileAvatar")!;
            if (storeType is null || avatarType is null) throw new Exception("Profile picture storage and person-head avatar are missing");
            var source = Path.Combine(Root, "source.png"); Png(source); var store = NewStore();
            Check(Call(store, "Read", (object?)null) is null, "A new profile has unexpected picture data");
            Call(store, "Import", null, source);
            var picture = Call(store, "Read", (object?)null)!;
            var image = (BitmapSource)picture.GetType().GetProperty("Image")!.GetValue(picture)!;
            var data = (string)picture.GetType().GetProperty("DataUri")!.GetValue(picture)!;
            Check(image.PixelWidth == 128 && image.PixelHeight == 128 && image.IsFrozen, "Imported image was not normalized/frozen");
            Check(data.StartsWith("data:image/png;base64,") && data.Length < 200000, "Settings picture is not a bounded sanitized PNG");
            var rgba = new byte[128 * 128 * 4]; image.CopyPixels(rgba, 128 * 4, 0);
            Check(rgba[2] > 200 && rgba[(127 * 4) + 1] > 200, "Centered square crop lost its source edges");
            Check(Call(NewStore(), "Read", (object?)null) is not null, "Picture did not survive a store reopen");
            Console.WriteLine("PASS: local PNG is centered, normalized to 128px, frozen, bounded and persistent");

            var before = File.ReadAllBytes(Path.Combine(Root, "default", "profile-picture.png"));
            var invalid = Path.Combine(Root, "invalid.png"); File.WriteAllText(invalid, "not an image");
            Rejected(() => Call(store, "Import", null, invalid));
            var small = Path.Combine(Root, "tiny.png"); Png(small, 8, 8); Rejected(() => Call(store, "Import", null, small));
            var huge = Path.Combine(Root, "large.png"); using (var file = File.Create(huge)) file.SetLength(4 * 1024 * 1024 + 1);
            Rejected(() => Call(store, "Import", null, huge));
            var other = Path.Combine(Root, "disguised.png"); File.WriteAllBytes(other, new byte[] { 66, 77, 0, 0 });
            Rejected(() => Call(store, "Import", null, other));
            Check(before.SequenceEqual(File.ReadAllBytes(Path.Combine(Root, "default", "profile-picture.png"))), "Rejected import overwrote saved picture");
            Console.WriteLine("PASS: malformed, tiny, oversized and disguised input preserve the saved image");

            var school = Guid.NewGuid().ToString("N"); Call(store, "Import", school, source);
            var sentinel = Path.Combine(Root, "default", "history.json"); File.WriteAllText(sentinel, "preserved fixture");
            Call(store, "Reset", (object?)null);
            Check(Call(store, "Read", (object?)null) is null && Call(store, "Read", school) is not null && File.ReadAllText(sentinel) == "preserved fixture",
                "Reset affected another profile or browsing data");
            File.WriteAllText(Path.Combine(Root, school, "profile-picture.png"), "broken");
            Check(Call(NewStore(), "Read", school) is null, "Corrupt saved picture did not fall back to the person glyph");
            Console.WriteLine("PASS: reset and corrupt-image fallback retain other profiles and browsing files");

            var avatar = (FrameworkElement)Activator.CreateInstance(avatarType, nonPublic: true)!;
            var app = Application.Current ?? new Application(); app.Resources["ChromeText"] = Brushes.WhiteSmoke;
            avatarType.GetProperty("Picture")!.SetValue(avatar, image);
            avatar.Width = avatar.Height = 48; avatar.Measure(new Size(48, 48)); avatar.Arrange(new Rect(0, 0, 48, 48)); avatar.UpdateLayout();
            var all = Descendants(avatar).ToArray();
            var head = all.OfType<System.Windows.Shapes.Ellipse>().Single();
            Check(head.Fill is ImageBrush brush && ReferenceEquals(brush.ImageSource, image) && brush.Stretch == Stretch.UniformToFill,
                "Profile picture does not occupy the circular head");
            Check(all.OfType<System.Windows.Shapes.Path>().Any(), "The person body disappeared");
            Directory.CreateDirectory("obj/profile-ui-checks");
            var backdrop = new Border { Background = new SolidColorBrush(Color.FromRgb(16, 16, 16)), Child = avatar };
            backdrop.Measure(new Size(48, 48)); backdrop.Arrange(new Rect(0, 0, 48, 48)); backdrop.UpdateLayout();
            var snapshot = new RenderTargetBitmap(48, 48, 96, 96, PixelFormats.Pbgra32); snapshot.Render(backdrop);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(snapshot));
            using (var output = File.Create("obj/profile-ui-checks/avatar.png")) png.Save(output);
            avatarType.GetProperty("Picture")!.SetValue(avatar, null);
            Check(head.Fill is not ImageBrush, "Reset did not restore the plain person head");
            Console.WriteLine("PASS: avatar places the photo inside a circular head and retains the person outline");
            Console.WriteLine("4/4 profile picture checks passed."); return 0;
        }
        catch (Exception e) { Console.Error.WriteLine("FAIL: " + e); return 1; }
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject node)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        { var child = VisualTreeHelper.GetChild(node, i); yield return child; foreach (var item in Descendants(child)) yield return item; }
    }
}
