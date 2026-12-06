#Requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$NoGui,
    [string]$InstallDirectory,
    [string]$OutputPath
)

# Windows PowerShell 5.1 / .NET Framework only. Never load installed binaries.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$script:ToolVersion = '3.24.0'
$script:TargetRelease = '3.24 - Shield Startup Fix'
$script:RequiredFiles = @(
    'Corion.exe', 'Corion.dll', 'Corion.deps.json', 'Corion.runtimeconfig.json',
    'CefSharp.dll', 'CefSharp.Core.dll', 'CefSharp.Core.Runtime.dll', 'CefSharp.Wpf.dll',
    'CefSharp.BrowserSubprocess.exe', 'CefSharp.BrowserSubprocess.dll',
    'CefSharp.BrowserSubprocess.Core.dll', 'CefSharp.BrowserSubprocess.runtimeconfig.json',
    'Ijwhost.dll', 'libcef.dll', 'chrome_elf.dll', 'icudtl.dat', 'resources.pak',
    'chrome_100_percent.pak', 'chrome_200_percent.pak', 'v8_context_snapshot.bin',
    'd3dcompiler_47.dll', 'dxcompiler.dll', 'dxil.dll', 'vulkan-1.dll',
    'vk_swiftshader.dll', 'vk_swiftshader_icd.json', 'locales/en-US.pak',
    'corion_adblock.dll', 'corion_music.dll', 'QRCoder.dll',
    'Microsoft.Toolkit.Uwp.Notifications.dll', 'Microsoft.Windows.SDK.NET.dll', 'WinRT.Runtime.dll',
    'Pages/start.html', 'Pages/private.html', 'Pages/settings.html', 'Pages/error.html',
    'Pages/research.html', 'Pages/reader.html', 'Pages/clock.js', 'Pages/clock.css',
    'Pages/homepage-reference.css', 'Pages/home-folders.js', 'Pages/home-folders.css',
    'Pages/ambient-background.js', 'Pages/mods-layout.js', 'Pages/mods-editor.js',
    'Pages/mods-editor.css', 'Pages/release-summary.js', 'Pages/release-summary.css',
    'Pages/release-notes.json', 'assets/brand/corion-logo.png',
    'assets/backgrounds/bhimbetka-hunt.jpg', 'assets/backgrounds/bhimbetka-horse.jpg',
    'assets/backgrounds/bhimbetka-boar.jpg', 'assets/backgrounds/private-cave.jpg',
    'assets/adblock/manifest.json', 'assets/adblock/resources.json',
    'assets/adblock/easylist.txt', 'assets/adblock/easyprivacy.txt'
)

function Get-LocalAppDataPath {
    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) { return $env:LOCALAPPDATA }
    return [Environment]::GetFolderPath('LocalApplicationData')
}

function ConvertTo-LocalPath([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path) -or $Path -notmatch '\A[A-Za-z]:[\\/]' -or
        $Path.Substring(2).Contains(':') -or $Path -match '[\x00-\x1F\x7F<>"|?*]') {
        throw 'Choose a folder or file on a local drive. Network locations are not inspected.'
    }
    $full = [IO.Path]::GetFullPath($Path)
    $drive = New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($full))
    if ($drive.DriveType -notin @([IO.DriveType]::Fixed, [IO.DriveType]::Removable)) {
        throw 'Choose a folder or file on a local drive. Network locations are not inspected.'
    }
    return $full.TrimEnd([char[]]@('\', '/'))
}

function Get-DirectoryState([string]$Path) {
    # Inspect each ancestor before the child: never follow a directory junction,
    # symbolic link, or cloud reparse point into profile data or a remote share.
    $root = [IO.Path]::GetPathRoot($Path)
    $cursor = $root
    $parts = $Path.Substring($root.Length).Split([char]'\', [StringSplitOptions]::RemoveEmptyEntries)
    foreach ($part in @('') + $parts) {
        if ($part) { $cursor = Join-Path $cursor $part }
        try {
            $item = Get-Item -LiteralPath $cursor -Force -ErrorAction Stop
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return 'skipped-link' }
            if (-not $item.PSIsContainer) { return 'unavailable' }
        }
        catch [System.Management.Automation.ItemNotFoundException] { return 'missing' }
        catch { return 'unavailable' }
    }
    return 'present'
}

function Get-NumericFileVersion([string]$Path) {
    # FileVersionInfo reads the version resource. It does not load/execute the DLL.
    # Only numeric fields are used; arbitrary resource strings never enter reports.
    try {
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
        if ($version.FileMajorPart -eq 0 -and $version.FileMinorPart -eq 0 -and
            $version.FileBuildPart -eq 0 -and $version.FilePrivatePart -eq 0) { return $null }
        return ('{0}.{1}.{2}.{3}' -f $version.FileMajorPart, $version.FileMinorPart, $version.FileBuildPart, $version.FilePrivatePart)
    }
    catch { return $null }
}

function Get-InstallationResult([string]$Directory, [string]$Location) {
    $state = Get-DirectoryState $Directory
    $files = New-Object 'Collections.Generic.List[object]'
    foreach ($name in $script:RequiredFiles) {
        $status = 'not-checked'
        $version = $null
        if ($state -eq 'present') {
            $path = Join-Path $Directory $name.Replace('/', '\')
            $parentState = Get-DirectoryState (Split-Path -Parent $path)
            if ($parentState -eq 'missing') { $status = 'missing' }
            elseif ($parentState -eq 'skipped-link') { $status = 'skipped-link' }
            elseif ($parentState -ne 'present') { $status = 'unavailable' }
            else {
                try {
                    $item = Get-Item -LiteralPath $path -Force -ErrorAction Stop
                    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { $status = 'skipped-link' }
                    elseif ($item.PSIsContainer) { $status = 'not-a-file' }
                    elseif ($item.Length -eq 0) { $status = 'empty' }
                    else {
                        $status = 'present'
                        if ([IO.Path]::GetExtension($name) -in @('.dll', '.exe')) { $version = Get-NumericFileVersion $path }
                    }
                }
                catch [System.Management.Automation.ItemNotFoundException] { $status = 'missing' }
                catch { $status = 'unavailable' }
            }
        }
        $files.Add([pscustomobject][ordered]@{ name = $name; status = $status; fileVersion = $version })
    }
    $appVersion = ($files | Where-Object { $_.name -eq 'Corion.exe' }).fileVersion
    $releaseComparison = 'unavailable'
    if ($null -ne $appVersion) {
        $releaseComparison = if ($appVersion -eq ($script:ToolVersion + '.0')) { 'target-release' } else { 'different-release' }
    }
    return [pscustomobject][ordered]@{
        location = $Location
        directoryStatus = $state
        browserFileVersion = $appVersion
        releaseComparison = $releaseComparison
        files = @($files.ToArray())
    }
}

function Get-WindowsResult {
    $version = [Environment]::OSVersion.Version.ToString()
    # The 64-bit registry gives the actual OS build even when the host manifest
    # reports an older compatibility version. Discard all free-form strings.
    $base = $null; $key = $null
    try {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
        $key = $base.OpenSubKey('SOFTWARE\Microsoft\Windows NT\CurrentVersion', $false)
        if ($null -ne $key) {
            $major = [string]$key.GetValue('CurrentMajorVersionNumber')
            $minor = [string]$key.GetValue('CurrentMinorVersionNumber')
            $build = [string]$key.GetValue('CurrentBuildNumber')
            $revision = [string]$key.GetValue('UBR')
            if ($major -match '\A[0-9]{1,3}\z' -and $minor -match '\A[0-9]{1,3}\z' -and
                $build -match '\A[0-9]{1,8}\z' -and $revision -match '\A[0-9]{1,8}\z') {
                $version = "$major.$minor.$build.$revision"
            }
        }
    }
    catch { }
    finally { if ($null -ne $key) { $key.Dispose() }; if ($null -ne $base) { $base.Dispose() } }
    $architecture = 'unknown'
    $reported = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    switch ($reported) { 'AMD64' { $architecture = 'x64' }; 'x86' { $architecture = 'x86' }; 'ARM64' { $architecture = 'arm64' } }
    return [pscustomobject][ordered]@{
        operatingSystem = 'Windows'
        windowsVersion = $version
        osArchitecture = $architecture
        toolProcessArchitecture = $(if ([Environment]::Is64BitProcess) { 'x64' } else { 'x86' })
    }
}

function Get-DotNetResult {
    $status = 'missing'; $versions = @()
    try {
        $programFiles = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
        $base = ConvertTo-LocalPath (Join-Path $programFiles 'dotnet\shared\Microsoft.WindowsDesktop.App')
        $directoryState = Get-DirectoryState $base
        if ($directoryState -eq 'present') {
            $versions = @(Get-ChildItem -LiteralPath $base -Directory -Force | Where-Object {
                $_.Name -match '\A8\.0\.[0-9]{1,8}\z' -and
                ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0
            } | ForEach-Object { $_.Name } | Sort-Object { [version]$_ })
            if ($versions.Count -gt 0) { $status = 'present' }
        }
        elseif ($directoryState -ne 'missing') { $status = 'unavailable' }
    }
    catch { $status = 'unavailable' }
    return [pscustomobject][ordered]@{ status = $status; versions = @($versions); check = 'standard-x64-desktop-runtime-folder' }
}

function Get-VisualCppResult {
    $status = 'missing'; $version = $null; $base = $null; $key = $null
    try {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
        $key = $base.OpenSubKey('SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', $false)
        if ($null -ne $key -and [string]$key.GetValue('Installed') -eq '1') {
            $raw = [string]$key.GetValue('Version')
            if ($raw -match '\Av?([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,8}\.[0-9]{1,8})\z') {
                $version = $Matches[1]
                $status = if ([version]$version -ge [version]'14.44.0.0') { 'present' } else { 'older-version' }
            }
            else { $status = 'version-unavailable' }
        }
    }
    catch { $status = 'unavailable' }
    finally { if ($null -ne $key) { $key.Dispose() }; if ($null -ne $base) { $base.Dispose() } }
    return [pscustomobject][ordered]@{ status = $status; version = $version; minimumVersion = '14.44.0.0'; check = 'x64-runtime-registry' }
}

function New-CorionReport([string]$Directory, [string]$Location) {
    $installation = Get-InstallationResult $Directory $Location
    $system = Get-WindowsResult
    $desktop = Get-DotNetResult
    $visualCpp = Get-VisualCppResult
    $issues = @($installation.files | Where-Object { $_.status -ne 'present' }).Count
    $status = if ($issues -gt 0 -or $installation.directoryStatus -ne 'present' -or
        $desktop.status -ne 'present' -or $visualCpp.status -ne 'present' -or $system.osArchitecture -ne 'x64' -or
        [version]$system.windowsVersion -lt [version]'10.0.19041') { 'attention' } else { 'checks-passed' }
    return [pscustomobject][ordered]@{
        schemaVersion = 1
        generatedAtUtc = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
        tool = [ordered]@{ name = 'Corion Troubleshooter'; version = $script:ToolVersion; targetRelease = $script:TargetRelease }
        privacy = [ordered]@{ scope = 'installation-and-system-only'; networkUsed = $false; profileDataRead = $false; rawLogsRead = $false; dllsLoaded = $false }
        system = $system
        prerequisites = [ordered]@{ dotNetDesktop8X64 = $desktop; visualCppX64 = $visualCpp }
        installation = $installation
        summary = [ordered]@{
            status = $status
            installationFilesNeedingAttention = $issues
            note = 'Presence and numeric version checks only. These checks do not prove file integrity, security, or browser reliability.'
        }
    }
}

function Save-CorionReport($Report, [string]$Path, [string]$Directory) {
    $destination = ConvertTo-LocalPath $Path
    if ([IO.Path]::GetExtension($destination) -ine '.json') { throw 'Choose a new filename ending in .json.' }
    foreach ($protected in @($Directory, (Join-Path (Get-LocalAppDataPath) 'Corion'))) {
        $protectedPath = (ConvertTo-LocalPath $protected).TrimEnd('\') + '\'
        if ($destination.StartsWith($protectedPath, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Save the report outside the Corion application and profile folders.'
        }
    }
    if ((Get-DirectoryState (Split-Path -Parent $destination)) -ne 'present') {
        throw 'Choose an existing local folder without directory links.'
    }
    $json = $Report | ConvertTo-Json -Depth 8
    $stream = $null; $writer = $null
    try {
        # Never overwrite an existing report, application file, or user file.
        $stream = New-Object IO.FileStream($destination, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        $writer = New-Object IO.StreamWriter($stream, (New-Object Text.UTF8Encoding $false))
        $writer.Write($json)
    }
    catch { throw 'The report could not be saved. Choose a new filename in a writable local folder.' }
    finally { if ($null -ne $writer) { $writer.Dispose() }; if ($null -ne $stream) { $stream.Dispose() } }
}

function Get-ReadableResults($Report) {
    $lines = New-Object 'Collections.Generic.List[string]'
    if ($Report.summary.status -eq 'checks-passed') { $lines.Add('Installation and prerequisite checks passed.') }
    else { $lines.Add('Some checks need attention. Review the results below.') }
    $lines.Add('')
    $lines.Add('Windows: ' + $Report.system.windowsVersion + ' / ' + $Report.system.osArchitecture)
    if ($Report.system.osArchitecture -ne 'x64') { $lines.Add('  This Corion preview targets x64 Windows; other architectures are not verified.') }
    if ([version]$Report.system.windowsVersion -lt [version]'10.0.19041') { $lines.Add('  This Corion build requires Windows 10 build 19041 or later.') }
    $lines.Add('.NET 8 Desktop x64: ' + $Report.prerequisites.dotNetDesktop8X64.status)
    if ($Report.prerequisites.dotNetDesktop8X64.versions.Count) { $lines.Add('  Versions: ' + ($Report.prerequisites.dotNetDesktop8X64.versions -join ', ')) }
    $lines.Add('Visual C++ x64 runtime: ' + $Report.prerequisites.visualCppX64.status)
    if ($Report.prerequisites.visualCppX64.version) { $lines.Add('  Version: ' + $Report.prerequisites.visualCppX64.version) }
    if ($Report.prerequisites.dotNetDesktop8X64.status -ne 'present' -or $Report.prerequisites.visualCppX64.status -ne 'present') {
        $lines.Add('  The current official Corion setup can check prerequisites. This tool makes no repairs.')
    }
    $lines.Add('')
    $lines.Add('Corion folder: ' + $Report.installation.directoryStatus)
    if ($Report.installation.browserFileVersion) { $lines.Add('Browser file version: ' + $Report.installation.browserFileVersion) }
    if ($Report.installation.releaseComparison -eq 'different-release') { $lines.Add('  This is a different release from the tool target. A version difference alone does not mean a damaged installation.') }
    elseif ($Report.installation.releaseComparison -eq 'unavailable') { $lines.Add('  Browser version metadata could not be read. Presence checks are still listed.') }
    $lines.Add('')
    foreach ($file in $Report.installation.files) {
        $suffix = if ($file.fileVersion) { ' / ' + $file.fileVersion } else { '' }
        $lines.Add(('{0}: {1}{2}' -f $file.status.ToUpperInvariant(), $file.name, $suffix))
    }
    $lines.Add('')
    $lines.Add('Missing files: confirm the chosen folder is the Corion application folder. A different release can have different files. Do not replace individual DLLs from download sites.')
    $lines.Add('Unavailable or skipped links: the tool does not follow directory links or bypass file permissions. Choose the actual local application folder.')
    $lines.Add('')
    $lines.Add($Report.summary.note)
    $lines.Add('Corion is an early public preview. A passed check cannot rule out crashes or website compatibility problems.')
    return $lines -join "`r`n"
}

function Show-CorionWindow([string]$Directory, [string]$Location) {
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    [Windows.Forms.Application]::EnableVisualStyles()
    $background = [Drawing.ColorTranslator]::FromHtml('#171714')
    $panelColor = [Drawing.ColorTranslator]::FromHtml('#22231E')
    $foreground = [Drawing.ColorTranslator]::FromHtml('#EDE8DB')
    $muted = [Drawing.ColorTranslator]::FromHtml('#AAA998')
    $accent = [Drawing.ColorTranslator]::FromHtml('#D1B68A')
    $script:SelectedDirectory = $Directory
    $script:SelectedLocation = $Location
    $script:CurrentReport = $null
    $form = New-Object Windows.Forms.Form
    $form.Text = 'Corion Troubleshooter'
    $form.ClientSize = New-Object Drawing.Size(990, 750)
    $form.MinimumSize = New-Object Drawing.Size(850, 700)
    $form.StartPosition = 'CenterScreen'
    $form.BackColor = $background
    $form.ForeColor = $foreground
    $form.Font = New-Object Drawing.Font('Segoe UI', 10)
    $form.AutoScaleMode = [Windows.Forms.AutoScaleMode]::Dpi
    $layout = New-Object Windows.Forms.TableLayoutPanel
    $layout.Dock = 'Fill'; $layout.ColumnCount = 1; $layout.RowCount = 7
    $layout.Padding = New-Object Windows.Forms.Padding(26, 20, 26, 20)
    foreach ($height in @(52, 55, 44, 48, 32)) { [void]$layout.RowStyles.Add((New-Object Windows.Forms.RowStyle([Windows.Forms.SizeType]::Absolute, $height))) }
    [void]$layout.RowStyles.Add((New-Object Windows.Forms.RowStyle([Windows.Forms.SizeType]::Percent, 100)))
    [void]$layout.RowStyles.Add((New-Object Windows.Forms.RowStyle([Windows.Forms.SizeType]::Absolute, 48)))
    $form.Controls.Add($layout)
    $heading = New-Object Windows.Forms.Label
    $heading.Text = 'CORION  /  TROUBLESHOOTER'; $heading.Dock = 'Fill'
    $heading.Font = New-Object Drawing.Font('Georgia', 23)
    $heading.ForeColor = $accent
    [void]$layout.Controls.Add($heading, 0, 0)
    $intro = New-Object Windows.Forms.Label
    $intro.Text = 'Check installation files and Windows prerequisites for ' + $script:TargetRelease + ".`r`nRead only. No repairs, uploads, profile data, browsing data, or raw logs."
    $intro.Dock = 'Fill'; $intro.ForeColor = $muted
    [void]$layout.Controls.Add($intro, 0, 1)
    $folder = New-Object Windows.Forms.TextBox
    $folder.ReadOnly = $true; $folder.Dock = 'Fill'; $folder.BackColor = $panelColor; $folder.ForeColor = $foreground
    $folder.Text = $script:SelectedDirectory; $folder.AccessibleName = 'Selected Corion application folder'
    [void]$layout.Controls.Add($folder, 0, 2)
    $buttons = New-Object Windows.Forms.FlowLayoutPanel
    $buttons.Dock = 'Fill'; $buttons.WrapContents = $false
    $check = New-Object Windows.Forms.Button
    $choose = New-Object Windows.Forms.Button
    $save = New-Object Windows.Forms.Button
    $check.Text = 'Check installation'; $choose.Text = 'Choose Corion folder'; $save.Text = 'Save report'
    foreach ($button in @($check, $choose, $save)) {
        $button.AutoSize = $true; $button.Height = 35; $button.FlatStyle = 'Flat'
        $button.Padding = New-Object Windows.Forms.Padding(10, 3, 10, 3)
        $button.Margin = New-Object Windows.Forms.Padding(0, 0, 12, 0)
        $button.BackColor = $panelColor; $button.ForeColor = $foreground
        [void]$buttons.Controls.Add($button)
    }
    $check.BackColor = $accent; $check.ForeColor = $background
    $save.Enabled = $false
    [void]$layout.Controls.Add($buttons, 0, 3)
    $status = New-Object Windows.Forms.Label
    $status.Text = 'Choose the application folder, then run the check.'; $status.Dock = 'Fill'; $status.ForeColor = $muted
    [void]$layout.Controls.Add($status, 0, 4)
    $tabs = New-Object Windows.Forms.TabControl
    $tabs.Dock = 'Fill'
    $resultsPage = New-Object Windows.Forms.TabPage('Results')
    $reportPage = New-Object Windows.Forms.TabPage('Report preview (JSON)')
    $results = New-Object Windows.Forms.TextBox
    $preview = New-Object Windows.Forms.TextBox
    foreach ($box in @($results, $preview)) {
        $box.Multiline = $true; $box.ReadOnly = $true; $box.Dock = 'Fill'
        $box.ScrollBars = 'Both'; $box.BackColor = $panelColor; $box.ForeColor = $foreground
        $box.BorderStyle = 'None'; $box.Font = New-Object Drawing.Font('Consolas', 10)
    }
    $results.Text = 'Results appear here. Nothing is saved until you choose Save report.'
    $preview.WordWrap = $false
    $resultsPage.Controls.Add($results); $reportPage.Controls.Add($preview)
    [void]$tabs.TabPages.Add($resultsPage); [void]$tabs.TabPages.Add($reportPage)
    [void]$layout.Controls.Add($tabs, 0, 5)
    $privacy = New-Object Windows.Forms.Label
    $privacy.Dock = 'Fill'; $privacy.ForeColor = $muted
    $privacy.Text = 'Review the JSON tab before sharing. Reports contain file names and numeric versions, never full paths or account names. Reports stay on your computer; nothing is uploaded.'
    $privacy.Padding = New-Object Windows.Forms.Padding(0, 10, 0, 0)
    [void]$layout.Controls.Add($privacy, 0, 6)
    $choose.Add_Click({
        $dialog = New-Object Windows.Forms.FolderBrowserDialog
        $dialog.Description = 'Choose the local folder containing Corion.exe. Profile folders are not needed.'
        $dialog.ShowNewFolderButton = $false
        try {
            if ($dialog.ShowDialog($form) -eq [Windows.Forms.DialogResult]::OK) {
                try {
                    $script:SelectedDirectory = ConvertTo-LocalPath $dialog.SelectedPath
                    $script:SelectedLocation = 'selected'; $folder.Text = $script:SelectedDirectory
                    $script:CurrentReport = $null; $save.Enabled = $false; $preview.Text = ''
                    $results.Text = 'Folder selected. Choose Check installation.'; $status.Text = 'Ready to check.'
                }
                catch { $status.Text = 'Choose a local application folder without a network location.' }
            }
        }
        finally { $dialog.Dispose() }
    })
    $check.Add_Click({
        $check.Enabled = $false; $choose.Enabled = $false; $save.Enabled = $false; $form.UseWaitCursor = $true
        $status.Text = 'Checking installation and prerequisites...'; $status.Refresh()
        try {
            $script:CurrentReport = New-CorionReport $script:SelectedDirectory $script:SelectedLocation
            $results.Text = Get-ReadableResults $script:CurrentReport
            $preview.Text = $script:CurrentReport | ConvertTo-Json -Depth 8
            $status.Text = if ($script:CurrentReport.summary.status -eq 'checks-passed') { 'Checks finished. Review the results and JSON before saving.' } else { 'Checks finished. Some results need attention; details are below.' }
            $save.Enabled = $true
        }
        catch { $script:CurrentReport = $null; $preview.Text = ''; $status.Text = 'The check could not finish. Choose a local application folder and try again.' }
        finally { $check.Enabled = $true; $choose.Enabled = $true; $form.UseWaitCursor = $false }
    })
    $save.Add_Click({
        if ($null -eq $script:CurrentReport) { return }
        $dialog = New-Object Windows.Forms.SaveFileDialog
        $dialog.Filter = 'JSON report (*.json)|*.json'; $dialog.DefaultExt = 'json'; $dialog.AddExtension = $true
        $dialog.FileName = 'Corion-report-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss') + '.json'
        $dialog.Title = 'Save a reviewed Corion report'; $dialog.OverwritePrompt = $true
        try {
            if ($dialog.ShowDialog($form) -eq [Windows.Forms.DialogResult]::OK) {
                try { Save-CorionReport $script:CurrentReport $dialog.FileName $script:SelectedDirectory; $status.Text = 'Report saved locally. Nothing was uploaded.' }
                catch { [void][Windows.Forms.MessageBox]::Show($form, $_.Exception.Message, 'Report was not saved', 'OK', 'Information') }
            }
        }
        finally { $dialog.Dispose() }
    })
    $form.AcceptButton = $check
    try { [void]$form.ShowDialog() }
    finally { $form.Dispose() }
}

try {
    $location = 'selected'
    if ([string]::IsNullOrWhiteSpace($InstallDirectory)) {
        $InstallDirectory = Join-Path (Get-LocalAppDataPath) 'Programs\Corion'
        $location = 'default'
    }
    $directory = ConvertTo-LocalPath $InstallDirectory
    if ($NoGui) {
        if ([string]::IsNullOrWhiteSpace($OutputPath)) { throw 'Specify a new local JSON filename with -OutputPath.' }
        $report = New-CorionReport $directory $location
        Save-CorionReport $report $OutputPath $directory
        Write-Output ('Corion check finished: ' + $report.summary.status + '. Report saved locally; nothing uploaded.')
    }
    else {
        if (-not [string]::IsNullOrWhiteSpace($OutputPath)) { throw '-OutputPath is used with -NoGui only.' }
        Show-CorionWindow $directory $location
    }
}
catch {
    # Never echo exception text, supplied paths, or operating-system error details.
    if ($NoGui) { Write-Output 'Corion check could not finish or save. Use a local application folder and a new .json filename outside Corion folders. No report was uploaded.' }
    else {
        Add-Type -AssemblyName System.Windows.Forms
        [void][Windows.Forms.MessageBox]::Show('Corion Troubleshooter could not start. Extract all tool files to a local folder and launch Start-Corion-Troubleshooter.cmd. Windows PowerShell 5.1 with desktop components is required.', 'Corion Troubleshooter', 'OK', 'Information')
    }
    exit 1
}
