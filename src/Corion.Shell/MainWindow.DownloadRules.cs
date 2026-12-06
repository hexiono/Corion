using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Corion.Shell;

public partial class MainWindow
{
    private async void OpenDownloadRules()
    {
        if (IsPrivateWindow || activeTab?.IsPrivate == true) return;
        var view = new StudyToolWindow(this, "Download rules", "Rules run in order, first matching enabled rule wins. Private downloads and unknown initiating origins always use the Save dialog. Files are never overwritten."); view.Show();
        try
        {
            var generation = services.DownloadRules.Generation; var rules = (await Task.Run(services.DownloadRules.List, view.Lifetime.Token)).ToList();
            if (view.Retired) return;
            var list = new ListBox { MinHeight = 120, MaxHeight = 180, DisplayMemberPath = "Origin", Background = System.Windows.Media.Brushes.Transparent, Foreground = System.Windows.Media.Brushes.White }; view.Body.Children.Add(list);
            void Refresh() { var selected = list.SelectedItem; list.ItemsSource = null; list.ItemsSource = rules; list.SelectedItem = selected; }
            Refresh(); var enabled = new CheckBox { Content = "Enabled", IsChecked = false }; view.Body.Children.Add(enabled);
            var origin = view.Input("Initiating origin (for example https://school.example)");
            var extension = view.Input("Extension", ".pdf", 20); var mime = view.Input("MIME type (optional)", "", 100);
            var folder = view.Input("Destination folder", "", 240); folder.IsReadOnly = true;
            view.Body.Children.Add(view.Button("Choose folder…", () => { var picker = new OpenFolderDialog { Title = "Choose download destination" }; if (picker.ShowDialog(view) == true) { DownloadRuleStore.AssertFolder(picker.FolderName); folder.Text = picker.FolderName; } return Task.CompletedTask; }));
            var template = view.Input("Filename template", "{name}{ext}", 160); var sample = view.Input("Sample filename for preview", "homework.pdf", 160);
            list.SelectionChanged += (_, _) => { if (list.SelectedItem is not DownloadRule r) return; origin.Text = r.Origin; extension.Text = r.Extension; mime.Text = r.MimeType; folder.Text = r.Folder; template.Text = r.Template; enabled.IsChecked = r.Enabled; };
            DownloadRule Capture(string? id = null) => new(id ?? Guid.NewGuid().ToString("N"), enabled.IsChecked == true, SitePermissionStore.Origin(origin.Text.Trim()) ?? "", extension.Text.Trim().ToLowerInvariant(), mime.Text.Trim(), folder.Text, template.Text);
            view.Body.Children.Add(view.Button("Preview destination", () => { view.Status.Text = DownloadRuleStore.PreviewDestination(Capture(), new(origin.Text, mime.Text, sample.Text, ProfilePaths.CurrentDisplayName, false)); return Task.CompletedTask; }));
            // Dry run across the saved, ordered rules: which rule would win for this sample download.
            var testOrigin = view.Input("Test: initiating website (exact origin)", "", 240);
            var testMime = view.Input("Test: reported MIME type (optional)", "", 100);
            view.Body.Children.Add(view.Button("Test saved rules", () =>
            {
                var result = DownloadRuleStore.DryRun(rules, new(SitePermissionStore.Origin(testOrigin.Text.Trim()), testMime.Text.Trim(), sample.Text.Trim(), ProfilePaths.CurrentDisplayName, false));
                view.Status.Text = result.Message;
                if (result.Rule is not null) list.SelectedItem = result.Rule;
                return Task.CompletedTask;
            }));
            async Task Save(List<DownloadRule> next) { var snapshot = next.ToArray(); await Task.Run(() => services.DownloadRules.Replace(snapshot, generation), view.Lifetime.Token); if (!view.Retired) { rules = next; Refresh(); view.Status.Text = "Rules saved."; } }
            view.Body.Children.Add(view.Button("Add / update rule", async () => { var existing = list.SelectedItem as DownloadRule; var next = Capture(existing?.Id); _ = DownloadRuleStore.PreviewDestination(next, new(next.Origin, next.MimeType, sample.Text, ProfilePaths.CurrentDisplayName, false)); var copy = rules.ToList(); if (existing is null) copy.Add(next); else copy[copy.IndexOf(existing)] = next; await Task.Run(() => services.DownloadRules.Replace(copy.ToArray(), generation), view.Lifetime.Token); rules = copy; Refresh(); list.SelectedItem = next; view.Status.Text = "Rule saved."; }));
            view.Body.Children.Add(view.Button("New rule", () => { list.SelectedItem = null; origin.Text = ""; enabled.IsChecked = false; return Task.CompletedTask; }));
            view.Body.Children.Add(view.Button("Move selected up", async () => { if (list.SelectedItem is not DownloadRule selected) { view.Status.Text = "Select a rule first."; return; } var index = rules.IndexOf(selected); if (index > 0) { var copy = rules.ToList(); (copy[index], copy[index - 1]) = (copy[index - 1], copy[index]); await Save(copy); } }));
            view.Body.Children.Add(view.Button("Move selected down", async () => { if (list.SelectedItem is not DownloadRule selected) { view.Status.Text = "Select a rule first."; return; } var index = rules.IndexOf(selected); if (index >= 0 && index < rules.Count - 1) { var copy = rules.ToList(); (copy[index], copy[index + 1]) = (copy[index + 1], copy[index]); await Save(copy); } }));
            view.Body.Children.Add(view.Button("Delete selected", async () => { if (list.SelectedItem is not DownloadRule rule) { view.Status.Text = "Select a rule first."; return; } if (CorionMessageBox.Show(view, "Delete this rule?", "Download rules", MessageBoxButton.YesNo) == MessageBoxResult.Yes) { var copy = rules.ToList(); copy.Remove(rule); await Save(copy); } }));
        }
        catch (Exception error) { if (!view.Retired) view.Status.Text = error.Message; }
    }
}
