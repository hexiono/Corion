#Requires -Version 7.2
# Superseded for unsigned installers by tools/update-signing/corion-update.mjs (Node, no PowerShell 7 needed).
# Offline preparation only. Does not upload, build an installer, or create signing keys.
[CmdletBinding()]
param(
 [Parameter(Mandatory=$true)][string]$Installer,
 [Parameter(Mandatory=$true)][uri]$InstallerUrl,
 [Parameter(Mandatory=$true)][ValidateSet('stable','preview')][string]$Channel,
 [Parameter(Mandatory=$true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
 [Parameter(Mandatory=$true)][string]$ManifestPrivateKeyPemPath,
 [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$PublisherSha256,
 [Parameter(Mandatory=$true)][string]$OutputPath
)
$ErrorActionPreference='Stop'
if($InstallerUrl.Scheme -ne 'https' -or $InstallerUrl.UserInfo -or $InstallerUrl.Fragment -or $InstallerUrl.IsLoopback) { throw 'Use a public HTTPS installer URL on the configured manifest origin.' }
$signature=Get-AuthenticodeSignature -LiteralPath $Installer
if($signature.Status -ne 'Valid' -or -not $signature.SignerCertificate) { throw 'The installer must have a valid Windows publisher signature.' }
$actualPin=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($signature.SignerCertificate.RawData))
if($actualPin -ine $PublisherSha256) { throw 'Installer publisher does not match the release configuration.' }
if([Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path -LiteralPath $Installer)).ProductVersion -ne $Version) { throw 'Installer version does not match.' }
$payload=[ordered]@{Schema=1; Channel=$Channel; Version=$Version; ExpiresUtc=[DateTimeOffset]::UtcNow.AddDays(7).ToString('o'); Url=$InstallerUrl.AbsoluteUri; ByteLength=(Get-Item -LiteralPath $Installer).Length; Sha256=(Get-FileHash -LiteralPath $Installer -Algorithm SHA256).Hash.ToLowerInvariant()}
$bytes=[Text.Encoding]::UTF8.GetBytes(($payload | ConvertTo-Json -Compress))
Add-Type -TypeDefinition @"
using System;
using System.Security.Cryptography;
public static class CorionManifestSigning {
 public static byte[] Sign(string pem, byte[] payload) {
  using (var rsa=RSA.Create()) {
   rsa.ImportFromPem(pem);
   if(rsa.KeySize<3072) throw new CryptographicException("Manifest key must be at least 3072 bits.");
   return rsa.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pss);
  }
 }
}
"@
$rsa=[Security.Cryptography.RSA]::Create()
try {
 $signed=[CorionManifestSigning]::Sign([IO.File]::ReadAllText((Resolve-Path -LiteralPath $ManifestPrivateKeyPemPath)),$bytes)
 $envelope=@{Payload=[Convert]::ToBase64String($bytes); Signature=[Convert]::ToBase64String($signed)} | ConvertTo-Json -Compress
 [IO.File]::WriteAllText($OutputPath,$envelope,[Text.UTF8Encoding]::new($false))
} finally { $rsa.Dispose() }
Write-Output ('Wrote signed '+$Channel+' manifest: '+$OutputPath)

