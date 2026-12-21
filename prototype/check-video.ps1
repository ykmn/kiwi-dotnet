param(
    [ValidateSet('synthetic', 'screen')][string]$Source = 'synthetic',
    [ValidateRange(0.2, 20)][double]$Fps = 1,
    [ValidateRange(2, 100)][int]$Frames = 5,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'output')
)
$ErrorActionPreference = 'Stop'
$fpsText = $Fps.ToString([Globalization.CultureInfo]::InvariantCulture)
foreach ($tool in @('ffmpeg', 'ffprobe')) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool не найден в PATH" }
}
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$id = [guid]::NewGuid().ToString('N')
$original = Join-Path $OutputDirectory "capture-$id.mkv"
$copy = Join-Path $OutputDirectory "remux-$id.mkv"
if ($Source -eq 'screen') {
    $inputArgs = @('-f','gdigrab','-framerate',$fpsText,'-draw_mouse','1','-i','desktop')
} else {
    $inputArgs = @('-f','lavfi','-i',"testsrc2=size=640x360:rate=$fpsText")
}
& ffmpeg -hide_banner -loglevel error -nostdin @inputArgs -frames:v $Frames -an -c:v libx264 -preset ultrafast -tune zerolatency -pix_fmt yuv420p -g 1 -fps_mode passthrough -f matroska $original
if ($LASTEXITCODE -ne 0) { throw 'Ошибка кодирования' }
& ffmpeg -hide_banner -loglevel error -nostdin -i $original -map 0:v:0 -c copy -f matroska $copy
if ($LASTEXITCODE -ne 0) { throw 'Ошибка ремультиплексирования' }
function Get-VideoInfo([string]$Path) {
    $raw = & ffprobe -v error -select_streams v:0 -show_entries 'stream=codec_name,width,height:frame=best_effort_timestamp_time' -show_frames -of json $Path
    if ($LASTEXITCODE -ne 0) { throw "Ошибка ffprobe: $Path" }
    return ($raw | Out-String | ConvertFrom-Json)
}
function Get-FrameHashes([string]$Path) {
    $lines = & ffmpeg -hide_banner -loglevel error -i $Path -map 0:v:0 -c:v copy -f hash -hash SHA256 -
    if ($LASTEXITCODE -ne 0) { throw "Ошибка проверки содержимого: $Path" }
    return ($lines | Out-String).Trim()
}
$a = Get-VideoInfo $original
$b = Get-VideoInfo $copy
if ($a.streams[0].codec_name -ne 'h264' -or $b.streams[0].codec_name -ne 'h264') { throw 'Видео не H.264' }
if ($a.frames.Count -ne $Frames -or $b.frames.Count -ne $Frames) { throw 'Число кадров не совпадает' }
if ((Get-FrameHashes $original) -ne (Get-FrameHashes $copy)) { throw 'Данные H.264 изменились при remux' }
for ($i = 0; $i -lt $Frames; $i++) {
    $x = [double]::Parse($a.frames[$i].best_effort_timestamp_time, [Globalization.CultureInfo]::InvariantCulture)
    $y = [double]::Parse($b.frames[$i].best_effort_timestamp_time, [Globalization.CultureInfo]::InvariantCulture)
    $expected = $i / $Fps
    if ([Math]::Abs($x - $expected) -gt 0.003 -or [Math]::Abs($y - $expected) -gt 0.003) { throw "Неверная временная метка кадра ${i}: $x, $y, ожидалось $expected" }
}
Write-Output "PASS source=$Source fps=$fpsText frames=$Frames size=$($a.streams[0].width)x$($a.streams[0].height)"
Write-Output "Original: $original"
Write-Output "Remux: $copy"
