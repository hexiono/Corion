using Corion.Shell;
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
var normal = new object(); var privateContext = new object();
var scope = SiteDataClearScope.Capture("https://Example.com:443/path?x=1", normal, null, 20)!;
Check(scope.Origin == "https://example.com", "Origin must discard path and normalize default port.");
Check(scope.IsCurrent("https://example.com/other", normal, null, 20), "Same document/context must remain eligible.");
Check(!scope.IsCurrent("https://example.com/other", normal, null, 21), "Same-origin navigation must retire deletion consent.");
Check(!scope.IsCurrent("https://other.example.com/", normal, null, 20), "Different origin must be rejected.");
Check(!scope.IsCurrent("https://example.com/", privateContext, "private", 20), "Normal consent cannot clear private context.");
Check(!scope.IsCurrent("https://example.com/", normal, "private", 20), "Changed private scope cannot reuse consent.");
var isolated = SiteDataClearScope.Capture("https://example.com", privateContext, "private", 9)!;
Check(!isolated.IsCurrent("https://example.com", normal, null, 9), "Private consent cannot clear saved context.");
Check(isolated.IsCurrent("https://example.com", privateContext, "private", 9), "Private consent must support only captured private context.");
foreach (var address in new[] { "file:///c:/secret", "corion://settings", "data:text/plain,test", "https://user:pass@example.com", "javascript:alert(1)", "about:blank", "https://", "https://*.example.com" })
    Check(SiteDataClearScope.Capture(address, normal, null, 1) is null, "Unsafe origin accepted: " + address);
Check(SiteDataClearScope.Capture("https://example.com:8443/path", normal, null, 1)!.Origin.EndsWith(":8443"), "Non-default port is part of the origin.");
Check(SiteDataClearScope.Capture("https://bücher.example/", normal, null, 1)!.Origin == "https://xn--bcher-kva.example", "Display and clear must use ASCII origin.");
var summary = BrowserHealthSummary.From(new[] { new PerformanceTabRow("a", "Ready"), new PerformanceTabRow("b", "Private · Sleeping"), new PerformanceTabRow("c", "Loading"), new PerformanceTabRow("d", "Purging") });
Check(summary.Total == 4 && summary.Sleeping == 1 && summary.Active == 2 && summary.Transitioning == 1, "Health counts must reflect real lifecycle states including private sleeping tabs.");
Check(BrowserHealthSummary.From(Array.Empty<PerformanceTabRow>()).Total == 0, "Empty window counts cannot be fabricated.");
Console.WriteLine("PASS: site-clear origin/context/private/navigation consent guards and truthful tab health summary.");
