$ErrorActionPreference = 'Stop'
$tempRoot = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')
$root = Join-Path $tempRoot ('kiwi-hook-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $root '.githooks'), (Join-Path $root 'scripts') | Out-Null
try {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\.githooks\pre-commit') -Destination (Join-Path $root '.githooks\pre-commit')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\scripts\advance-version.ps1') -Destination (Join-Path $root 'scripts\advance-version.ps1')
    [IO.File]::WriteAllText((Join-Path $root 'VERSION'), "1.00.001`n", [Text.Encoding]::ASCII)
    & git -C $root init --quiet
    & git -C $root config core.hooksPath .githooks
    & git -C $root config user.name 'Kiwi Test'
    & git -C $root config user.email 'kiwi-test@example.invalid'
    function Stage-ChangeLog([string]$version) {
        [IO.File]::AppendAllText((Join-Path $root 'CHANGELOG.md'), "## $version`n- Test change`n")
        & git -C $root add CHANGELOG.md
    }
    Stage-ChangeLog '1.00.001'
    & git -C $root add VERSION .githooks/pre-commit scripts/advance-version.ps1
    & git -C $root commit -m initial --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Initial commit failed' }
    function Version { (& git -C $root show 'HEAD:VERSION' | Out-String).Trim() }
    if ((Version) -ne '1.00.001') { throw 'Initial staged version changed' }
    [IO.File]::WriteAllText((Join-Path $root 'item.txt'), 'one')
    & git -C $root add item.txt
    $ErrorActionPreference = 'Continue'
    & git -C $root commit -m missing-changelog --quiet 2>$null
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -eq 0 -or (Version) -ne '1.00.001') { throw 'Commit without a changelog was accepted' }
    Stage-ChangeLog '1.00.002'
    & git -C $root commit -m second --quiet
    if ($LASTEXITCODE -ne 0 -or (Version) -ne '1.00.002') { throw 'Version was not included in the second commit' }
    if ((& git -C $root status --porcelain -- VERSION)) { throw 'VERSION left dirty' }
    [IO.File]::WriteAllText((Join-Path $root 'item.txt'), 'two')
    & git -C $root add item.txt
    Stage-ChangeLog '1.00.003'
    [IO.File]::WriteAllText((Join-Path $root '.githooks\commit-msg'), "#!/bin/sh`nexit 1`n", [Text.Encoding]::ASCII)
    $ErrorActionPreference = 'Continue'
    & git -C $root commit -m rejected --quiet 2>$null
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -eq 0) { throw 'Commit hook should fail' }
    $staged = (& git -C $root show ':VERSION' | Out-String).Trim()
    if ($staged -ne '1.00.003') { throw "Expected staged version after failed commit: $staged" }
    Remove-Item -LiteralPath (Join-Path $root '.githooks\commit-msg')
    & git -C $root commit -m retry --quiet
    if ($LASTEXITCODE -ne 0 -or (Version) -ne '1.00.003') { throw 'Retry increased version again' }
    [IO.File]::WriteAllText((Join-Path $root 'VERSION'), "2.03.004`n", [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText((Join-Path $root 'item.txt'), 'four')
    & git -C $root add item.txt
    Stage-ChangeLog '2.03.004'
    $ErrorActionPreference = 'Continue'
    & git -C $root commit -m unstaged --quiet 2>$null
    $ErrorActionPreference = 'Stop'
    if ($LASTEXITCODE -eq 0) { throw 'Unstaged VERSION was overwritten' }
    & git -C $root add VERSION
    & git -C $root commit -m manual --quiet
    if ($LASTEXITCODE -ne 0 -or (Version) -ne '2.03.004') { throw 'Manual version was not preserved' }
    Write-Output 'PASS: version included once, retries and manual changes preserved'
} finally {
    if (Test-Path -LiteralPath $root) {
        $resolved = (Resolve-Path -LiteralPath $root).Path
        if (!$resolved.StartsWith($tempRoot + '\kiwi-hook-test-', [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected temporary test path; cleanup cancelled' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
