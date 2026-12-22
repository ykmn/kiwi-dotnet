param([Parameter(Mandatory = $true)][string]$ClientDirectory)
$ErrorActionPreference = 'Stop'
$client = Join-Path (Resolve-Path -LiteralPath $ClientDirectory).Path 'Kiwi.Client.exe'
$tray = Join-Path (Resolve-Path -LiteralPath $ClientDirectory).Path 'Kiwi.Tray.exe'
$testDir = Join-Path $env:TEMP ('kiwi-log-test-' + [Guid]::NewGuid().ToString('N'))
$oldData = $env:KIWI_DATA_DIR
try {
    New-Item -ItemType Directory -Path $testDir | Out-Null
    $env:KIWI_DATA_DIR = $testDir
    $trayProcess = Start-Process -FilePath $tray -ArgumentList 'invalid' -PassThru -Wait
    if ($trayProcess.ExitCode -ne 2) { throw 'Tray did not reject invalid arguments' }
    & $client agent 127.0.0.1 45678 synthetic 2>$null
    if ($LASTEXITCODE -eq 0) { throw 'Client accepted missing settings' }
    $logPath = Join-Path $testDir ('log\' + (Get-Date -Format 'yyyy-MM-dd') + '.log')
    if (!(Test-Path -LiteralPath $logPath)) { throw 'Daily log was not created' }
    $log = [IO.File]::ReadAllText($logPath)
    if (!$log.Contains('Неверные параметры сервера') -or !$log.Contains('No valid cached settings') -or !$log.Contains('Kiwi.Tray') -or !$log.Contains('Kiwi.Client')) {
        throw ('Tray or client error missing from daily log: ' + $log)
    }
    Write-Output 'PASS: tray and agent errors are written to the same daily log'
} finally {
    $env:KIWI_DATA_DIR = $oldData
    if (Test-Path -LiteralPath $testDir) { Remove-Item -LiteralPath $testDir -Recurse -Force }
}
