# Tab navigation and search checks

Run from the repository root:

```powershell
dotnet run --project tests/Corion.TabNavigation.Tests/Corion.TabNavigation.Tests.csproj
```

This dependency-free console project links the actual shell shortcut, tab navigation,
and tab search helpers. It covers modifier rejection, key repeat policy, visible-order
ring traversal, numbered selection, whitespace token matching, culture-independent
comparison, and search ranking. A failing check returns exit code 1.

These checks exercise command selection and search behavior. Native Chromium focus,
popup dismissal, screen-reader output, and visible tab focus still require desktop
interaction checks in the running shell.
