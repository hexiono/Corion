using System.Windows;
using System.Windows.Controls;

namespace Corion.Shell;

public partial class MainWindow
{
    private async void OpenShortcutDecks()
    {
        if (IsPrivateWindow || activeTab?.IsPrivate == true) return;
        if (!GuardModsIntent(OpenShortcutDecks)) return;
        var view = new StudyToolWindow(this, "Shortcut decks", "Up to six named decks, 28 shortcuts total. Removing a deck moves its links to the first remaining deck. Website addresses and artwork are kept."); view.Show();
        try
        {
            var document = await Task.Run(() => services.HomeShortcuts.Read() ?? services.HomeShortcuts.Migrate(null), view.Lifetime.Token); if (view.Retired) return;
            var picker = new ComboBox { ItemsSource = document.Decks, DisplayMemberPath = "Name", SelectedItem = document.Decks.First(d => d.Id == document.SelectedDeck), Style = BrowserToolsTheme.ComboStyle, Margin = new Thickness(0, 0, 0, 12) }; view.Body.Children.Add(picker);
            var name = view.Input("Deck name", ((HomeShortcutDeck)picker.SelectedItem).Name, 40); picker.SelectionChanged += (_, _) => { if (picker.SelectedItem is HomeShortcutDeck shown) name.Text = shown.Name; }; var links = new ListBox { MinHeight = 100, MaxHeight = 180, SelectionMode = SelectionMode.Multiple, Margin = new Thickness(0, 0, 0, 12), DisplayMemberPath = "Name", Foreground = System.Windows.Media.Brushes.White, Background = System.Windows.Media.Brushes.Transparent }; view.Body.Children.Add(links);
            void Refresh() { var selected = picker.SelectedItem as HomeShortcutDeck; picker.ItemsSource = document.Decks; picker.SelectedItem = document.Decks.FirstOrDefault(d => d.Id == selected?.Id) ?? document.Decks[0]; links.ItemsSource = document.Links; }
            async Task Save(HomeShortcutDocument next) { if (next.Decks.Length > 6) { view.Status.Text = "You can have up to six decks."; return; } if (view.Retired || !GuardModsIntent(() => _ = Save(next))) return; var expected = next.Revision; var saved = await Task.Run(() => services.HomeShortcuts.Save(next, expected), view.Lifetime.Token); if (!view.Retired) { document = saved; Refresh(); view.Status.Text = "Deck changes saved."; } }
            Refresh();
            var actions = new WrapPanel(); view.Body.Children.Add(actions); // side by side, not five full-width bars
            actions.Children.Add(view.Button("Add deck", async () => { var title = name.Text.Trim(); if (title.Length == 0 || title.Length > 40) throw new ArgumentException("Choose a deck name (1–40 characters)."); await Save(document with { Decks = [..document.Decks, new(Guid.NewGuid().ToString("N"), title)] }); }));
            actions.Children.Add(view.Button("Rename selected deck", async () => { if (picker.SelectedItem is not HomeShortcutDeck deck) return; var title = name.Text.Trim(); if (title.Length == 0 || title.Length > 40) { view.Status.Text = "Choose a deck name (1–40 characters)."; return; } await Save(document with { Decks = document.Decks.Select(d => d.Id == deck.Id ? d with { Name = title } : d).ToArray() }); }));
            actions.Children.Add(view.Button("Move selected links into this deck", async () => { if (picker.SelectedItem is not HomeShortcutDeck deck) return; var ids = links.SelectedItems.Cast<HomeShortcut>().Select(l => l.Id).ToHashSet(); await Save(document with { Links = document.Links.Select(l => ids.Contains(l.Id) ? l with { DeckId = deck.Id, FolderId = l.DeckId == deck.Id ? l.FolderId : null } : l).ToArray() }); }));
            actions.Children.Add(view.Button("Make this deck active", async () => { if (picker.SelectedItem is HomeShortcutDeck deck) await Save(document with { SelectedDeck = deck.Id }); }));
            actions.Children.Add(view.Button("Remove selected deck", async () => { if (document.Decks.Length <= 1) throw new ArgumentException("Keep at least one shortcut deck."); if (picker.SelectedItem is not HomeShortcutDeck deck || CorionMessageBox.Show(view, "Remove this deck and move its links and folders into the first remaining deck?", "Shortcut decks", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return; var kept = document.Decks.Where(d => d.Id != deck.Id).ToArray(); await Save(document with { Decks = kept, Links = document.Links.Select(l => l.DeckId == deck.Id ? l with { DeckId = kept[0].Id } : l).ToArray(), Folders = document.Folders.Select(f => f.DeckId == deck.Id ? f with { DeckId = kept[0].Id } : f).ToArray(), SelectedDeck = document.SelectedDeck == deck.Id ? kept[0].Id : document.SelectedDeck }); }));
            // Tool buttons have no right margin (they stack under the text boxes); side by side they need a gap.
            foreach (var button in actions.Children.OfType<Button>()) button.Margin = new Thickness(0, 0, 8, 8);
        }
        catch (Exception error) { if (!view.Retired) view.Status.Text = error.Message; }
    }
}
