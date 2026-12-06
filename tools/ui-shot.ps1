<#
  UI preview screenshots (from the screen, so popups and menus are included).
  .\tools\ui-shot.ps1 -Out design\menu.png -Invoke "Corion menu"            # start (if needed), open the menu, capture
  .\tools\ui-shot.ps1 -Out design\shot.png -Window "Welcome to Corion"     # capture another top-level window by title
  Only ever touches the preview build's Corion.exe (matched by path), never an installed Corion.
#>
param(
    [Parameter(Mandatory)] [string]$Out,
    [string]$Invoke = '',
    [string]$Window = '',
    [double]$Wait = 1.2,
    [switch]$Restart
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes
if (-not ('UiShot' -as [type])) {
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class UiShot {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
}
'@
}
[void][UiShot]::SetProcessDPIAware()
$root = Split-Path $PSScriptRoot
$exe = Join-Path $root 'bin\Debug\net10.0-windows10.0.19041.0\win-x64\Corion.exe'
$mine = { Get-Process Corion -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } }
if ($Restart) { & $mine | Stop-Process -Force; Start-Sleep 1 }
if (-not (& $mine)) { Start-Process $exe | Out-Null; Start-Sleep 9 }
$proc = & $mine | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$auto = [System.Windows.Automation.AutomationElement]
$cond = New-Object System.Windows.Automation.PropertyCondition($auto::ProcessIdProperty, $proc.Id)
$windows = $auto::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
if ($Window) {
    # Owned windows (setup, release notes) sit under the main window in the automation tree.
    $winType = New-Object System.Windows.Automation.PropertyCondition($auto::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window)
    $all = @($windows) + @($windows | ForEach-Object { $_.FindAll([System.Windows.Automation.TreeScope]::Children, $winType) })
    $target = $all | Where-Object { $_.Current.Name -like "*$Window*" } | Select-Object -First 1
} else { $target = $auto::FromHandle($proc.MainWindowHandle) }
if (-not $target) { throw "window not found: $Window ($(($windows | ForEach-Object { $_.Current.Name }) -join ', '))" }
$h = [IntPtr]$target.Current.NativeWindowHandle
[void][UiShot]::SetForegroundWindow($h)
Start-Sleep -Milliseconds 400
if ($Invoke) {
    $nameCond = New-Object System.Windows.Automation.PropertyCondition($auto::NameProperty, $Invoke)
    $el = $target.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCond)
    if (-not $el) { throw "element not found: $Invoke" }
    $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
Start-Sleep -Milliseconds ([int]($Wait * 1000))
$r = New-Object UiShot+RECT; [void][UiShot]::GetWindowRect($h, [ref]$r)
$w = $r.R - $r.L; $hgt = $r.B - $r.T
$bmp = New-Object Drawing.Bitmap $w, $hgt
$g = [Drawing.Graphics]::FromImage($bmp)
if ($Invoke -eq 'Corion menu') { $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size) }   # menus are separate popup windows: take them from the screen
else { $dc = $g.GetHdc(); [void][UiShot]::PrintWindow($h, $dc, 2); $g.ReleaseHdc($dc) } # a window on its own, whatever is on top of it
$g.Dispose()
$full = if ([IO.Path]::IsPathRooted($Out)) { $Out } else { Join-Path $root $Out }
New-Item -ItemType Directory -Force (Split-Path $full) | Out-Null
$bmp.Save($full); $bmp.Dispose(); $full
