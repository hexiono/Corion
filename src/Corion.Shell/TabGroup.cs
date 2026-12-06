using System.ComponentModel;
using System.Windows.Media;

namespace Corion.Shell;

public sealed class TabGroup : INotifyPropertyChanged
{
    internal TabGroup(string id, string name, bool isPrivate) { Id = id; Name = name; IsPrivate = isPrivate; }
    public string Id { get; }
    // Stable, restrained identity colors survive session restore via group ID.
    // The name stays visible; color never carries identity by itself.
    public Brush Accent
    {
        get
        {
            var value = Guid.TryParse(Id, out var id) ? id.ToByteArray()[0] % 4 : 0;
            var color = new[] { "#B9ADA0", "#D0D0D0", "#A77348", "#9FAFA9" }[value];
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); brush.Freeze(); return brush;
        }
    }
    public string Name { get; internal set; }
    public bool IsPrivate { get; }
    public bool IsCollapsed { get; internal set; }
    public int MemberCount { get; internal set; }
    public string Label => (IsCollapsed ? "▸ " : "▾ ") + Name + " (" + MemberCount + ")";
    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public event PropertyChangedEventHandler? PropertyChanged;
}
