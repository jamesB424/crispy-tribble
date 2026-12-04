<#
.SYNOPSIS
  Makes this PC trust exes signed with your EventTriage certificate. Run as administrator.

.DESCRIPTION
  Imports the public .cer into the local machine's Trusted Root Certification Authorities and
  Trusted Publishers stores. Only the .cer is needed; never copy the .pfx to other PCs.
  To undo, run with -Remove.

.EXAMPLE
  .\Trust-SigningCert.ps1 -CerPath \\nas\share\EventTriage-signing.cer
  .\Trust-SigningCert.ps1 -CerPath .\EventTriage-signing.cer -Remove
#>
[CmdletBinding()]
param(
    [string]$CerPath = (Join-Path (Join-Path $HOME 'EventTriage-signing') 'EventTriage-signing.cer'),
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'Run this from an administrator PowerShell window (right-click > Run as administrator).' }
if (-not (Test-Path $CerPath)) { throw "Can't find $CerPath. Pass -CerPath with the .cer file from New-SigningCert.ps1." }

$cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new((Resolve-Path $CerPath).Path)
foreach ($store in 'Root', 'TrustedPublisher') {
    $path = "Cert:\LocalMachine\$store\$($cert.Thumbprint)"
    if ($Remove) {
        if (Test-Path $path) { Remove-Item $path; Write-Host "Removed from LocalMachine\$store" }
    } elseif (Test-Path $path) {
        Write-Host "Already in LocalMachine\$store"
    } else {
        Import-Certificate -FilePath $CerPath -CertStoreLocation "Cert:\LocalMachine\$store" | Out-Null
        Write-Host "Added to LocalMachine\$store"
    }
}
Write-Host "$($cert.Subject) ($($cert.Thumbprint)) is $(if ($Remove) { 'no longer' } else { 'now' }) trusted on this PC."
