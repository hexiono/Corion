param([string]$Version = '156.0.150')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$stage = Join-Path $repo "obj/speed-engine/full-$Version"
New-Item -ItemType Directory -Force $stage | Out-Null
$appStage = Join-Path $stage 'app'
New-Item -ItemType Directory -Force $appStage | Out-Null
[xml]$project = Get-Content (Join-Path $repo 'Corion.csproj')
foreach ($target in @($project.Project.Target)) { $project.Project.RemoveChild($target) | Out-Null }
foreach ($item in $project.SelectNodes('//*[@Include]')) {
    if ($item.Name -in @('Compile','Content','Resource','ApplicationDefinition','Page','EmbeddedResource')) {
        $parts = $item.Include.Split(';') | ForEach-Object { if ($_ -notmatch '^\$\(') { Join-Path $repo $_ } else { $_ } }
        $item.SetAttribute('Include', ($parts -join ';'))
    }
    if ($item.Name -eq 'PackageReference' -and $item.Include -eq 'CefSharp.Wpf.HwndHost') { $item.SetAttribute('Version',$Version) }
}
foreach ($name in 'ApplicationIcon','ApplicationManifest') { $node = $project.SelectSingleNode("//PropertyGroup/$name"); $node.InnerText = Join-Path $repo $node.InnerText }
$project.Save((Join-Path $appStage 'Corion.csproj'))
[xml]$fixture = Get-Content (Join-Path $repo 'tests/Corion.NativeShell.Tests/Corion.NativeShell.Tests.csproj')
$compileDefaults = $fixture.CreateElement('EnableDefaultCompileItems'); $compileDefaults.InnerText='false'; $fixture.Project.PropertyGroup.AppendChild($compileDefaults) | Out-Null
$compile = $fixture.CreateElement('Compile'); $compile.SetAttribute('Include',(Join-Path $repo 'tests/Corion.NativeShell.Tests/*.cs')); $compile.SetAttribute('Exclude',(Join-Path $repo 'tests/Corion.NativeShell.Tests/Program.cs')); $fixture.Project.ItemGroup.AppendChild($compile) | Out-Null
$mainSource = Get-Content -Raw (Join-Path $repo 'tests/Corion.NativeShell.Tests/Program.cs')
$mainSource = $mainSource.Replace('if(Environment.GetEnvironmentVariable("CORION_SPEED_BENCHMARK")', 'if(Environment.GetEnvironmentVariable("CORION_NATIVE_RAPID_CLOSE") == "1") await EngineRapidCloseIntegration.Run(); else if(Environment.GetEnvironmentVariable("CORION_SPEED_BENCHMARK")')
Set-Content -LiteralPath (Join-Path $stage 'Program.cs') -Value $mainSource
foreach ($path in @((Join-Path $stage 'Program.cs'), (Join-Path $PSScriptRoot 'EngineRapidCloseIntegration.cs'))) {
    $item = $fixture.CreateElement('Compile'); $item.SetAttribute('Include',$path); $fixture.Project.ItemGroup.AppendChild($item) | Out-Null
}
foreach ($item in $fixture.SelectNodes('//*[@Include]')) {
    if ($item.Name -eq 'ProjectReference') { $item.SetAttribute('Include','app/Corion.csproj') }
    elseif ($item.Include.StartsWith('../../')) { $item.SetAttribute('Include',(Join-Path $repo $item.Include.Substring(6))) }
}
$fixture.Save((Join-Path $stage 'NativeFixture.csproj'))
Write-Output $stage
