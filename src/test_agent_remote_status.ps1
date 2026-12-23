$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-agent-status-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $root 'client'
$settings = Join-Path $root 'settings'
$tools = Join-Path $app 'tools'
New-Item -ItemType Directory -Path $tools, $settings | Out-Null
$server = $null; $agent = $null
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $sources = @('client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'client\ClientLog.cs', 'client\NetworkRetry.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    $client = Join-Path $app 'Kiwi.Client.exe'
    & $compiler /nologo /target:exe /platform:x64 ("/out:" + $client) $sources
    if ($LASTEXITCODE -ne 0) { throw 'Client compilation failed' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'client\tools\ffmpeg.exe') -Destination $tools
    $settingsFile = Join-Path $settings ($env:COMPUTERNAME + '.txt')
    $cached = Join-Path $app 'settings.txt'
    $initial = 'KIWI/1 SETTINGS 1 1 200000 4 0'
    Set-Content -LiteralPath $settingsFile -Value $initial
    Set-Content -LiteralPath $cached -Value $initial
    $probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $probe.Start(); $port = $probe.LocalEndpoint.Port; $probe.Stop()
    $dll = Join-Path $PSScriptRoot 'server\bin\Debug\net10.0\Kiwi.Server.dll'
    $server = Start-Process dotnet -ArgumentList @($dll, '127.0.0.1', $port, $settings, (Join-Path $root 'store')) -WindowStyle Hidden -PassThru
    $connected = $false
    for ($i = 0; $i -lt 100 -and !$connected; $i++) {
        try { $c = [Net.Sockets.TcpClient]::new('127.0.0.1', $port); $c.Close(); $connected = $true }
        catch { Start-Sleep -Milliseconds 100 }
    }
    if (!$connected) { throw 'Server did not start' }
    $agent = Start-Process $client -ArgumentList @('agent', '127.0.0.1', $port, 'synthetic') -WindowStyle Hidden -PassThru -RedirectStandardError (Join-Path $root 'error.txt') -RedirectStandardOutput (Join-Path $root 'out.txt')
    $status = Join-Path $settings ('.status\' + $env:COMPUTERNAME + '.txt')
    function Wait-Status([string]$expected) {
        for ($i = 0; $i -lt 200; $i++) {
            if ($agent.HasExited) { throw ('Agent exited: ' + (Get-Content -Raw (Join-Path $root 'error.txt'))) }
            if ((Test-Path -LiteralPath $status) -and (Get-Content -Raw -LiteralPath $status).Trim() -eq $expected) { return }
            Start-Sleep -Milliseconds 100
        }
        throw ("Status $expected not received. Agent output: " + (Get-Content -Raw (Join-Path $root 'out.txt')) + " Error: " + (Get-Content -Raw (Join-Path $root 'error.txt')))
    }
    Wait-Status '0'
    $revision = ((Get-Content -Raw -LiteralPath $cached).Trim() -split ' ')[2]
    if ($revision -notmatch '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$') { throw 'Numeric cache was not replaced with UUID settings' }
    Set-Content -LiteralPath (Join-Path $app 'recording-override.txt') -Value "$revision 1"
    Wait-Status '1'
    Set-Content -LiteralPath (Join-Path $app 'recording-override.txt') -Value "$revision 0"
    Wait-Status '0'
    $detail = Join-Path $settings ('.status\' + $env:COMPUTERNAME + '.detail')
    for ($i = 0; $i -lt 100 -and !(Test-Path -LiteralPath $detail); $i++) { Start-Sleep -Milliseconds 100 }
    if (!(Test-Path -LiteralPath $detail)) { throw 'Detailed status not received' }
    $detailText = Get-Content -Raw -LiteralPath $detail
    foreach ($field in @('generation:', 'recording_requested:', 'recording_active:', 'queue_files:', 'queue_bytes:', 'last_error:')) {
        if (!$detailText.Contains($field)) { throw "Missing status field: $field" }
    }
    Set-Content -LiteralPath $settingsFile -Value 'KIWI/1 SETTINGS 2 1 200000 4 1'
    Wait-Status '1'
    Set-Content -LiteralPath $settingsFile -Value 'KIWI/1 SETTINGS 3 1 200000 4 0'
    Wait-Status '0'
    $stop = [Threading.EventWaitHandle]::OpenExisting(('Global\KiwiAgentStop-' + $agent.SessionId))
    try { [void]$stop.Set() } finally { $stop.Dispose() }
    if (!$agent.WaitForExit(90000)) { throw 'Agent did not stop gracefully after stop event' }
    if ($agent.ExitCode -ne 0) { throw ('Agent failed during stop: ' + (Get-Content -Raw (Join-Path $root 'error.txt'))) }
    Write-Output 'PASS: server and local recording control, version precedence and graceful agent stop'
} finally {
    if ($agent -and !$agent.HasExited) { $agent.Kill($true); $agent.WaitForExit() }
    if ($server -and !$server.HasExited) { Stop-Process -Id $server.Id -Force; $server.WaitForExit() }
    Remove-Item -LiteralPath $root -Recurse -Force
}
