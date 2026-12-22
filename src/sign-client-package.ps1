param(
    [Parameter(Mandatory = $true)][string]$ClientDirectory,
    [Parameter(Mandatory = $true)][ValidatePattern('^[0-9A-Fa-f]{40,64}$')][string]$CertificateThumbprint
)
$ErrorActionPreference = 'Stop'
$client = (Resolve-Path -LiteralPath $ClientDirectory).Path
$manifest = Join-Path $client 'kiwi-package.ps1'
if (Test-Path -LiteralPath $manifest) { throw 'Manifest already exists; use a fresh package.' }
$certificate = Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My | Where-Object { $_.Thumbprint -eq $CertificateThumbprint -and $_.HasPrivateKey } | Select-Object -First 1
if (!$certificate) { throw 'Signing certificate with private key not found.' }
$lines = @('# Kiwi signed package manifest; do not execute.')
foreach ($relative in @('Kiwi.Client.exe', 'Kiwi.Tray.exe', 'tools\ffmpeg.exe')) {
    $item = Join-Path $client $relative
    if (!(Test-Path -LiteralPath $item -PathType Leaf)) { throw "Missing package file: $relative" }
    $hash = (Get-FileHash -LiteralPath $item -Algorithm SHA256).Hash
    $lines += "# KIWI-SHA256 $hash $relative"
}
[IO.File]::WriteAllLines($manifest, [string[]]$lines, [Text.Encoding]::ASCII)
$signature = Set-AuthenticodeSignature -FilePath $manifest -Certificate $certificate -HashAlgorithm SHA256
if ($signature.Status -ne 'Valid') { throw "Manifest signature is not valid: $($signature.Status). The incomplete manifest has been retained." }
Write-Output "Signed manifest: $manifest"
