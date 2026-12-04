<#
.SYNOPSIS
  Creates a self-signed code signing certificate for EventTriage (home lab / your own PCs).

.DESCRIPTION
  Makes a code signing certificate in your user certificate store and exports two files:
    EventTriage-signing.cer  public part. Copy it to each PC that should trust your signed exes.
    EventTriage-signing.pfx  private key, protected by the password you type. Keep it secret.
  It also writes EventTriage-signing.pfx.base64.txt, the PFX as text, ready to paste into a GitHub
  secret if you want the release workflow to sign for you.

  Never commit the .pfx (or the .base64.txt) to git. The repository's .gitignore blocks them.

.EXAMPLE
  .\New-SigningCert.ps1
  .\New-SigningCert.ps1 -OutDir D:\Keys -Name "Jim's Home Lab" -Years 5
#>
[CmdletBinding()]
param(
    [string]$OutDir = (Join-Path $HOME 'EventTriage-signing'),
    [string]$Name = 'EventTriage Home Lab',
    [ValidateRange(1, 20)][int]$Years = 5,
    [SecureString]$Password
)
$ErrorActionPreference = 'Stop'

if (-not $Password) {
    $Password = Read-Host 'Choose a password for the .pfx (you will need it to sign)' -AsSecureString
    $again = Read-Host 'Type it again' -AsSecureString
    $plain = { param($s) [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)) }
    if ((& $plain $Password) -ne (& $plain $again)) { throw 'The passwords did not match.' }
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=$Name" `
    -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy Exportable `
    -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears($Years)

$cer = Join-Path $OutDir 'EventTriage-signing.cer'
$pfx = Join-Path $OutDir 'EventTriage-signing.pfx'
Export-Certificate -Cert $cert -FilePath $cer | Out-Null
Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $Password | Out-Null
[Convert]::ToBase64String([IO.File]::ReadAllBytes($pfx)) | Set-Content (Join-Path $OutDir 'EventTriage-signing.pfx.base64.txt') -NoNewline

Write-Host ''
Write-Host "Created '$Name' (thumbprint $($cert.Thumbprint)), valid until $($cert.NotAfter.ToString('yyyy-MM-dd'))."
Write-Host "  Public certificate: $cer"
Write-Host "  Private key (keep secret): $pfx"
Write-Host ''
Write-Host 'Next: run Trust-SigningCert.ps1 (as administrator) on each PC, then Sign-EventTriage.ps1 to sign the exes.'
