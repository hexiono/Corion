# Reading library and translation checks

Run `dotnet run --project tests/Corion.ReadingLibrary.Tests/Corion.ReadingLibrary.Tests.csproj` on Windows with .NET 8.

The standalone fixture uses a temporary profile and does not contact a translation provider. It verifies text/metadata persistence, duplicate replacement, deletion, defensive snapshots, change notifications, item/block/article/serialized-byte limits, failed-write preservation, invalid schema/data preservation, source URL guards and escaped translation destinations. It also creates and renders the native reading and consent windows, checks literal markup stays text, and exercises the search empty state.

The native preview is written to `%TEMP%/Corion-ReadingLibrary-preview.png`. These checks do not claim live CEF extraction, real Google translation availability, private-session integration or DNS resolution checks; those require the full shell and runtime verification. URL validation rejects literal local/private addresses and internal hostname suffixes; it does not resolve arbitrary DNS names.
