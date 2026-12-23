$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-buffer-unit-' + [guid]::NewGuid().ToString('N'))
$queue = Join-Path $root 'buffer'
New-Item -ItemType Directory -Path $queue | Out-Null
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $sources = @('client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'client\ClientLog.cs', 'client\NetworkRetry.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    $client = Join-Path $root 'Kiwi.Client.exe'
    & $compiler /nologo /target:exe /platform:x64 ("/out:" + $client) $sources
    if ($LASTEXITCODE -ne 0) { throw 'Client compilation failed' }
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($client))
    $agent = $assembly.GetType('Agent', $true)
    $flags = [Reflection.BindingFlags]'Static,NonPublic'
    $enforce = $agent.GetMethod('EnforceLimit', $flags)
    $old = Join-Path $queue 'old.mkv'
    $new = Join-Path $queue 'new.mkv'
    $raw = Join-Path $queue 'active.raw'
    [IO.File]::WriteAllBytes($old, [byte[]]::new(1000))
    [IO.File]::WriteAllBytes($new, [byte[]]::new(1000))
    [IO.File]::WriteAllBytes($raw, [byte[]]::new(700))
    [IO.File]::SetLastWriteTimeUtc($old, [DateTime]::UtcNow.AddMinutes(-2))
    [IO.File]::SetLastWriteTimeUtc($new, [DateTime]::UtcNow.AddMinutes(-1))
    Set-Content -LiteralPath (Join-Path $root 'buffer-limit.txt') -Value '2500'
    $enforce.Invoke($null, [string[]]@($root, $queue))
    if ((Test-Path -LiteralPath $old) -or !(Test-Path -LiteralPath $new) -or !(Test-Path -LiteralPath $raw)) { throw 'Overflow did not remove only the oldest closed file' }
    if ($agent.GetField('droppedFragments', $flags).GetValue($null) -ne 1) { throw 'Dropped fragment was not counted' }
    if (!((Get-Content -Raw (Join-Path $root ('log\' + [DateTime]::Today.ToString('yyyy-MM-dd') + '.log'))).Contains('DROPPED'))) { throw 'Loss was not logged' }
    Set-Content -LiteralPath (Join-Path $root 'buffer-limit.txt') -Value '100'
    $enforce.Invoke($null, [string[]]@($root, $queue))
    if (!(Test-Path -LiteralPath $raw) -or !$agent.GetField('bufferFull', $flags).GetValue($null)) { throw 'Unfinished data did not stop recording at buffer limit' }
    Write-Output 'PASS: buffer overflow removes oldest closed files, logs losses and preserves unfinished data'
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
