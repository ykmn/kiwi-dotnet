param([Parameter(Mandatory = $true)][string]$ClientDirectory)
$ErrorActionPreference = 'Stop'
$client = (Resolve-Path -LiteralPath $ClientDirectory).Path
$root = Join-Path $env:TEMP ('kiwi-tray-retry-' + [guid]::NewGuid().ToString('N'))
$oldData = $env:KIWI_DATA_DIR
$tray = $null
New-Item -ItemType Directory -Path $root | Out-Null
try {
    $env:KIWI_DATA_DIR = $root
    $tray = Start-Process -FilePath (Join-Path $client 'Kiwi.Tray.exe') -ArgumentList @('127.0.0.1', '1') -PassThru
    $log = Join-Path $root ('log\' + (Get-Date -Format 'yyyy-MM-dd') + '.log')
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        Start-Sleep -Milliseconds 250
        if ($tray.HasExited) { throw 'Tray exited while server was unavailable' }
        $text = if (Test-Path -LiteralPath $log) { Get-Content -Raw -LiteralPath $log } else { '' }
    } while (([regex]::Matches($text, 'Ошибка подключения:')).Count -lt 2 -and [DateTime]::UtcNow -lt $deadline)
    if (([regex]::Matches($text, 'Ошибка подключения:')).Count -lt 2) { throw 'Tray did not retry startup' }
    $signal = [Threading.EventWaitHandle]::OpenExisting(('Global\KiwiTrayStop-' + $tray.SessionId))
    try { [void]$signal.Set() } finally { $signal.Dispose() }
    if (!$tray.WaitForExit(10000)) { throw 'Offline tray did not stop on remote signal' }
    Write-Output 'PASS: offline tray retries and stops on remote signal'
} finally {
    $env:KIWI_DATA_DIR = $oldData
    if ($tray -and !$tray.HasExited) { $tray.Kill(); $tray.WaitForExit() }
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
}
