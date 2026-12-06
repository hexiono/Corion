# Corion Troubleshooter

For **3.24 - Shield Startup Fix**, Windows 10 build 19041 or later, x64.

Corion is an early browser preview. Crashes, incomplete features, and website
compatibility problems are possible. A passed check does not prove that the
browser is secure, reliable, or free of defects.

## Start

1. Extract every file from the ZIP to a local folder.
2. Double-click **Start-Corion-Troubleshooter.cmd**.
3. Select **Check installation**. If Corion was installed elsewhere, select
   **Choose Corion folder** and choose the folder containing `Corion.exe`.
4. Read **Results** and **Report preview (JSON)**.
5. Select **Save report** to save a new `.json` file outside the application and
   profile folders. Nothing uploads. Sharing a report is your choice.

No administrator access is needed. The launcher uses Windows PowerShell 5.1
and Windows Forms provided by Windows; it does not need .NET 8 to run.
`-ExecutionPolicy Bypass` applies only to that process. It does not change the
computer's execution policy. Organization policy may prevent scripts from
running; ask your administrator about that policy.

## What it checks

- Fixed required file names under the chosen application folder, defaulting to
  `%LOCALAPPDATA%\Programs\Corion`: Corion, CEF, both native bridges, pages,
  and core assets. It checks presence, nonzero size, and numeric EXE/DLL version
  resources when available. It does not read JSON, HTML, or asset contents.
- Windows version and architecture.
- Stable .NET 8 Desktop runtime version folders in the standard x64
  `Program Files\dotnet\shared\Microsoft.WindowsDesktop.App` location.
- The x64 Visual C++ runtime registration and numeric version, with minimum
  version `14.44.0.0` for this release.

The tool reads file metadata and version resources without loading or executing
Corion, CEF, or native DLLs. It does not repair, install, remove, kill processes,
change registry values, or access a network. Network locations and file or
directory links are skipped or rejected. It never overwrites existing files.

Missing files can mean the wrong application folder or a different release.
A version mismatch alone does not mean corruption. Presence checks do not
verify hashes, signatures, or DLL compatibility. Nonstandard runtime installs
may not be detected. Numeric file version metadata may be unavailable.

This is a **user troubleshooting tool**, not a breakpoint debugger or a bundle
of developer debugging symbols. It cannot diagnose every crash.

## Report privacy

Reports contain only fixed file names, check statuses, numeric versions,
architecture, tool release, and the report's UTC creation time. They exclude
your account name, computer name, full installation paths, browsing addresses,
history, passwords, cookies, profile/settings JSON data, and raw logs. The tool
does not read crash logs. Only the explicitly chosen report file is created.

Review the report preview before sharing. If you choose to send raw browser
logs separately, inspect and redact them yourself: logs may contain sensitive
data. Publishing an issue or attachment can make its contents public.

## Command line

From Windows PowerShell, with an existing local folder and a new output file:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Corion-Troubleshooter.ps1 -NoGui -InstallDirectory 'C:\Example\Corion' -OutputPath 'C:\Example\Corion-report.json'
```

Exit code `0` means the check ran and the report was saved. Read
`summary.status` to determine whether anything needs attention. Exit code `1`
means the check or save could not finish. Console errors omit supplied paths.

Schema version **1**: `schemaVersion`, `generatedAtUtc`, `tool`, `privacy`,
`system`, `prerequisites`, `installation`, and `summary`. Installation entries
use fixed `name`, `status`, and nullable numeric `fileVersion`; no full paths.
