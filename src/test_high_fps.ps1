$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-fps-check-' + [guid]::NewGuid().ToString('N'))
$tools = Join-Path $root 'tools'
New-Item -ItemType Directory -Path $tools | Out-Null
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $sources = @('client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'client\ClientLog.cs', 'client\NetworkRetry.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    $client = Join-Path $root 'Kiwi.Client.exe'
    & $compiler /nologo /target:exe /platform:x64 ("/out:" + $client) $sources
    if ($LASTEXITCODE -ne 0) { throw 'Client compilation failed' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'client\tools\ffmpeg.exe') -Destination $tools
    Set-Content -LiteralPath (Join-Path $root 'settings.txt') -Value 'KIWI/1 SETTINGS 1 60 2000000 600 1'
    & $client record-synthetic 1
    if ($LASTEXITCODE -ne 0) { throw 'Recording failed' }
    $video = Get-ChildItem -LiteralPath (Join-Path $root 'buffer') -Filter '*.mkv' | Select-Object -First 1
    $count = & (Join-Path $PSScriptRoot 'client\tools\ffprobe.exe') -v error -select_streams v:0 -count_frames -show_entries stream=nb_read_frames -of default=nw=1:nk=1 $video.FullName
    if ($LASTEXITCODE -ne 0 -or $count -ne '60') { throw "Expected 60 frames, got $count" }
    Write-Output 'PASS: 60 fps accepted and 60 synthetic frames recorded'
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
