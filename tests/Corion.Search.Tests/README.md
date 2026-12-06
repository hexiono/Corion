# Search routing and upgrade checks

Run `dotnet run --project tests/Corion.Search.Tests/Corion.Search.Tests.csproj --configuration Release`.

Checks cover default Brave routing, query encoding, direct website navigation,
custom providers, and migration of the former Corion endpoint through the real
settings store. Settings checks use disposable temporary files; the live browser
profile is untouched. A failing check returns exit code 1.

History checks cover persistence, deduplication, filtering, the 500-entry cap,
private-tab exclusion, per-entry/session removal, clear, and preservation of an
unreadable file until explicit clear. These checks do not automate native
address-bar clicks or Chromium focus.
