using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Corion.Shell;

public partial class MainWindow
{
    internal async void OpenResearchExport(IReadOnlyList<CapturedStudyTab>? sourceTabs = null, Func<bool>? authorization = null)
    {
        if (closed || IsPrivateWindow || activeTab?.IsPrivate == true || clearingBrowsingData) return;
        var captured = sourceTabs ?? CaptureStudyTabs();
        var view = new StudyToolWindow(this, "Research export", "Profile: " + ProfilePaths.CurrentDisplayName + ". Select sources, review quotes and metadata, then save locally. Unknown bibliography facts stay unknown.");
        view.Status.Text = "Loading saved notes…"; view.Show();
        try
        {
            var generation = services.PageAnnotations.ClearGeneration;
            var studyGeneration = services.StudySessions.ClearGeneration;
            bool Authorized() => generation == services.PageAnnotations.ClearGeneration && studyGeneration == services.StudySessions.ClearGeneration && (authorization?.Invoke() ?? true);
            view.Guard(Authorized);
            var notes = await Task.Run(services.PageAnnotations.List, view.Lifetime.Token);
            if (view.Retired || closed || !Authorized()) return;
            var sources = captured.Where(t => PageAnnotationStore.TryAddress(t.Address, out _)).Select(t => new SourceReference(Guid.NewGuid().ToString("N"), new Uri(t.Address).GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped), t.Title, DateTimeOffset.UtcNow)).ToList();
            if (sourceTabs is null) sources.AddRange(notes.Select(n => n.Source));
            var document = ResearchExportService.BuildPreview(sources, notes);
            var title = view.Input("Document title", document.Title, 200);
            var selected = new List<(CheckBox Box, SourceReference Source, TextBox Author, TextBox Date)>();
            foreach (var source in document.Sources)
            {
                var box = new CheckBox { Content = source.Title + " · " + new Uri(source.Address).IdnHost, IsChecked = true, Margin = new Thickness(0, 0, 0, 8) };
                box.SetResourceReference(ForegroundProperty, "ChromeText"); view.Body.Children.Add(box);
                view.Body.Children.Add(view.Label(source.Address));
                var author = view.Input("Author (optional)", source.Author ?? "", 200);
                var date = view.Input("Publication date (optional)", source.PublishedDate ?? "", 100);
                selected.Add((box, source, author, date));
            }
            var format = view.Choice("Export format", Enum.GetNames<ResearchExportFormat>(), "Markdown");
            var preview = view.Input("Read-only export preview", "", ResearchExportService.MaximumBytes, true); preview.IsReadOnly = true;
            ResearchExportDocument Capture() { if (!Authorized()) throw new OperationCanceledException("Export sources were cleared or relocked."); return document with { Title = title.Text, Sources = selected.Where(s => s.Box.IsChecked == true).Select(s => s.Source with { Author = s.Author.Text, PublishedDate = s.Date.Text }).ToArray(), Annotations = document.Annotations.Where(n => selected.Any(s => s.Box.IsChecked == true && s.Source.Address == n.Source.Address)).ToArray() }; }
            // Save and Review sit in the footer beside Close: at the end of the card, Save export was cut off at the window's normal size.
            var review = view.Button("Review export", () => { preview.Text = ResearchExportService.Render(Capture(), Enum.Parse<ResearchExportFormat>((string)format.SelectedItem)); return Task.CompletedTask; });
            view.FooterAction(view.Button("Save export…", async () =>
            {
                var kind = Enum.Parse<ResearchExportFormat>((string)format.SelectedItem); var ext = kind == ResearchExportFormat.Html ? "html" : kind == ResearchExportFormat.Json ? "json" : "md";
                var text = ResearchExportService.Render(Capture(), kind); preview.Text = text;
                var picker = new SaveFileDialog { Title = "Save research export", FileName = "corion-research." + ext, Filter = "Research document (*." + ext + ")|*." + ext, DefaultExt = "." + ext, OverwritePrompt = true };
                if (picker.ShowDialog(view) != true) return;
                var overwrite = File.Exists(picker.FileName);
                await ResearchExportService.ExportAsync(text, picker.FileName, overwrite, Authorized, view.Lifetime.Token);
                if (!view.Retired) { view.Status.Text = "Saved " + picker.FileName; if (kind == ResearchExportFormat.Html) view.Body.Children.Add(view.Button("Open saved HTML for printing", () => { AddTab(new Uri(picker.FileName).AbsoluteUri); return Task.CompletedTask; })); }
            }));
            view.FooterAction(review);
            view.Status.Text = document.Sources.Count == 0 ? "No eligible sources. Open a source or save a page note first." : "No data is uploaded. PDF copies can use the exported HTML page's Chromium Print menu.";
        }
        catch (Exception error) { if (!view.Retired) view.Status.Text = "Could not prepare export. " + error.Message; }
    }
}
