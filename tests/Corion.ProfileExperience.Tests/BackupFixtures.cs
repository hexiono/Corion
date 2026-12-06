using System.Text.Json;
namespace Corion.Shell;
internal static class BackupFixtures
{
    internal static void WriteAll(string source)
    {
        File.WriteAllText(Path.Combine(source, "bookmark-folders.json"), "[\"School\"]");
        File.WriteAllText(Path.Combine(source, "workspaces.json"), """
        {"schemaVersion":1,"workspaces":[{"id":"11111111111111111111111111111111","name":"School","modifiedAt":"2026-11-08T12:00:00+00:00","tabs":[{"address":"https://example.org/","title":"Example","isPinned":false,"isVertical":false,"groupKey":null,"groupName":null,"groupCollapsed":false}],"activeIndex":0,"splitLeft":null,"splitRight":null,"splitRatio":0.5,"verticalSidebarOpen":false}]}
        """);
        File.WriteAllText(Path.Combine(source, "reading-library.json"), """
        {"schemaVersion":1,"items":[{"id":"22222222222222222222222222222222","sourceUrl":"https://example.org/article","title":"Saved article","byline":"","siteName":"Example","savedUtc":"2026-11-08T12:00:00+00:00","blocks":[{"kind":"paragraph","text":"Saved readable text."}]}]}
        """);
        File.WriteAllText(Path.Combine(source, "page-annotations.json"), """
        {"schemaVersion":1,"annotations":[{"id":"33333333333333333333333333333333","source":{"id":"44444444444444444444444444444444","address":"https://example.org/article","title":"Example","accessedAt":"2026-11-08T12:00:00+00:00","author":null,"publishedDate":null},"anchor":{"exact":"A quote","prefix":"","suffix":"","startOffset":0},"note":"Remember this","modifiedAt":"2026-11-08T12:00:00+00:00"}]}
        """);
    }
}
