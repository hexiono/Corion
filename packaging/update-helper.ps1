#Requires -Version 5.1
[CmdletBinding()]
param(
 [Parameter(Mandatory=$true)][string]$Installer,
 [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$Sha256,
 [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$PublisherSha256,
 [Parameter(Mandatory=$true)][string]$InstallDirectory,
 [Parameter(Mandatory=$true)][int]$ParentId,
 [Parameter(Mandatory=$true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$ExpectedVersion,
 [ValidatePattern('^$|^--corion-profile=[0-9a-f]{32}$')][string]$ProfileArgument='',
 [switch]$VerifyOnly
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$updateRoot=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CorionUpdates'
$expectedInstall=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\Corion'
$target=[IO.Path]::GetFullPath($InstallDirectory).TrimEnd('\')
$payload=[IO.Path]::GetFullPath($Installer)
function Assert-NoLinks([string]$Path) {
 for($cursor=$Path; $cursor; $cursor=[IO.Path]::GetDirectoryName($cursor)) {
  if((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Linked update paths are forbidden.' }
 }
}
function Assert-Trusted {
 if($target -ine $expectedInstall -or -not (Test-Path -LiteralPath (Join-Path $target 'install-state.ini'))) { throw 'Unmanaged install location.' }
 if([IO.Path]::GetDirectoryName($payload) -ine $updateRoot -or [IO.Path]::GetExtension($payload) -ine '.exe') { throw 'Installer is outside the update staging directory.' }
 Assert-NoLinks $payload
 Assert-NoLinks $target
 if((Get-FileHash -LiteralPath $payload -Algorithm SHA256).Hash -ine $Sha256) { throw 'Installer hash mismatch.' }
 # 64 zeros = no Windows code-signing certificate yet (QA COR-025). Trust then rests on the
 # RSA-signed manifest Corion verified, whose SHA-256 was matched above.
 if($PublisherSha256 -ne ('0'*64)) {
  $signature=Get-AuthenticodeSignature -LiteralPath $payload
  if($signature.Status -ne 'Valid' -or -not $signature.SignerCertificate) { throw 'Windows rejected the installer signature.' }
  $hasher=[Security.Cryptography.SHA256]::Create()
  try { $pin=([BitConverter]::ToString($hasher.ComputeHash($signature.SignerCertificate.RawData))).Replace('-','') } finally { $hasher.Dispose() }
  if($pin -ine $PublisherSha256) { throw 'Installer publisher mismatch.' }
 }
 if([Diagnostics.FileVersionInfo]::GetVersionInfo($payload).ProductVersion -ne $ExpectedVersion) { throw 'Installer release version mismatch.' }
}
try {
 Assert-Trusted
 if($VerifyOnly) { exit 0 }
 # No process is killed. A normal close preserves Corion's session/recovery flow.
 $parentProcess=Get-Process -Id $ParentId -ErrorAction SilentlyContinue
 if($parentProcess) { if(-not $parentProcess.WaitForExit(1800000)) { throw 'Corion was not closed within 30 minutes. Retry from Updates.' } }
 # Keep the executable read-only through verification and launch to prevent replacement.
 $guard=[IO.File]::Open($payload,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
 try {
  Assert-Trusted
  $setup=Start-Process -FilePath $payload -ArgumentList @('/S',('/D='+$target)) -WindowStyle Hidden -PassThru -Wait
  if($setup.ExitCode -ne 0) { throw ('Installer returned '+$setup.ExitCode+'. Existing installer transaction recovery/logs apply.') }
 } finally { $guard.Dispose() }
 $browser=Join-Path $target 'Corion.exe'
 if([Diagnostics.FileVersionInfo]::GetVersionInfo($browser).ProductVersion.Split('+')[0] -ne $ExpectedVersion) { throw 'Installed browser version did not match. Inspect installer recovery logs.' }
 [IO.File]::WriteAllText((Join-Path $updateRoot 'last-result.txt'),'Update completed: '+$ExpectedVersion)
 if($ProfileArgument) { Start-Process -FilePath $browser -ArgumentList $ProfileArgument -WindowStyle Hidden | Out-Null } else { Start-Process -FilePath $browser -WindowStyle Hidden | Out-Null }
 Remove-Item -LiteralPath $payload -Force
 exit 0
} catch {
 if(-not $VerifyOnly) {
  [IO.Directory]::CreateDirectory($updateRoot) | Out-Null
  [IO.File]::WriteAllText((Join-Path $updateRoot 'last-result.txt'),('Update did not complete: '+$_.Exception.Message+'. Reopen Corion and retry; see CorionSetup logs and recovery records.'))
 }
 exit 1
}
