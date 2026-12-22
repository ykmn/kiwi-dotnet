$ErrorActionPreference = 'Stop'
$path = Join-Path $env:TEMP ('kiwi-version-' + [guid]::NewGuid().ToString('N') + '.txt')
$script = Join-Path $PSScriptRoot '..\scripts\advance-version.ps1'
try {
    [IO.File]::WriteAllText($path, '1.00.001')
    & $script -VersionFile $path -CommittedVersion '1.00.001' | Out-Null
    if ([IO.File]::ReadAllText($path).Trim() -ne '1.00.002') { throw 'Debug version did not advance' }
    & $script -VersionFile $path -CommittedVersion '1.00.001' -WarningAction SilentlyContinue | Out-Null
    if ([IO.File]::ReadAllText($path).Trim() -ne '1.00.002') { throw 'Uncommitted version was overwritten' }
    [IO.File]::WriteAllText($path, '1.99.999')
    & $script -VersionFile $path -CommittedVersion '1.99.999' | Out-Null
    if ([IO.File]::ReadAllText($path).Trim() -ne '2.00.000') { throw 'Version rollover failed' }
    Write-Output 'PASS: version increment, rollover and preservation of local edits'
} finally { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } }
