namespace Corion.Shell;

/// <summary>Fractions of the owning window's client rectangle, independent of DPI and display resolution.</summary>
public sealed partial record MediaWidgetLayout(double X = .66, double Y = .48, double Width = .32, double Height = .46)
{
    public MediaWidgetLayout Normalize() => new(
        Finite(X, .66, -8, 8), Finite(Y, .48, -8, 8),
        Finite(Width, .32, .12, 2), Finite(Height, .46, .12, 2));

    public static void Validate(MediaWidgetLayout layout)
    {
        if (layout != layout.Normalize())
            throw new ArgumentException("Music widget position must be finite and between -8 and 8; size must be between 0.12 and 2.");
    }

    private static double Finite(double value, double fallback, double minimum, double maximum) =>
        double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;
}
