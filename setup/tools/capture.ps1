<#
  Screenshots of the setup preview, one PNG per screen, taken from the window itself
  (PrintWindow), so other windows on the desktop never end up in the picture.
  .\tools\capture.ps1 -Screens welcome,engine -Lang en -Out design
#>
param(
    [string[]]$Screens = @('welcome', 'engine', 'options', 'error', 'progress', 'finish', 'manage', 'remove', 'uninstall', 'removed', 'repair', 'repairfail', 'repairfailed'),
    [string]$Lang = 'en',
    [string]$Out = (Join-Path $PSScriptRoot '..\design'),
    [string]$Exe = (Join-Path $PSScriptRoot '..\out\CorionSetupPreview.exe'),
    [double]$Wait = 2.5
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
if (-not ('CapWin' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class CapWin {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
}
# Real pixel sizes on scaled displays (125%, 150%); otherwise the picture is cut off.
[void][CapWin]::SetProcessDPIAware()
New-Item -ItemType Directory -Force $Out | Out-Null
foreach ($screen in $Screens) {
    $p = Start-Process -FilePath $Exe -ArgumentList "screen=$screen", "lang=$Lang" -PassThru
    $deadline = (Get-Date).AddSeconds(10)
    while ($p.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100; $p.Refresh() }
    $wait = if ($PSBoundParameters.ContainsKey('Wait')) { $Wait } elseif ($screen -eq 'progress') { 4.5 } elseif ($screen -eq 'uninstall') { 3 } elseif ($screen -eq 'repair') { 5.5 } elseif ($screen -eq 'repairfail') { 6.4 } elseif ($screen -eq 'welcome') { 3 } else { $Wait }
    Start-Sleep -Milliseconds ([int]($wait * 1000))
    $h = $p.MainWindowHandle
    $r = New-Object CapWin+RECT
    [void][CapWin]::GetWindowRect($h, [ref]$r)
    $bmp = New-Object Drawing.Bitmap ($r.Right - $r.Left), ($r.Bottom - $r.Top), ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.Clear([Drawing.Color]::FromArgb(255, 42, 42, 46))
    $dc = $g.GetHdc()
    [void][CapWin]::PrintWindow($h, $dc, 2)
    $g.ReleaseHdc($dc); $g.Dispose()
    # If WPF drew the window smaller than its frame (a DPI change mid-start), trim the empty fill.
    $fill = [Drawing.Color]::FromArgb(255, 42, 42, 46).ToArgb()
    $w = $bmp.Width; $h = $bmp.Height
    while ($w -gt 100 -and $bmp.GetPixel($w - 1, 40).ToArgb() -eq $fill) { $w-- }
    while ($h -gt 100 -and $bmp.GetPixel(40, $h - 1).ToArgb() -eq $fill) { $h-- }
    if ($w -lt $bmp.Width -or $h -lt $bmp.Height) {
        $crop = $bmp.Clone((New-Object Drawing.Rectangle 0, 0, $w, $h), $bmp.PixelFormat)
        $bmp.Dispose(); $bmp = $crop
    }
    $file = Join-Path $Out ("{0}-{1}.png" -f $screen, $Lang)
    $bmp.Save($file, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    Stop-Process -Id $p.Id -Force
    Write-Output $file
}
