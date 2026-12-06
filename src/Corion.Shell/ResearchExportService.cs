using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Corion.Shell;

internal enum ResearchExportFormat { Markdown, Html, Json }
internal sealed record ResearchExportDocument(string Title, IReadOnlyList<SourceReference> Sources, IReadOnlyList<PageAnnotation> Annotations);
internal static class ResearchExportService
{
    internal const int MaximumBytes = 2 * 1024 * 1024;
    internal static ResearchExportDocument BuildPreview(IEnumerable<SourceReference> sources, IEnumerable<PageAnnotation> notes)
    {
        var eligible = sources.Where(s => PageAnnotationStore.TryAddress(s.Address, out _)).GroupBy(s => s.Address, StringComparer.Ordinal).Select(g => g.First()).ToArray();
        if (eligible.Length > 100) throw new InvalidOperationException("Choose at most 100 sources.");
        var addresses = eligible.Select(s => s.Address).ToHashSet(StringComparer.Ordinal);
        return new("Research sources", eligible, notes.Where(n => addresses.Contains(n.Source.Address)).ToArray());
    }
    internal static string Render(ResearchExportDocument document, ResearchExportFormat format)
    {
        if (document.Title.Length > 200 || document.Sources.Count > 100 || document.Annotations.Count > 2000 ||
            document.Sources.Any(s => !PageAnnotationStore.TryAddress(s.Address, out _) || s.Title.Length > 512 ||
                s.Author?.Length > 200 || s.PublishedDate?.Length > 100) ||
            document.Annotations.Any(n => !document.Sources.Any(s => s.Address == n.Source.Address) || n.Anchor.Exact.Length > 4000 || n.Note.Length > 8000))
            throw new InvalidOperationException("The export exceeds its limits or contains an unsupported source.");
        static string H(string? text) => WebUtility.HtmlEncode(text ?? "");
        static string M(string text) => text.Replace("\\", "\\\\").Replace("`", "\\`").Replace("*", "\\*").Replace("_", "\\_").Replace("[", "\\[").Replace("]", "\\]").Replace("<", "&lt;").Replace(">", "&gt;").Replace("#", "\\#");
        string value;
        if (format == ResearchExportFormat.Json) value = JsonSerializer.Serialize(new { schemaVersion = 1, document.Title, document.Sources, document.Annotations }, new JsonSerializerOptions { WriteIndented = true });
        else
        {
            var output = new StringBuilder(format == ResearchExportFormat.Html ? "<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\"><title>" + H(document.Title) + "</title><style>body{max-width:860px;margin:40px auto;padding:20px;font:16px/1.6 system-ui;color:#161616}blockquote{border-left:3px solid #999;padding-left:16px}a{overflow-wrap:anywhere}article{break-inside:avoid}pre{white-space:pre-wrap}</style><body><h1>" + H(document.Title) + "</h1>" : "# " + M(document.Title) + "\n\n");
            foreach (var source in document.Sources)
            {
                var metadata = "Author: " + (string.IsNullOrWhiteSpace(source.Author) ? "Unknown" : source.Author) + "; Publication date: " + (string.IsNullOrWhiteSpace(source.PublishedDate) ? "Unknown" : source.PublishedDate) + "; Accessed: " + source.AccessedAt.ToString("u");
                if (format == ResearchExportFormat.Html) output.Append("<article><h2>").Append(H(source.Title)).Append("</h2><a href=\"").Append(H(source.Address)).Append("\">").Append(H(source.Address)).Append("</a><p>").Append(H(metadata)).Append("</p>");
                else output.Append("## ").Append(M(source.Title)).Append("\n\n").Append(M(source.Address)).Append("\n\n").Append(M(metadata)).Append("\n\n");
                foreach (var note in document.Annotations.Where(n => n.Source.Address == source.Address))
                    if (format == ResearchExportFormat.Html) output.Append("<blockquote><pre>").Append(H(note.Anchor.Exact)).Append("</pre></blockquote><pre>").Append(H(note.Note)).Append("</pre>");
                    else output.Append(string.Join("\n", note.Anchor.Exact.Split('\n').Select(line => "> " + M(line.TrimEnd('\r'))))).Append("\n\n").Append(M(note.Note)).Append("\n\n");
                if (format == ResearchExportFormat.Html) output.Append("</article>");
                if (output.Length > MaximumBytes) throw new InvalidOperationException("The export exceeds 2 MiB.");
            }
            if (format == ResearchExportFormat.Html) output.Append("</body></html>"); value = output.ToString();
        }
        if (Encoding.UTF8.GetByteCount(value) > MaximumBytes) throw new InvalidOperationException("The export exceeds 2 MiB of UTF-8 text.");
        return value;
    }
    internal static async Task ExportAsync(string text, string destination, bool overwrite, Func<bool> current, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(text); if (bytes.Length > MaximumBytes) throw new InvalidOperationException("The export exceeds 2 MiB.");
        var path = Path.GetFullPath(destination); var temporary = path + ".corion-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); }
                token.ThrowIfCancellationRequested(); if (!current()) throw new OperationCanceledException("The source library changed.");
                File.Move(temporary, path, overwrite);
            }, token);
        }
        finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } }
    }
}
