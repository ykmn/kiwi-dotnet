$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-data-dir-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $root 'app'
$data = Join-Path $root 'user-data'
$oldData = $env:KIWI_DATA_DIR
New-Item -ItemType Directory -Path (Join-Path $app 'tools'), $data | Out-Null
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $sources = @('client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'client\ClientLog.cs', 'client\NetworkRetry.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    $client = Join-Path $app 'Kiwi.Client.exe'
    & $compiler /nologo /target:exe /platform:x64 ("/out:" + $client) $sources
    if ($LASTEXITCODE -ne 0) { throw 'Client compilation failed' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'client\tools\ffmpeg.exe') -Destination (Join-Path $app 'tools')
    Set-Content -LiteralPath (Join-Path $data 'settings.txt') -Value 'KIWI/1 SETTINGS 1 1 200000 60 1'
    $env:KIWI_DATA_DIR = $data
    & $client record-synthetic 1
    if ($LASTEXITCODE -ne 0) { throw 'Recording with separate data directory failed' }
    if (@(Get-ChildItem (Join-Path $data 'buffer') -Filter '*.mkv').Count -ne 1) { throw 'Recording is missing from data directory' }
    if (Test-Path -LiteralPath (Join-Path $app 'buffer')) { throw 'Recording was written beside executable' }
    Write-Output 'PASS: client reads settings and writes recordings in separate data directory'
} finally {
    $env:KIWI_DATA_DIR = $oldData
    Remove-Item -LiteralPath $root -Recurse -Force
}
