$ErrorActionPreference = 'Stop'
$root = (& git rev-parse --show-toplevel).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Could not locate repository.' }
$path = Join-Path $root 'VERSION'
& git diff --quiet -- VERSION
if ($LASTEXITCODE -eq 1) { throw 'VERSION has unstaged changes. Stage them or restore the file before committing.' }
if ($LASTEXITCODE -ne 0) { throw 'Could not check VERSION in the working tree.' }
$staged = (& git show ':VERSION' 2>$null | Out-String).Trim()
if ($LASTEXITCODE -ne 0) { throw 'VERSION is absent from the index.' }
if ($staged -notmatch '^(\d+)\.(\d{2})\.(\d{3})$') { throw 'VERSION must use X.YY.ZZZ format.' }
[long]$major = $Matches[1]; [int]$minor = $Matches[2]; [int]$debug = $Matches[3]
$ErrorActionPreference = 'Continue'
& git cat-file -e 'HEAD:VERSION' 2>$null
$ErrorActionPreference = 'Stop'
$hasCommitted = $LASTEXITCODE -eq 0
$committed = if ($hasCommitted) { (& git show 'HEAD:VERSION' | Out-String).Trim() } else { '' }
if (!$hasCommitted -or $staged -ne $committed) { $next = $staged }
else {
    $debug++
    if ($debug -gt 999) { $debug = 0; $minor++ }
    if ($minor -gt 99) { $minor = 0; $major++ }
    $next = '{0}.{1:00}.{2:000}' -f $major, $minor, $debug
}
& git diff --cached --quiet -- CHANGELOG.md
if ($LASTEXITCODE -eq 0) { throw "Stage CHANGELOG.md with the changes for version $next before committing." }
if ($LASTEXITCODE -ne 1) { throw 'Could not check staged CHANGELOG.md.' }
$changelog = & git show ':CHANGELOG.md'
if ($LASTEXITCODE -ne 0 -or !($changelog -match ('^##\s+\[?' + [regex]::Escape($next) + '(\]|\s|$)'))) { throw "Staged CHANGELOG.md must contain a heading for version $next." }
if (!$hasCommitted -or $staged -ne $committed) {
    Write-Output "Using staged version: $staged"
    exit 0
}
[IO.File]::WriteAllText($path, $next + "`n", [Text.Encoding]::ASCII)
& git add -- VERSION
if ($LASTEXITCODE -ne 0) { throw 'Could not stage VERSION.' }
Write-Output "Commit version: $next"
