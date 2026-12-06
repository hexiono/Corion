> Final9November outcome: the parent-HWND lifetime fix and live-target sleep-probe correction passed two expanded176-assertion156 runs, the primary176-assertion run,1/10/30 restoration and6 rapid normal/private close cases. The primary project now uses156.0.150. Earlier blocker/reproduction entries below are retained as investigation history. See docs/architecture/CORION_400_DEFAULT_SPEED.md for final limits.

# Isolated engine diagnosis (9 November 2026)

This fixture owns no Corion project reference. It exercises real WPF HwndHost
controls, script execution, retained form state, two windows (10/30 controls),
native OnBeforeClose signals and complete CEF shutdown. Profiles are random
temporary directories; it does not touch a user profile. No Chromium switches
or sandbox/security changes are used. This is a compatibility diagnostic,
not a page paint benchmark or broad extension/security certification.

Use the local .NET 10 SDK. Build baseline normally; isolate candidate intermediate
and output directories so native binaries cannot mix:

```powershell
$sdk = "$env:LOCALAPPDATA/CorionDev/dotnet/dotnet.exe"
& $sdk build tests/Corion.EngineCompatibility.Tests -c Release -p:EngineVersion=152.0.100
& $sdk build tests/Corion.EngineCompatibility.Tests -c Release -p:EngineVersion=156.0.150 -p:BaseIntermediateOutputPath=obj156/ -p:OutputPath=bin156/
& $sdk tests/Corion.EngineCompatibility.Tests/bin156/Corion.EngineCompatibility.Tests.dll 30 chrome
```

Run 1, 10 and 30 as separate processes. `chrome` selects Corion's normal-tab
runtime; omitting it selects Alloy (Corion private runtime). Serialize native
GUI tests with other app fixtures. The heartbeat includes initial WPF host
creation and reports maximum dispatcher gap, not an input latency percentile.
Memory covers only the browser parent process, not all Chromium subprocesses.

## Controlled observations

Logs are under `obj/speed-engine/minimal-*`.

| Engine/runtime | 1 | 10 | 30 | Frame-info timeout |
| --- | --- | --- | --- | --- |
| 152.0.100 Alloy | pass | pass | pass | none |
| 152.0.100 Chrome | pass | pass | pass | reproduced at 10 and 30 |
| 156.0.150 Chrome | pass | pass | pass | none |

For Chrome/30, baseline all-ready at 9534ms, shutdown complete 11064ms;
candidate all-ready 8934ms, shutdown 10316ms. These are single local observations,
not a claimed general speed percentage. Baseline maximum dispatcher gap 734ms;
candidate 901ms. Baseline emitted four native frame-info timeouts while all 30
documents remained scriptable and all native closures succeeded.

The timeout reproduces without Corion services, Shield/CDP observers, custom
browser-process callbacks, or application frame callbacks. This rules those
components out as necessary causes of this particular warning. It does not
prove the application has no independent UI stalls. Changing only runtime from
Alloy to Chrome exposes the baseline warning; changing only engine removes it
in the tested Chrome cases.

CEF's [browser_info_manager source](https://raw.githubusercontent.com/chromiumembedded/cef/master/libcef/browser/browser_info_manager.cc)
sets a 2000ms pending browser-info timeout. Its timeout comments describe Chrome
UI RenderFrameHosts without an owning CefBrowserHost and print preview as
expected cases. Newer code also explicitly excludes unowned Chrome UI content.
This is consistent with the reproduction; identifying the exact hidden frame
requires native symbols and is not established from a log line alone.

Source inspection: `App.OnStartup` initializes CEF synchronously on startup;
its custom BrowserProcessHandler has no OnContextInitialized override and only
queues relaunch work. `MainWindow.QueueUi` uses BeginInvoke. Frame-load callbacks
copy frame values before dispatching; `TabSession.TrackAddress` only updates a
ConcurrentDictionary. Shield resource preparation returns ContinueAsync and
awaits bounded preparation on a worker, rather than blocking a CEF thread on
the WPF dispatcher. This audit found no startup callback circular wait.

## Full Corion candidate

`stage-full.ps1` generates isolated projects under `obj/speed-engine/full-VERSION`
with absolute source/content references. It does not copy the repository,
change primary package versions, or build the native Rust dependencies. It
reuses existing native Corion DLLs. Main application and native fixture have
separate intermediate directories. Sources are read at build time, so serialize
with changes to source being verified and record the build log.

```powershell
& tests/Corion.EngineCompatibility.Tests/stage-full.ps1 -Version 156.0.150
& $sdk build obj/speed-engine/full-156.0.150/NativeFixture.csproj -c Release
& $sdk obj/speed-engine/full-156.0.150/bin/Release/net10.0-windows10.0.19041.0/win-x64/NativeFixture.dll
```

Initial full candidate run: 145 assertions passed, exit 0, including six native
instances, private-context purge/Burn, site controls and repeated native disposal.
No browser_info_manager warnings; three Shield cancellation fallbacks remained.
Log `obj/speed-engine/full-156-native.log`. This clean output did not reproduce
the historical exit -36861. The historical failure's root cause is unproven;
do not label it memory corruption/OOM or assert clean output definitively fixes it.

Upstream [v156.0.150 release](https://github.com/cefsharp/CefSharp/releases/tag/v156.0.150)
reports CEF 156.0.15 / Chromium 156.0.8078.80 (3 November 2026).
Migration still requires root integration, clean full app output and regression
checks; an isolated fixture does not authorize a public release or installer.

## Expanded-suite blocker and diagnosed shell fix

The second full candidate run exposed a separate managed WPF closing bug:
closing a command palette can synchronously raise Deactivated before Closed,
which called CloseForOwnerChange and reentered Window.Close. The actual
InvalidOperationException and managed stack are retained in
`obj/speed-engine/full-156-repeat-crash.log` and `full-156-repeat-stacks.log`.
The palette now retires in OnClosing before callbacks run. A deterministic
LocalLibrary test reenters owner-change closing from Closing and failed with
the same VerifyNotClosing exception before the fix; all 13 checks pass after it.

After rebuilding with the expanded startup/restoration tests, candidate 156
again terminated with exit -36861 after the restored split-window assertions.
The failure repeated under ProcDump after fixture context cleanup was corrected.
This rules out the earlier stale-output theory as a verified fix. Keep 152.0.100
until the original native trigger is resolved and the expanded candidate suite
passes repeatedly. Logs: `full-156-fixed-1.log`, `full-156-procdump-readable.log`,
`full-156-build-cleanup.log`. Exact candidate versions/hashes are in
`candidate-156-manifest.json` under `obj/speed-engine`.

Positive upstream decoding: [Crashpad termination_codes.h](https://raw.githubusercontent.com/chromium/crashpad/main/util/win/termination_codes.h)
defines `0xffff7003` as `kTerminationCodeNotConnectedToHandler`: a dump was
requested for a client never registered with the crash handler. This is a
secondary crash-reporting exit code, not the original exception diagnosis.
ProcDump observed native breakpoint 0x80000003 immediately before this exit.
It does not establish OOM, a security-cookie failure or a Chromium bad message.
The 38 MB termination dump is retained locally under `obj/speed-engine/dumps`;
only a surviving native worker remains, so it does not reveal the faulting stack.
No global WER/debugger configuration was changed and no dump was uploaded.

A second capture stopped on the first native breakpoint and preserved the
fault context: `breakpoint-dumps/NativeFixture.exe_261109_200014.dmp`, with
`full-156-breakpoint-stack.log` and `full-156-breakpoint-managed.log`.
The crashing thread is CrBrowserMain at libcef+0x22f5a26 (breakpoint/ud2).
At the same instant WPF is in `ChromiumWebBrowser.DestroyWindowCore` through
`HwndHost.Dispose`, `MainWindow.DisposeTabBrowser`, `MainWindow.OnClosed`,
and `StartupRestorationIntegration.Run`'s immediate window close. Root also
reproduced a native breakpoint on baseline 152 at that expanded fixture step.
This establishes a shared window/browser disposal trigger, rather than a
156-only tab-count limit. Exact native CHECK identification requires symbols;
the captured libcef frames are offsets/stack scans, not symbolized diagnoses.
The fixture originally closed newly awakened browsers before initialization;
its owner added bounded readiness and application-owned window registration.
That test correction alone must not be called proof that rapid user closes
during creation are safe.

The first benchmark against an earlier staged binary produced 1/10/30 metrics
but failed shutdown because detached fixture windows had not released their
session contexts. That fixture cleanup is now fixed by its owner; those metrics
are diagnostic only and the failed exit is not an engine compatibility pass.

