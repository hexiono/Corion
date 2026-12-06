<#
  Look check (plan phase 0): screenshots of Corion's window in two builds or two settings,
  compared pixel by pixel. Nothing may look different from 4.35.

    .\look-check.ps1 -ExeA <4.35 Corion.exe> -ExeB <lean Corion.exe> [-EnvB @{ CORION_WPF_RENDER = 'gpu' }]  (software WPF is the default since 25 Nov)

  For each page and window size: A.png, B.png, diff.png (changed pixels in red) in bench\look\<name>\,
  plus a table: changed pixels and the box they sit in. The clock on the start page can tick
  between shots; its box is reported so it can be told apart from real differences.
#>
param(
    [Parameter(Mandatory)][string]$ExeA,
    [Parameter(Mandatory)][string]$ExeB,
    [hashtable]$EnvA = @{}, [hashtable]$EnvB = @{},
    [string]$Name = 'check',
    [string[]]$Pages = @('corion://start/', 'http://127.0.0.1:8765/look-test.html'),
    [string[]]$Sizes = @('1136x757', '1600x900', '1920x1080'),
    [int]$Wait = 12,
    [int]$Tolerance = 24   # per-channel difference ignored (font anti-aliasing noise)
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class LW {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool repaint);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  // The browser window = the largest visible top-level window of the process.
  public static IntPtr MainOf(int pid) { IntPtr best = IntPtr.Zero; long area = 0;
    EnumWindows((h, l) => { int p; GetWindowThreadProcessId(h, out p); if (p == pid && IsWindowVisible(h)) { RECT r; GetWindowRect(h, out r);
      long a = (long)(r.R - r.L) * (r.B - r.T); if (a > area) { area = a; best = h; } } return true; }, IntPtr.Zero); return best; }
  public static int[] Diff(System.Drawing.Bitmap a, System.Drawing.Bitmap b, System.Drawing.Bitmap outImg, int tol) {
    int w = Math.Min(a.Width, b.Width), h = Math.Min(a.Height, b.Height); int n = 0, x0 = w, y0 = h, x1 = -1, y1 = -1;
    var r = new System.Drawing.Rectangle(0, 0, w, h); var f = System.Drawing.Imaging.PixelFormat.Format32bppArgb;
    var da = a.LockBits(r, System.Drawing.Imaging.ImageLockMode.ReadOnly, f); var db = b.LockBits(r, System.Drawing.Imaging.ImageLockMode.ReadOnly, f);
    var dout = outImg.LockBits(r, System.Drawing.Imaging.ImageLockMode.WriteOnly, f);
    int sa = da.Stride, sb = db.Stride, so = dout.Stride;
    var pa = new byte[sa * h]; var pb = new byte[sb * h]; var po = new byte[so * h];
    Marshal.Copy(da.Scan0, pa, 0, pa.Length); Marshal.Copy(db.Scan0, pb, 0, pb.Length);
    for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int i = y * sa + x * 4, j = y * sb + x * 4, k = y * so + x * 4;
      bool d = Math.Abs(pa[i]-pb[j]) > tol || Math.Abs(pa[i+1]-pb[j+1]) > tol || Math.Abs(pa[i+2]-pb[j+2]) > tol;
      byte g = (byte)((pa[i] + pa[i+1] + pa[i+2]) / 6);
      if (d) { n++; if (x<x0)x0=x; if (y<y0)y0=y; if (x>x1)x1=x; if (y>y1)y1=y; po[k]=0; po[k+1]=0; po[k+2]=255; po[k+3]=255; }
      else { po[k]=g; po[k+1]=g; po[k+2]=g; po[k+3]=255; } }
    Marshal.Copy(po, 0, dout.Scan0, po.Length); a.UnlockBits(da); b.UnlockBits(db); outImg.UnlockBits(dout);
    return new int[] { n, x0, y0, x1, y1, (a.Width != b.Width || a.Height != b.Height) ? 1 : 0 };
  }
}
"@ -ReferencedAssemblies System.Drawing
[void][LW]::SetProcessDPIAware()
$profileId = '10f405840c5a4c73a851488d7e19fed3'
$src = Get-Content "$PSScriptRoot\bench.ps1" -Raw
Invoke-Expression ([regex]::Match($src, '(?s)function Set-C4Session.*?\n}\r?\n').Value)

Add-Type -AssemblyName UIAutomationClient
# After an unclean exit, Corion shows "Recover previous session" over an empty window.
# In the temp test profile, "Restore tabs" brings back the one test tab.
function Find-Button([int]$procId, [string]$name) {
    # Windows can vanish mid-search (UI Automation then throws); treat that as "not found".
    try { Find-ButtonCore $procId $name } catch { $null }
}
function Find-ButtonCore([int]$procId, [string]$name) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $root.FindAll('Children', [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.ProcessId -eq $procId } | ForEach-Object {
        $_.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) } | Where-Object {
        $_.Current.Name -eq $name -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Button' } | Select-Object -First 1
}
function Resolve-RecoveryPrompt([int]$procId) {
    for ($i = 0; $i -lt 8; $i++) {
        if ($btn = Find-Button $procId 'Restore tabs') {
            Write-Warning 'Recovery prompt found; restoring the test tab'
            $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 3
            # The panel stays open if a tab could not be restored; it then blocks closing.
            if ($d = Find-Button $procId 'Discard backup') { Write-Warning 'Panel still open; discarding the test backup'; $d.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 2 }
            return
        }
        Start-Sleep -Milliseconds 700
    }
}

function Capture($exe,[hashtable]$envs, $url, $w, $h, $out) {
    Set-C4Session $url
    $saved = @{}; foreach ($k in $envs.Keys) { $saved[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $envs[$k]) }
    try { $p = Start-Process $exe -ArgumentList "--corion-profile=$profileId" -PassThru }
    finally { foreach ($k in $envs.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) } }
    try {
        $deadline = (Get-Date).AddSeconds(30)
        while ($p.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300; $p.Refresh() }
        Resolve-RecoveryPrompt $p.Id
        $hw = [LW]::MainOf($p.Id)
        [void][LW]::ShowWindow($hw, 1); [void][LW]::MoveWindow($hw, 40, 30, $w, $h, $true)
        Start-Sleep $Wait
        # A restored tab shows "Recovered tab" until its page has loaded.
        for ($i = 0; $i -lt 30; $i++) { $p.Refresh(); if ($p.MainWindowTitle -notmatch '^Recovered tab') { break }; Start-Sleep 1 }
        # Corion may re-apply its saved window size after start: set the size again until it sticks.
        $r = New-Object LW+RECT
        for ($i = 0; $i -lt 5; $i++) {
            $hw = [LW]::MainOf($p.Id); [void][LW]::MoveWindow($hw, 40, 30, $w, $h, $true); Start-Sleep 2
            [void][LW]::GetWindowRect($hw, [ref]$r); if (($r.R - $r.L) -eq $w -and ($r.B - $r.T) -eq $h) { break }
        }
        if (($r.R - $r.L) -ne $w -or ($r.B - $r.T) -ne $h) { Write-Warning "Window is $($r.R - $r.L)x$($r.B - $r.T), wanted ${w}x$h" }
        $bmp = New-Object System.Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T)
        $g = [System.Drawing.Graphics]::FromImage($bmp); $dc = $g.GetHdc()
        [void][LW]::PrintWindow($hw, $dc, 2); $g.ReleaseHdc($dc); $g.Dispose()
        $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
        $p.Refresh(); $script:lastTitle = $p.MainWindowTitle
    } finally {
        $p.CloseMainWindow() | Out-Null
        for ($i = 0; $i -lt 20 -and -not $p.HasExited; $i++) { Start-Sleep 1 }
        if (-not $p.HasExited) { Write-Warning 'Window did not close; forcing'; $p.Kill() }
        Start-Sleep 2
    }
}

# Local server for the fixed test page (Corion does not restore file:// tabs).
$server = Start-Process python -ArgumentList '-m','http.server','8765','--bind','127.0.0.1' -WorkingDirectory $PSScriptRoot -PassThru -WindowStyle Hidden
Start-Sleep 2
try { $null = Invoke-WebRequest 'http://127.0.0.1:8765/look-test.html' -UseBasicParsing -TimeoutSec 5 } catch { throw "Test page server did not start: $_" }
$dir = Join-Path $PSScriptRoot "look\$Name"; New-Item -ItemType Directory -Force $dir | Out-Null
$rows = foreach ($page in $Pages) {
    $pageName = if ($page -like 'corion://*') { ($page -replace 'corion://|/','') } else { [IO.Path]::GetFileNameWithoutExtension($page) }
    foreach ($s in $Sizes) {
        $w, $h = $s -split 'x' | ForEach-Object { [int]$_ }
        $base = Join-Path $dir "$pageName-$s"
        Capture $ExeA $EnvA $page $w $h "$base-A.png"; $titleA = $script:lastTitle
        Capture $ExeB $EnvB $page $w $h "$base-B.png"; $titleB = $script:lastTitle
        $a = [System.Drawing.Bitmap]::FromFile("$base-A.png"); $b = [System.Drawing.Bitmap]::FromFile("$base-B.png")
        $o = New-Object System.Drawing.Bitmap ([Math]::Min($a.Width, $b.Width)), ([Math]::Min($a.Height, $b.Height))
        $d = [LW]::Diff($a, $b, $o, $Tolerance)
        $o.Save("$base-diff.png", [System.Drawing.Imaging.ImageFormat]::Png); $a.Dispose(); $b.Dispose(); $o.Dispose()
        [pscustomobject]@{ Page = $pageName; Size = $s; ChangedPixels = $d[0]; Box = if ($d[0]) { "$($d[1]),$($d[2])-$($d[3]),$($d[4])" } else { '' }; SizeMismatch = [bool]$d[5]; TitleA = $titleA; TitleB = $titleB }
    }
}
$rows | Format-Table -AutoSize | Out-String -Width 200
$rows | ConvertTo-Json | Set-Content -Encoding utf8 (Join-Path $dir 'result.json')
Stop-Process -Id $server.Id -ErrorAction SilentlyContinue
