using System.Globalization;
using System.Windows.Controls;

namespace Corion.Shell;

// Read only controls the editor actually registered. Removed positional controls
// retain their draft values, including when importing/exporting older presets.
internal static class AppearanceControlValues
{
    internal static AppearanceOptions Read(AppearanceOptions baseline, IReadOnlyDictionary<string, Control> controls)
    {
        var result = baseline with { };
        foreach (var (name, control) in controls)
        {
            var property = typeof(AppearanceOptions).GetProperty(name)
                ?? throw new ArgumentException("Unknown appearance control: " + name);
            object value = control switch
            {
                ComboBox choice when property.PropertyType == typeof(int) =>
                    int.Parse(Convert.ToString(choice.SelectedItem, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
                ComboBox choice => Convert.ToString(choice.SelectedItem, CultureInfo.InvariantCulture) ?? "",
                CheckBox flag => flag.IsChecked == true,
                Slider slider => slider.Value,
                TextBox text => text.Text.Trim().ToUpperInvariant(),
                _ => throw new ArgumentException("Unsupported appearance control: " + name)
            };
            property.SetValue(result, value);
        }
        return result;
    }
}
