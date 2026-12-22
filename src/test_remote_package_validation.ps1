$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-package-check-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $root 'tools') | Out-Null
try {
    Set-Content -LiteralPath (Join-Path $root 'Kiwi.Client.exe') -Value 'client'
    Set-Content -LiteralPath (Join-Path $root 'tools\ffmpeg.exe') -Value 'ffmpeg'
    $files = @('Kiwi.Client.exe', 'tools\ffmpeg.exe')
    $lines = foreach ($relative in $files) { '# KIWI-SHA256 ' + (Get-FileHash -LiteralPath (Join-Path $root $relative) -Algorithm SHA256).Hash + ' ' + $relative }
    Set-Content -LiteralPath (Join-Path $root 'kiwi-package.ps1') -Value $lines
    $thumb = 'A' * 40
    function Get-AuthenticodeSignature { param($LiteralPath) [pscustomobject]@{ Status = 'Valid'; SignerCertificate = [pscustomobject]@{ Thumbprint = ('A' * 40) } } }
    function New-PSSession { param($ComputerName, $ErrorAction, $Credential) throw 'SESSION_REACHED' }
    $installer = Join-Path $PSScriptRoot 'install-remote.ps1'
    $arguments = @{ ComputerName = 'TEST-PC'; ServerHost = 'server'; ServerPort = 12345; ClientDirectory = $root; SignerThumbprint = $thumb }
    try { & $installer @arguments; throw 'Installer unexpectedly succeeded' }
    catch { if ($_.Exception.Message -notmatch 'SESSION_REACHED') { throw } }
    Set-Content -LiteralPath (Join-Path $root 'Kiwi.Client.exe') -Value 'modified'
    try { & $installer @arguments; throw 'Tampered file was accepted' }
    catch { if ($_.Exception.Message -notmatch 'Invalid package file') { throw } }
    $arguments.SignerThumbprint = 'B' * 40
    try { & $installer @arguments; throw 'Wrong signer was accepted' }
    catch { if ($_.Exception.Message -notmatch 'signature is invalid or signer does not match') { throw } }
    Write-Output 'PASS: signed manifest checks block tampered files and wrong signer before remote connection (signature API mocked)'
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
