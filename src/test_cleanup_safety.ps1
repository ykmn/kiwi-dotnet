$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-cleanup-check-' + [guid]::NewGuid().ToString('N'))
$store = Join-Path $root 'store'
$external = Join-Path $root 'external'
$old = Join-Path $store 'PC1\2000-01-01'
$fresh = Join-Path $store 'PC1\2000-01-02'
$linked = Join-Path $store 'PC1\2000-01-03'
New-Item -ItemType Directory -Path $old, $fresh, $linked, $external | Out-Null
try {
    Set-Content -LiteralPath (Join-Path $old 'old.mkv') -Value 'old'
    Set-Content -LiteralPath (Join-Path $fresh 'active.part') -Value 'active'
    Set-Content -LiteralPath (Join-Path $external 'keep.txt') -Value 'keep'
    New-Item -ItemType Junction -Path (Join-Path $linked 'outside') -Target $external | Out-Null
    $dll = Join-Path $PSScriptRoot 'server\bin\Debug\net10.0\Kiwi.Server.dll'
    & dotnet $dll cleanup 2 $store
    if ($LASTEXITCODE -ne 0) { throw 'Cleanup failed' }
    if (Test-Path -LiteralPath $old) { throw 'Old directory was not removed' }
    if (!(Test-Path -LiteralPath (Join-Path $fresh 'active.part'))) { throw 'Fresh transfer was deleted' }
    if (!(Test-Path -LiteralPath (Join-Path $external 'keep.txt'))) { throw 'Link target was modified' }
    if (!(Test-Path -LiteralPath $linked)) { throw 'Directory containing a link was removed' }
    $lock = [IO.File]::Open((Join-Path $store '.kiwi-storage.lock'), 'Open', 'Read', 'Read')
    try {
        & dotnet $dll cleanup 2 $store 2>$null
        if ($LASTEXITCODE -eq 0) { throw 'Cleanup ignored an active storage lock' }
    } finally { $lock.Dispose() }
    Write-Output 'PASS: cleanup preserves links, active files and locked storage'
} finally {
    if (Test-Path -LiteralPath (Join-Path $linked 'outside')) { Remove-Item -LiteralPath (Join-Path $linked 'outside') -Force }
    Remove-Item -LiteralPath $root -Recurse -Force
}
