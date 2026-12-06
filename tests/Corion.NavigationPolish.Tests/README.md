# Navigation and tab chrome checks

Run from the repository root:

```powershell
dotnet run --project tests/Corion.NavigationPolish.Tests/Corion.NavigationPolish.Tests.csproj -c Release
node tests/Corion.NavigationPolish.Tests/home-suggestions.test.cjs
```

The C# harness links the production address, homepage suggestion, tab search and burn partials, the vector effect, layout panel, icons and navigation policy. It exercises the real row constructors, click and Enter handlers, homepage selected-ID routing, private icon scope, and actual MainWindow XAML templates. Browser, settings storage and transport are isolated fixtures; the tests never open CEF or read the user's profile. WPF clocks run on an STA dispatcher. The suite checks that the burn still occupies its slot at 300ms and only releases its caller after the finite slower animation has stored the final visual values and cleared its clocks.

The Node check uses the actual homepage in headless Edge with a local HTTP server and captures the native bridge messages. It checks pointer and keyboard website acceptance, explicit/provider search identities, and a provider response arriving during a pointer gesture. Canonical destination resolution is covered by the production C# submission handlers. It writes its screenshot under `obj/navigation-polish-validation`.

The harness does not change Windows animation or high contrast settings, launch the installed browser, or purge real browsing data. The existing animation-disabled/high-contrast path remains immediate; native CEF disposal/storage cleanup still follows the awaited production burn task.
