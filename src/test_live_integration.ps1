$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-live-check-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $root 'client'
$store = Join-Path $root 'store'
$tools = Join-Path $app 'tools'
New-Item -ItemType Directory -Path $tools, (Join-Path $root 'settings') | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = @('client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'client\ClientLog.cs', 'client\NetworkRetry.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
& $compiler /nologo /target:exe /platform:x64 ("/out:" + (Join-Path $app 'Kiwi.Client.exe')) $sources
if ($LASTEXITCODE -ne 0) { throw 'Client compilation failed' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'client\tools\ffmpeg.exe') -Destination $tools
Set-Content -LiteralPath (Join-Path $app 'settings.txt') -Value 'KIWI/1 SETTINGS 00000000-0000-0000-0000-000000000001 1 200000 30 1'
$probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$probe.Start(); $port = $probe.LocalEndpoint.Port; $probe.Stop()
$dll = Join-Path $PSScriptRoot 'server\bin\Debug\net10.0\Kiwi.Server.dll'
$server = Start-Process dotnet -ArgumentList @($dll, '127.0.0.1', $port, (Join-Path $root 'settings'), $store) -WindowStyle Hidden -PassThru
$client = $null
try {
    $connected = $false
    for ($i = 0; $i -lt 100 -and !$connected; $i++) {
        try { $c = [Net.Sockets.TcpClient]::new('127.0.0.1', $port); $c.Close(); $connected = $true }
        catch { Start-Sleep -Milliseconds 100 }
    }
    if (!$connected) { throw 'Server did not start' }
    $client = Start-Process (Join-Path $app 'Kiwi.Client.exe') -ArgumentList @('record-synthetic-live', '16', '127.0.0.1', $port) -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $root 'out.txt') -RedirectStandardError (Join-Path $root 'err.txt')
    $seen = $false
    for ($i = 0; $i -lt 120 -and !$seen; $i++) {
        Start-Sleep -Milliseconds 100
        if (Test-Path -LiteralPath $store) {
            $seen = @(Get-ChildItem -LiteralPath $store -Filter '*.live.part' -Recurse | Where-Object Length -gt 0).Count -gt 0
        }
        if ($client.HasExited) { break }
    }
    if (!$seen -or $client.HasExited) { throw 'No live data arrived while recording was running' }
    Stop-Process -Id $server.Id -Force
    $server.WaitForExit()
    Start-Sleep -Seconds 2
    $server = Start-Process dotnet -ArgumentList @($dll, '127.0.0.1', $port, (Join-Path $root 'settings'), $store) -WindowStyle Hidden -PassThru
    if (!$client.WaitForExit(45000)) { throw 'Client did not finish' }
    if ($client.ExitCode -ne 0) { throw ('Client failed: ' + (Get-Content -Raw (Join-Path $root 'err.txt'))) }
    if (@(Get-ChildItem -LiteralPath $store -Filter '*.mkv' -Recurse).Count -eq 0) { throw 'No completed recording was delivered' }
    if (@(Get-ChildItem -LiteralPath $store -Filter '*.live.part' -Recurse).Count -ne 0) { throw 'Live partial was not removed' }
    foreach ($video in Get-ChildItem -LiteralPath $store -Filter '*.mkv' -Recurse) {
        & (Join-Path $PSScriptRoot 'client\tools\ffprobe.exe') -v error -show_entries stream=codec_name -of default=nw=1 $video.FullName | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Final recording cannot be parsed' }
    }
    Write-Output 'PASS: live data before close, server restart, final delivery and video probe'
} finally {
    if ($client -and !$client.HasExited) { Stop-Process -Id $client.Id -Force }
    if ($server -and !$server.HasExited) { Stop-Process -Id $server.Id -Force }
    Remove-Item -LiteralPath $root -Recurse -Force
}
