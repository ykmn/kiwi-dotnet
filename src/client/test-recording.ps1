# Windows PowerShell 2.0 compatible. Uses only synthetic video in a temporary directory.
$ErrorActionPreference = 'Stop'
$clientDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$sourceClient = Join-Path $clientDir 'Kiwi.Client.exe'
$sourceFFmpeg = Join-Path $clientDir 'tools\ffmpeg.exe'
$sourceFFprobe = Join-Path $clientDir 'tools\ffprobe.exe'

function Invoke-Tool([string]$File, [string]$Arguments) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $File
    $info.Arguments = $Arguments
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $info
    try {
        [void]$process.Start()
        $stdout = $process.StandardOutput.ReadToEnd()
        $stderr = $process.StandardError.ReadToEnd()
        $process.WaitForExit()
        return (New-Object PSObject -Property @{ ExitCode = $process.ExitCode; Output = $stdout; Error = $stderr })
    } finally { $process.Dispose() }
}

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}

try {
    foreach ($file in @($sourceClient, $sourceFFmpeg, $sourceFFprobe)) {
        if (-not [System.IO.File]::Exists($file)) { throw "Required file missing: $file" }
    }
    $testDir = Join-Path ([System.IO.Path]::GetTempPath()) ('kiwi-test-' + [Guid]::NewGuid().ToString('N'))
    if (Test-Path -LiteralPath $testDir) { throw "Temporary path already exists: $testDir" }
    [void](New-Item -ItemType Directory -Path $testDir)
    $client = Join-Path $testDir 'Kiwi.Client.exe'
    $tools = Join-Path $testDir 'tools'
    [void](New-Item -ItemType Directory -Path $tools)
    Copy-Item -LiteralPath $sourceClient -Destination $client
    $settings = Join-Path $testDir 'settings.txt'
    [System.IO.File]::WriteAllText($settings, "KIWI/1 SETTINGS 1 1 2000000 600 1`n", [System.Text.Encoding]::ASCII)
    $missing = Invoke-Tool $client 'record-synthetic 3'
    Assert-True ($missing.ExitCode -ne 0 -and $missing.Error.Contains('ffmpeg.exe is missing')) 'Missing FFmpeg was not rejected.'
    Copy-Item -LiteralPath $sourceFFmpeg -Destination (Join-Path $tools 'ffmpeg.exe')
    Copy-Item -LiteralPath $sourceFFprobe -Destination (Join-Path $tools 'ffprobe.exe')
    $ffmpeg = Join-Path $tools 'ffmpeg.exe'
    $ffprobe = Join-Path $tools 'ffprobe.exe'
    [System.IO.File]::WriteAllText($settings, "KIWI/1 SETTINGS 2 1 2000000 600 0`n", [System.Text.Encoding]::ASCII)
    $disabled = Invoke-Tool $client 'record-synthetic 3'
    Assert-True ($disabled.ExitCode -ne 0 -and $disabled.Error.Contains('Recording disabled')) 'Disabled recording was not rejected.'
    Write-Output 'PASS: missing FFmpeg and disabled recording rejected'

    $cases = @(
        @{ Generation = 3; Fps = '1'; Duration = 4; Frames = 4; Step = 1 },
        @{ Generation = 4; Fps = '0.2'; Duration = 11; Frames = 3; Step = 5 }
    )
    foreach ($case in $cases) {
        $line = 'KIWI/1 SETTINGS {0} {1} 2000000 600 1' -f $case.Generation, $case.Fps
        [System.IO.File]::WriteAllText($settings, ($line + "`n"), [System.Text.Encoding]::ASCII)
        $record = Invoke-Tool $client ('record-synthetic ' + $case.Duration)
        Assert-True ($record.ExitCode -eq 0) ("Recording failed: " + $record.Error + $record.Output)
        $match = [regex]::Match($record.Output, '(?m)^RECORDED (.+?)\s*$')
        Assert-True $match.Success ("Recording path missing: " + $record.Output)
        $video = $match.Groups[1].Value
        Assert-True ([System.IO.File]::Exists($video)) ("Recording missing: " + $video)
        $decode = Invoke-Tool $ffmpeg ('-v error -xerror -i "' + $video + '" -f null -')
        Assert-True ($decode.ExitCode -eq 0) ("Decode failed: " + $decode.Error)
        $codec = Invoke-Tool $ffprobe ('-v error -select_streams v:0 -show_entries stream=codec_name -of default=noprint_wrappers=1:nokey=1 "' + $video + '"')
        Assert-True ($codec.ExitCode -eq 0 -and $codec.Output.Trim() -eq 'h264') ("Unexpected codec: " + $codec.Output + $codec.Error)
        $probe = Invoke-Tool $ffprobe ('-v error -select_streams v:0 -show_entries frame=best_effort_timestamp_time -of csv=p=0 "' + $video + '"')
        Assert-True ($probe.ExitCode -eq 0) ("Frame probe failed: " + $probe.Error)
        $timestamps = @()
        foreach ($probeLine in ($probe.Output -split "`r?`n")) {
            $number = [regex]::Match($probeLine, '^(-?[0-9]+(?:\.[0-9]+)?)')
            if ($number.Success) { $timestamps += [double]::Parse($number.Groups[1].Value, [System.Globalization.CultureInfo]::InvariantCulture) }
        }
        Assert-True ($timestamps.Count -eq $case.Frames) ("Unexpected frame count at " + $case.Fps + ' fps: ' + $timestamps.Count)
        Assert-True ([Math]::Abs($timestamps[0]) -lt 0.01) 'First timestamp is not zero.'
        for ($i = 1; $i -lt $timestamps.Count; $i++) {
            Assert-True ([Math]::Abs(($timestamps[$i] - $timestamps[$i - 1]) - $case.Step) -lt 0.01) 'Unexpected timestamp interval.'
        }
        Write-Output ('PASS: H.264, {0} fps, {1} frames, correct timestamps' -f $case.Fps, $timestamps.Count)
    }
    [System.IO.File]::WriteAllText($settings, "KIWI/1 SETTINGS 5 1 2000000 600 1 50`n", [System.Text.Encoding]::ASCII)
    $scaled = Invoke-Tool $client 'record-synthetic 2'
    Assert-True ($scaled.ExitCode -eq 0) ('Scaled recording failed: ' + $scaled.Error)
    $scaledMatch = [regex]::Match($scaled.Output, '(?m)^RECORDED (.+?)\s*$')
    Assert-True $scaledMatch.Success 'Scaled recording path missing.'
    $dimensions = Invoke-Tool $ffprobe ('-v error -select_streams v:0 -show_entries stream=width,height -of csv=s=x:p=0 "' + $scaledMatch.Groups[1].Value + '"')
    Assert-True ($dimensions.ExitCode -eq 0 -and $dimensions.Output.Trim() -eq '160x90') ('Unexpected scaled dimensions: ' + $dimensions.Output + $dimensions.Error)
    $segmented = Invoke-Tool $client 'record-synthetic-segments 2'
    Assert-True ($segmented.ExitCode -eq 0) ('Scaled segmented recording failed: ' + $segmented.Error)
    $segmentMatch = [regex]::Match($segmented.Output, '(?m)^CLOSED (.+?)\s*$')
    Assert-True $segmentMatch.Success 'Scaled segment path missing.'
    $segmentDimensions = Invoke-Tool $ffprobe ('-v error -select_streams v:0 -show_entries stream=width,height -of csv=s=x:p=0 "' + $segmentMatch.Groups[1].Value + '"')
    Assert-True ($segmentDimensions.ExitCode -eq 0 -and $segmentDimensions.Output.Trim() -eq '160x90') ('Unexpected segment dimensions: ' + $segmentDimensions.Output + $segmentDimensions.Error)
    Write-Output 'PASS: 50% scaling produces 160x90 from 320x180'
    Write-Output 'PASS: recording test complete (synthetic video only)'
} catch {
    [Console]::Error.WriteLine('FAIL: ' + $_.Exception.Message)
    exit 1
} finally {
    if ($testDir -and (Test-Path -LiteralPath $testDir)) {
        Remove-Item -LiteralPath $testDir -Recurse -Force -ErrorAction Continue
    }
}
