param(
    [string]$VersionFile = (Join-Path $PSScriptRoot '..\VERSION'),
    [string]$CommittedVersion
)
$ErrorActionPreference = 'Stop'
if (!$PSBoundParameters.ContainsKey('CommittedVersion')) {
    $CommittedVersion = (& git show 'HEAD:VERSION' 2>$null | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { Write-Warning 'VERSION is absent from the commit; version was not advanced.'; exit 0 }
}
$path = (Resolve-Path -LiteralPath $VersionFile).Path
$current = [IO.File]::ReadAllText($path).Trim()
if ($current -ne $CommittedVersion.Trim()) { Write-Warning 'VERSION has uncommitted changes; automatic increment was skipped.'; exit 0 }
if ($current -notmatch '^(\d+)\.(\d{2})\.(\d{3})$') { throw 'VERSION must use X.YY.ZZZ format.' }
[long]$major = $Matches[1]; [int]$minor = $Matches[2]; [int]$debug = $Matches[3]
$debug++
if ($debug -gt 999) { $debug = 0; $minor++ }
if ($minor -gt 99) { $minor = 0; $major++ }
$next = '{0}.{1:00}.{2:000}' -f $major, $minor, $debug
[IO.File]::WriteAllText($path, $next + "`n", [Text.Encoding]::ASCII)
Write-Output "Next development version: $next"
