$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-interframe-' + [guid]::NewGuid().ToString('N'))
$tools = Join-Path $root 'tools'
New-Item -ItemType Directory -Path $tools | Out-Null
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $sources = @('client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'client\ClientLog.cs', 'client\NetworkRetry.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    $client = Join-Path $root 'Kiwi.Client.exe'
    & $compiler /nologo /target:exe /platform:x64 ("/out:" + $client) $sources
    if ($LASTEXITCODE -ne 0) { throw 'Client compilation failed' }
    $ffmpeg = Join-Path $PSScriptRoot 'client\tools\ffmpeg.exe'
    $ffprobe = Join-Path $PSScriptRoot 'client\tools\ffprobe.exe'
    Copy-Item -LiteralPath $ffmpeg -Destination $tools
    Set-Content -LiteralPath (Join-Path $root 'settings.txt') -Value 'KIWI/1 SETTINGS 1 5 2000000 10 1'
    & $client record-synthetic-segments 12
    if ($LASTEXITCODE -ne 0) { throw 'Recording failed' }
    $videos = @(Get-ChildItem -LiteralPath (Join-Path $root 'buffer') -Filter '*.mkv')
    if ($videos.Count -lt 2) { throw 'Expected multiple fragments' }
    $sawInterframe = $false
    foreach ($video in $videos) {
        & $ffmpeg -v error -xerror -i $video.FullName -f null -
        if ($LASTEXITCODE -ne 0) { throw 'Fragment did not decode' }
        $json = & $ffprobe -v error -select_streams v:0 -show_entries frame=key_frame -of json $video.FullName | Out-String | ConvertFrom-Json
        if ($LASTEXITCODE -ne 0 -or $json.frames.Count -eq 0 -or $json.frames[0].key_frame -ne 1) { throw 'Fragment does not start with a keyframe' }
        if (@($json.frames | Where-Object { $_.key_frame -eq 0 }).Count -gt 0) { $sawInterframe = $true }
    }
    if (!$sawInterframe) { throw 'Expected interframes' }
    $first = $videos | Sort-Object Name | Select-Object -First 1
    $frames = (& $ffprobe -v error -select_streams v:0 -show_entries frame=key_frame -of json $first.FullName | Out-String | ConvertFrom-Json).frames
    if ($frames.Count -lt 45 -or @($frames | Where-Object { $_.key_frame -eq 1 }).Count -ne 1) { throw 'Expected one keyframe in the first ten-second fragment' }
    $totalBytes = ($videos | Measure-Object -Property Length -Sum).Sum
    if ($totalBytes -ge 1000000) { throw "Expected variable bitrate below the 2 Mbps limit, got $totalBytes bytes" }
    Write-Output "PASS: fragments decode independently, contain interframes, and total $totalBytes bytes for 12 seconds"
    Get-ChildItem -LiteralPath (Join-Path $root 'buffer') -Filter '*.mkv' | Remove-Item -Force
    Set-Content -LiteralPath (Join-Path $root 'settings.txt') -Value 'KIWI/1 SETTINGS 1 5 2000000 120 1'
    & $client record-synthetic-segments 52
    if ($LASTEXITCODE -ne 0) { throw 'Long GOP recording failed' }
    $video = Get-ChildItem -LiteralPath (Join-Path $root 'buffer') -Filter '*.mkv' | Select-Object -First 1
    $frames = (& $ffprobe -v error -select_streams v:0 -show_entries frame=key_frame -of json $video.FullName | Out-String | ConvertFrom-Json).frames
    $keyframes = @(for ($i = 0; $i -lt $frames.Count; $i++) { if ($frames[$i].key_frame -eq 1) { $i } })
    # x264 may insert an earlier keyframe at a scene change.
    if ($frames.Count -ne 260 -or $keyframes.Count -lt 2 -or $keyframes[0] -ne 0 -or $keyframes[1] -le 50) { throw "Expected an interval longer than 10 seconds; got $($frames.Count) frames, keyframes $($keyframes -join ', ')" }
    for ($i = 1; $i -lt $keyframes.Count; $i++) {
        if ($keyframes[$i] - $keyframes[$i - 1] -gt 250) { throw 'Keyframe interval exceeded 50 seconds' }
    }
    Write-Output "PASS: keyframe interval is at most 50 seconds; frame indexes: $($keyframes -join ', ')"
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
