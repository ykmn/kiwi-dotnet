$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-shutdown-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $root 'client'; $settings = Join-Path $root 'settings'; $store = Join-Path $root 'store'
$server = $null; $agent = $null
New-Item -ItemType Directory -Path (Join-Path $app 'tools'), $settings | Out-Null
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $sources = @('client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'client\ClientLog.cs', 'client\NetworkRetry.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    $client = Join-Path $app 'Kiwi.Client.exe'
    & $compiler /nologo /target:exe /platform:x64 ("/out:" + $client) $sources
    if ($LASTEXITCODE -ne 0) { throw 'Client compilation failed' }
    Copy-Item (Join-Path $PSScriptRoot 'client\tools\ffmpeg.exe') (Join-Path $app 'tools')
    $wire = 'KIWI/1 SETTINGS 12345678-1234-4abc-8123-123456789abc 5 2000000 120 1'
    Set-Content (Join-Path $settings ($env:COMPUTERNAME + '.txt')) $wire
    Set-Content (Join-Path $app 'settings.txt') $wire
    $queue = Join-Path $app 'buffer'
    New-Item -ItemType Directory -Path $queue | Out-Null
    $badFragment = Join-Path $queue 'screen-123456789012345678901234-000000.raw'
    [IO.File]::WriteAllText($badFragment, 'damaged fragment')
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()
    $dll = Join-Path $PSScriptRoot 'server\bin\Debug\net10.0\Kiwi.Server.dll'
    function Start-TestServer { Start-Process dotnet -ArgumentList @($dll, '127.0.0.1', $port, $settings, $store) -WindowStyle Hidden -PassThru }
    function Wait-TestServer {
        for ($i = 0; $i -lt 100; $i++) {
            try { $c = [Net.Sockets.TcpClient]::new('127.0.0.1', $port); $c.Close(); return } catch { Start-Sleep -Milliseconds 100 }
        }
        throw 'Test server did not start'
    }
    $server = Start-TestServer; Wait-TestServer
    $agent = Start-Process $client -ArgumentList @('agent', '127.0.0.1', $port, 'synthetic') -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $root 'out.txt') -RedirectStandardError (Join-Path $root 'err.txt')
    $seen = $false
    for ($i = 0; $i -lt 150; $i++) {
        if ($agent.HasExited) { throw 'Agent exited before recording' }
        if ((Test-Path $queue) -and @(Get-ChildItem $queue -Filter '*.raw' | Where-Object { $_.FullName -ne $badFragment -and $_.Length -gt 0 }).Count) { $seen = $true; break }
        Start-Sleep -Milliseconds 100
    }
    if (!$seen) { throw 'Recording did not start' }
    Start-Sleep -Seconds 3
    Stop-Process -Id $server.Id -Force; $server.WaitForExit(); $server = $null
    $stop = [Threading.EventWaitHandle]::OpenExisting(('Global\KiwiAgentStop-' + $agent.SessionId))
    try { [void]$stop.Set() } finally { $stop.Dispose() }
    Start-Sleep -Seconds 5
    if ($agent.HasExited) { throw ('Agent exited without server confirmation: ' + (Get-Content -Raw (Join-Path $root 'err.txt'))) }
    $stop = [Threading.EventWaitHandle]::OpenExisting(('Global\KiwiAgentStop-' + $agent.SessionId))
    try { [void]$stop.Set() } finally { $stop.Dispose() }
    $server = Start-TestServer; Wait-TestServer
    $wake = [Threading.EventWaitHandle]::OpenExisting(('Global\KiwiAgentWake-' + $agent.SessionId))
    try { [void]$wake.Set() } finally { $wake.Dispose() }
    if (!$agent.WaitForExit(60000)) { throw ('Agent did not finish: ' + (Get-Content -Raw (Join-Path $root 'err.txt'))) }
    if ($agent.ExitCode -ne 0) { throw 'Agent stop failed' }
    if (@(Get-ChildItem $queue -File | Where-Object Extension -in '.raw','.done','.mkv').Count) { throw 'Recordings remain in client buffer' }
    $quarantined = @(Get-ChildItem (Join-Path $queue 'quarantine') -File)
    if ($quarantined.Count -ne 1 -or [IO.File]::ReadAllText($quarantined[0].FullName) -ne 'damaged fragment') { throw 'Damaged fragment was not preserved' }
    $videos = @(Get-ChildItem $store -Filter '*.mkv' -Recurse)
    if (!$videos.Count -or @(Get-ChildItem $store -Filter '*.live.part' -Recurse).Count) { throw 'Final recording was not delivered' }
    foreach ($video in $videos) {
        & (Join-Path $PSScriptRoot 'client\tools\ffmpeg.exe') -v error -xerror -i $video.FullName -f null -
        if ($LASTEXITCODE -ne 0) { throw 'Delivered recording cannot be decoded' }
    }
    Write-Output 'PASS: stopped agent waits for server, delivers final fragment, then exits'
} finally {
    if ($agent -and !$agent.HasExited) { $agent.Kill($true); $agent.WaitForExit() }
    if ($server -and !$server.HasExited) { Stop-Process -Id $server.Id -Force; $server.WaitForExit() }
    Remove-Item -LiteralPath $root -Recurse -Force
}
