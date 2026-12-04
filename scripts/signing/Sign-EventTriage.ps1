<#
.SYNOPSIS
  Signs EventTriage.exe and EventTriageCli.exe with your certificate, with a timestamp.

.DESCRIPTION
  Uses the .pfx from New-SigningCert.ps1. The timestamp keeps the signature valid after the
  certificate expires. Pass the exes to sign, or a folder to sign every EventTriage*.exe in it.

.EXAMPLE
  .\Sign-EventTriage.ps1 -Path C:\Tools\EventTriage
  .\Sign-EventTriage.ps1 -Path .\EventTriage.exe, .\EventTriageCli.exe -PfxPath D:\Keys\EventTriage-signing.pfx
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$Path,
    [string]$PfxPath = (Join-Path (Join-Path $HOME 'EventTriage-signing') 'EventTriage-signing.pfx'),
    [SecureString]$Password,
    [string]$TimestampServer = 'http://timestamp.digicert.com'
)
$ErrorActionPreference = 'Stop'

if (-not (Test-Path $PfxPath)) { throw "Can't find $PfxPath. Run New-SigningCert.ps1 first, or pass -PfxPath." }
if (-not $Password) { $Password = Read-Host "Password for $(Split-Path $PfxPath -Leaf)" -AsSecureString }
$cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path $PfxPath).Path, $Password)
if (-not $cert.HasPrivateKey) { throw "$PfxPath has no private key. Use the .pfx, not the .cer." }

$files = foreach ($p in $Path) {
    if (Test-Path $p -PathType Container) { Get-ChildItem $p -Filter 'EventTriage*.exe' -File } else { Get-Item $p }
}
if (-not $files) { throw 'No exes found to sign.' }

$failed = 0
foreach ($f in $files) {
    $sig = Set-AuthenticodeSignature -FilePath $f.FullName -Certificate $cert -HashAlgorithm SHA256 -TimestampServer $TimestampServer
    $timestamped = [bool]$sig.TimeStamperCertificate
    # On a PC that doesn't trust the certificate yet the status is UnknownError; the signature is still applied.
    $ok = $sig.SignerCertificate.Thumbprint -eq $cert.Thumbprint
    Write-Host ("{0}: {1}{2}" -f $f.Name, $sig.Status, $(if ($timestamped) { ', timestamped' } else { ', NOT timestamped' }))
    if (-not $ok) { $failed++ }
}
if ($failed) { throw "$failed file(s) were not signed." }
