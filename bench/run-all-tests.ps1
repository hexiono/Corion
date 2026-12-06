# Runs every test project under tests\ and prints pass/fail per project, with the tail of failing output.
param([string]$Root = "$PSScriptRoot\..")
$env:DOTNET_ROOT = "$env:LOCALAPPDATA\CorionDev\dotnet"; $env:PATH = "$env:DOTNET_ROOT;$env:PATH"; $env:DOTNET_MULTILEVEL_LOOKUP = '0'
$results = foreach ($proj in Get-ChildItem "$Root\tests" -Directory) {
    $csproj = Get-ChildItem $proj.FullName -Filter *.csproj | Select-Object -First 1
    if (-not $csproj) { continue }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $isTest = Select-String -Path $csproj.FullName -Pattern 'Microsoft.NET.Test.Sdk|xunit|MSTest|NUnit' -Quiet
    $out = if ($isTest) { dotnet test $csproj.FullName -c Release --nologo 2>&1 } else { dotnet run --project $csproj.FullName -c Release 2>&1 }
    $code = $LASTEXITCODE
    [pscustomobject]@{ Project = $proj.Name; Result = $(if ($code -eq 0) { 'pass' } else { "FAIL ($code)" }); Seconds = [int]$sw.Elapsed.TotalSeconds
        Tail = $(if ($code -ne 0) { ($out | Select-Object -Last 6) -join ' | ' } else { '' }) }
}
$results | Format-Table Project, Result, Seconds -AutoSize | Out-String -Width 200
$results | Where-Object Result -ne 'pass' | ForEach-Object { "--- $($_.Project): $($_.Tail)" }
