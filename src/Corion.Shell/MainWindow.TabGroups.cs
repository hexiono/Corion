using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Corion.Shell;

public partial class MainWindow
{
    private readonly ObservableCollection<object> tabStripEntries = [];
    private bool updatingGroups;

    private bool groupRefreshQueued;

    private void QueueTabGroupRefresh()
    {
        // ObservableCollection forbids mutation during notifications when more
        // than one listener is attached. Normalize on the next dispatcher turn.
        if (closed || updatingGroups || groupRefreshQueued) return;
        groupRefreshQueued = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.DataBind, new Action(() =>
        { groupRefreshQueued = false; if (!closed) RefreshTabGroupStrip(); }));
    }

    private void RefreshTabGroupStrip()
    {
        if (updatingGroups) return;
        updatingGroups = true;
        try
        {
            var original = tabs.ToArray();
            var ordered = new List<BrowserTab>();
            var headers = new List<object>();
            var emitted = new HashSet<TabGroup>();
            foreach (var tab in original.Where(tab => !tab.IsVertical && tab.IsPinned).Concat(original.Where(tab => !tab.IsVertical && !tab.IsPinned)))
            {
                if (tab.IsPinned || tab.Group is null) { ordered.Add(tab); headers.Add(tab); continue; }
                var group = tab.Group;
                if (!emitted.Add(group)) continue;
                var members = original.Where(member => !member.IsVertical && !member.IsPinned && member.Group == group).ToArray();
                group.MemberCount = members.Length; group.Refresh();
                ordered.AddRange(members); headers.Add(group);
                if (!group.IsCollapsed) headers.AddRange(members);
            }
            ordered.AddRange(original.Where(tab => tab.IsVertical && tab.IsPinned));
            ordered.AddRange(original.Where(tab => tab.IsVertical && !tab.IsPinned));
            // Keep keyboard/session/drag order consistent with visible groups.
            // Only managed headers move; Chromium containers stay attached.
            for (var index = 0; index < ordered.Count; index++)
                if (tabs[index] != ordered[index]) tabs.Move(tabs.IndexOf(ordered[index]), index);
            for (var index = 0; index < headers.Count; index++)
            {
                if (index < tabStripEntries.Count && ReferenceEquals(tabStripEntries[index], headers[index])) continue;
                var previous = tabStripEntries.IndexOf(headers[index]);
                if (previous >= 0) tabStripEntries.Move(previous, index);
                else tabStripEntries.Insert(index, headers[index]);
            }
            while (tabStripEntries.Count > headers.Count) tabStripEntries.RemoveAt(tabStripEntries.Count - 1);
            TabStripLayout.PinnedTabCount = tabs.Count(tab => tab.IsPinned && !tab.IsVertical);
            TabHeaders.InvalidateMeasure();
            RefreshTabSearchResults();
            RefreshVerticalTabs();
        }
        finally { updatingGroups = false; }
    }

    private void RevealTabGroup(BrowserTab tab)
    {
        if (tab.Group is not { IsCollapsed: true } group) return;
        group.IsCollapsed = false;
        RefreshTabGroupStrip();
    }

    private void ToggleTabGroup(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TabGroup group } || clearingBrowsingData) return;
        CloseAllPopups();
        group.IsCollapsed = !group.IsCollapsed;
        RefreshTabGroupStrip(); SaveSessionSnapshot();
    }

    private void OpenGroupMenu(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TabGroup group } anchor || clearingBrowsingData) return;
        var menu = new ContextMenu { Style = (Style)FindResource("TabMenuStyle") };
        AddMenuItem(menu, "Rename group…", "", () => EditTabGroup(anchor, group, null));
        AddMenuItem(menu, group.IsCollapsed ? "Expand group" : "Collapse group", "", () =>
        { group.IsCollapsed = !group.IsCollapsed; RefreshTabGroupStrip(); SaveSessionSnapshot(); });
        AddMenuItem(menu, "New tab in group", "", () =>
        {
            var created = AddTab(isPrivate: group.IsPrivate);
            if (created is null) return;
            created.Group = group; group.IsCollapsed = false;
            RefreshTabGroupStrip(); SelectTab(created); SaveSessionSnapshot();
        });
        AddMenuItem(menu, "Ungroup tabs", "", () =>
        {
            foreach (var tab in tabs.Where(tab => tab.Group == group)) tab.Group = null;
            RefreshTabGroupStrip(); SaveSessionSnapshot();
        });
        OpenMenu(anchor, menu); e.Handled = true;
    }

    private void AddTabGroupCommands(ContextMenu menu, FrameworkElement anchor, BrowserTab tab)
    {
        var item = new MenuItem { Header = "Move to group", Style = (Style)FindResource("TabMenuItemStyle"),
            IsEnabled = !tab.IsPinned && !tab.IsVertical && tab.BurnError is null };
        // QA COR-017: the sub-items had no style and did not show in the dark
        // menu, so "Move to group" looked dead. Style them and open on click too.
        var itemStyle = (Style)FindResource("TabMenuItemStyle");
        item.Click += (_, e) => { if (e.OriginalSource == item && item.HasItems) { item.IsSubmenuOpen = true; e.Handled = true; } };
        var create = new MenuItem { Header = "New group…", Style = itemStyle };
        create.Click += (_, _) => EditTabGroup(anchor, null, tab);
        item.Items.Add(create);
        foreach (var group in tabs.Select(entry => entry.Group).OfType<TabGroup>().Distinct().Where(group => group.IsPrivate == tab.IsPrivate))
        {
            var target = new MenuItem { Header = group.Name, IsCheckable = true, IsChecked = group == tab.Group, Style = itemStyle };
            target.Click += (_, _) =>
            {
                tab.Group = group; if (tab == activeTab) group.IsCollapsed = false;
                RefreshTabGroupStrip(); SaveSessionSnapshot();
            };
            item.Items.Add(target);
        }
        menu.Items.Add(item);
        if (tab.Group is not null) AddMenuItem(menu, "Remove from group", "", () =>
        { tab.Group = null; RefreshTabGroupStrip(); SaveSessionSnapshot(); });
    }

    private void EditTabGroup(FrameworkElement anchor, TabGroup? group, BrowserTab? tab)
    {
        // The menu that asked for this box hangs on the same anchor and still counts as open here;
        // close it first, or BeginToolbarFlyout takes this for a second click and only closes.
        CloseAllPopups();
        if (!BeginToolbarFlyout(anchor)) return;
        var content = new StackPanel();
        content.Children.Add(FlyoutText(group is null ? "Name this tab group" : "Rename group", true));
        var field = new TextBox { Text = group?.Name ?? "", MaxLength = 40, Style = (Style)FindResource("FlyoutInput") };
        System.Windows.Automation.AutomationProperties.SetName(field, "Tab group name");
        content.Children.Add(field);
        var error = FlyoutText(""); error.Margin = new Thickness(0, 8, 0, 0); error.Visibility = Visibility.Collapsed;
        content.Children.Add(error);
        field.TextChanged += (_, _) => error.Visibility = Visibility.Collapsed;
        var save = FlyoutButton("Save", () =>
        {
            var name = field.Text.Trim();
            if (name.Length == 0 || name.Any(char.IsControl)) { error.Text = "Enter a group name."; error.Visibility = Visibility.Visible; return; }
            if (group is not null) group.Name = name;
            else if (tab is not null && tabs.Contains(tab) && !tab.IsPinned && !tab.IsBurning)
                tab.Group = new TabGroup(Guid.NewGuid().ToString("N"), name, tab.IsPrivate);
            CloseAllPopups(); RefreshTabGroupStrip(); SaveSessionSnapshot();
        });
        // Same footer as the bookmark flyout: white Save on the right; Enter saves.
        save.Style = (Style)FindResource("FlyoutPrimaryButton"); save.Width = double.NaN; save.MinWidth = 90; save.IsDefault = true;
        save.HorizontalAlignment = HorizontalAlignment.Right; save.Margin = new Thickness(0, 10, 0, 0);
        content.Children.Add(save);
        var popup = CreateShellFlyout(anchor, content, 260);
        activeToolbarPopup = popup; activeFlyoutAnchor = anchor;
        popup.IsOpen = true; toolbarFlyoutOpen = popup.IsOpen; field.Focus(); field.SelectAll();
    }

    private void RestoreTabGroup(BrowserTab tab, SavedTab saved)
    {
        if (tab.IsPinned || saved.GroupId is null || saved.GroupName is null) return;
        var group = tabs.Select(entry => entry.Group).OfType<TabGroup>().FirstOrDefault(group => group.Id == saved.GroupId) ??
            new TabGroup(saved.GroupId, saved.GroupName, false) { IsCollapsed = saved.GroupCollapsed };
        tab.Group = group; RefreshTabGroupStrip();
    }
}
