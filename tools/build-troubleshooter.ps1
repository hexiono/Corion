#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$Version = '3.24.0',
    [string]$PayloadDirectory,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
$repositoryRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$source = Join-Path $repositoryRoot 'packaging\troubleshooter'
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $repositoryRoot 'dist\diagnostics' }
$output = [IO.Path]::GetFullPath($OutputDirectory).TrimEnd('\')
if ($Version -ne '3.24.0') { throw 'This troubleshooter targets Corion 3.24.0. Update and verify its release metadata before packaging another version.' }

function Assert-OrdinaryLocalDirectory([string]$Path) {
    if ($Path -notmatch '\A[A-Za-z]:\\' -or $Path.Substring(2).Contains(':')) { throw 'Build paths must be on a local drive.' }
    $drive = New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($Path))
    if ($drive.DriveType -notin @([IO.DriveType]::Fixed, [IO.DriveType]::Removable)) { throw 'Network build paths are not supported.' }
    $root = [IO.Path]::GetPathRoot($Path)
    $cursor = $root
    foreach ($part in @('') + $Path.Substring($root.Length).Split([char]'\', [StringSplitOptions]::RemoveEmptyEntries)) {
        if ($part) { $cursor = Join-Path $cursor $part }
        if (Test-Path -LiteralPath $cursor) {
            $item = Get-Item -LiteralPath $cursor -Force
            if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw 'Build directories must not contain links or files as ancestors.'
            }
        }
    }
}

Assert-OrdinaryLocalDirectory $source
Assert-OrdinaryLocalDirectory $output
$toolPath = Join-Path $source 'Corion-Troubleshooter.ps1'
$tokens = $null; $parseErrors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($toolPath, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count -ne 0) { throw 'Troubleshooter PowerShell syntax is invalid.' }
if (-not [string]::IsNullOrWhiteSpace($PayloadDirectory)) {
    $payload = [IO.Path]::GetFullPath($PayloadDirectory).TrimEnd('\')
    Assert-OrdinaryLocalDirectory $payload
    if (-not (Test-Path -LiteralPath $payload -PathType Container)) { throw 'Release payload folder is missing.' }
    # Read the constant allowlist from the script AST without executing the tool.
    $assignment = $ast.Find({ param($node)
        $node -is [Management.Automation.Language.AssignmentStatementAst] -and $node.Left.Extent.Text -ceq '$script:RequiredFiles'
    }, $true)
    if ($null -eq $assignment) { throw 'The fixed runtime file allowlist was not found.' }
    $expression = $assignment.Right.Expression
    if ($expression -isnot [Management.Automation.Language.ArrayExpressionAst] -or
        $expression.SubExpression.Statements.Count -ne 1) { throw 'Runtime allowlist must be one constant array.' }
    $pipeline = $expression.SubExpression.Statements[0]
    if ($pipeline -isnot [Management.Automation.Language.PipelineAst] -or
        $pipeline.PipelineElements.Count -ne 1) { throw 'Runtime allowlist must contain no commands.' }
    $literal = $pipeline.PipelineElements[0].Expression
    if ($literal -isnot [Management.Automation.Language.ArrayLiteralAst] -or
        @($literal.Elements | Where-Object { $_ -isnot [Management.Automation.Language.StringConstantExpressionAst] }).Count -ne 0) {
        throw 'Runtime allowlist must contain constant strings only.'
    }
    $required = @($literal.SafeGetValue())
    if ($required.Count -ne 60) { throw 'The fixed runtime file allowlist has changed. Review the package checks.' }
    foreach ($name in $required) {
        if ($name -isnot [string] -or $name -match '\A[\\/]|[\x00-\x1F:]|(?:\A|[\\/])\.\.(?:[\\/]|\z)') { throw 'Runtime allowlist contains an unsafe filename.' }
        $path = Join-Path $payload $name.Replace('/', '\')
        Assert-OrdinaryLocalDirectory (Split-Path -Parent $path)
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw ('Release payload is missing a required runtime file: ' + $name) }
        $file = Get-Item -LiteralPath $path -Force
        if ($file.Length -eq 0 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw ('Release payload has an empty or linked runtime file: ' + $name) }
    }
}

[void][IO.Directory]::CreateDirectory($output)
$stage = Join-Path $output ('.troubleshooter-stage-' + [guid]::NewGuid().ToString('N'))
$temporaryArchive = Join-Path $output ('.troubleshooter-' + [guid]::NewGuid().ToString('N') + '.zip')
$archivePath = Join-Path $output ('Corion-' + $Version + '-troubleshooter.zip')
$hashPath = $archivePath + '.sha256'
foreach ($target in @($archivePath, $hashPath)) {
    if (Test-Path -LiteralPath $target) {
        $item = Get-Item -LiteralPath $target -Force
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Package output must be an ordinary file.' }
    }
}
try {
    [void][IO.Directory]::CreateDirectory($stage)
    # Explicit allowlist: never copy browser payloads, logs, profiles, or backups.
    foreach ($name in @('Corion-Troubleshooter.ps1', 'Start-Corion-Troubleshooter.cmd', 'README.md')) {
        $path = Join-Path $source $name
        $item = Get-Item -LiteralPath $path -Force
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Troubleshooter source must be an ordinary file.' }
        Copy-Item -LiteralPath $path -Destination (Join-Path $stage $name)
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $temporaryArchive, [IO.Compression.CompressionLevel]::Optimal, $false)
    Move-Item -LiteralPath $temporaryArchive -Destination $archivePath -Force
    $sha256 = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash
    [IO.File]::WriteAllText($hashPath, ($sha256 + '  ' + [IO.Path]::GetFileName($archivePath) + "`r`n"), (New-Object Text.UTF8Encoding $false))
    [pscustomobject]@{ ArchivePath = $archivePath; Sha256Path = $hashPath; Sha256 = $sha256; Bytes = (Get-Item -LiteralPath $archivePath).Length }
}
finally {
    # Verify the absolute cleanup target is our unique child of the output folder.
    $resolvedStage = [IO.Path]::GetFullPath($stage)
    if (-not $resolvedStage.StartsWith($output + '\.troubleshooter-stage-', [StringComparison]::OrdinalIgnoreCase)) { throw 'Refusing unsafe staging cleanup.' }
    if (Test-Path -LiteralPath $resolvedStage) {
        Assert-OrdinaryLocalDirectory $resolvedStage
        $linked = @(Get-ChildItem -LiteralPath $resolvedStage -Force -Recurse | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 })
        if ($linked.Count -ne 0) { throw 'Refusing to clean linked staging content.' }
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
    if (Test-Path -LiteralPath $temporaryArchive) { Remove-Item -LiteralPath $temporaryArchive -Force }
}
