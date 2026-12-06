namespace Corion.Shell;

internal sealed record ReaderBlock(string Kind, string Text);
internal sealed record ReaderArticle(string SourceUrl, string Title, string Byline, string SiteName, ReaderBlock[] Blocks);
