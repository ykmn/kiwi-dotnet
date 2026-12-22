$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-retention-' + [guid]::NewGuid().ToString('N'))
$settings = Join-Path $root 'settings'
$store = Join-Path $root 'store'
$old = Join-Path $store 'TEST\2000-01-01'
$current = Join-Path $store ('TEST\' + [DateTime]::Today.ToString('yyyy-MM-dd'))
New-Item -ItemType Directory -Path $settings, $old, $current | Out-Null
Set-Content -LiteralPath (Join-Path $old 'old.mkv') -Value 'old'
Set-Content -LiteralPath (Join-Path $current 'current.mkv') -Value 'current'
$config = Join-Path $settings '.retention-days'
Set-Content -LiteralPath $config -Value 'invalid'
$probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$probe.Start(); $port = $probe.LocalEndpoint.Port; $probe.Stop()
$dll = Join-Path $PSScriptRoot 'server\bin\Debug\net10.0\Kiwi.Server.dll'
$server = $null
try {
    $server = Start-Process dotnet -ArgumentList @($dll, '127.0.0.1', $port, $settings, $store) -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $root 'out.log') -RedirectStandardError (Join-Path $root 'err.log')
    $status = Join-Path $settings '.cleanup-status'
    for ($i = 0; $i -lt 100 -and !(Test-Path -LiteralPath $status); $i++) { Start-Sleep -Milliseconds 100 }
    if (!(Test-Path -LiteralPath $status) -or !(Get-Content -Raw -LiteralPath $status).StartsWith('ERROR')) { throw 'Invalid policy was not reported' }
    if (!(Test-Path -LiteralPath $old)) { throw 'Invalid policy removed recordings' }
    Set-Content -LiteralPath $config -Value '2'
    for ($i = 0; $i -lt 250 -and (Test-Path -LiteralPath $old); $i++) { Start-Sleep -Milliseconds 100 }
    if (Test-Path -LiteralPath $old) { throw 'Enabled schedule did not remove the old directory' }
    if (!(Test-Path -LiteralPath (Join-Path $current 'current.mkv'))) { throw 'Current recording was removed' }
    for ($i = 0; $i -lt 30 -and !(Get-Content -Raw -LiteralPath $status).StartsWith('OK'); $i++) { Start-Sleep -Milliseconds 100 }
    if (!(Get-Content -Raw -LiteralPath $status).StartsWith('OK')) { throw 'Successful cleanup not reported' }
    Write-Output 'PASS: invalid policy is safe; enabled schedule removes only old recordings and reports status'
} finally {
    if ($server -and !$server.HasExited) { Stop-Process -Id $server.Id -Force; $server.WaitForExit() }
    Remove-Item -LiteralPath $root -Recurse -Force
}
