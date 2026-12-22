$ErrorActionPreference = 'Stop'
$tempRoot = [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')
$root = Join-Path $tempRoot ('kiwi-hook-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $root '.githooks'), (Join-Path $root 'scripts') | Out-Null
try {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\.githooks\post-commit') -Destination (Join-Path $root '.githooks\post-commit')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\scripts\advance-version.ps1') -Destination (Join-Path $root 'scripts\advance-version.ps1')
    [IO.File]::WriteAllText((Join-Path $root 'VERSION'), "1.00.001`n", [Text.Encoding]::ASCII)
    & git -C $root init --quiet
    if ($LASTEXITCODE -ne 0) { throw 'git init failed' }
    & git -C $root config core.hooksPath .githooks
    if ($LASTEXITCODE -ne 0) { throw 'Could not configure test hook' }
    & git -C $root add VERSION .githooks/post-commit scripts/advance-version.ps1
    if ($LASTEXITCODE -ne 0) { throw 'Could not stage test files' }
    & git -C $root -c user.name='Kiwi Test' -c user.email='kiwi-test@example.invalid' commit -m test --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Test commit failed' }
    $committed = (& git -C $root show 'HEAD:VERSION' | Out-String).Trim()
    $working = [IO.File]::ReadAllText((Join-Path $root 'VERSION')).Trim()
    if ($committed -ne '1.00.001' -or $working -ne '1.00.002') { throw "Hook version mismatch: commit=$committed; working=$working" }
    Write-Output 'PASS: post-commit hook advances the next development version'
} finally {
    if (Test-Path -LiteralPath $root) {
        $resolved = (Resolve-Path -LiteralPath $root).Path
        if (!$resolved.StartsWith($tempRoot + '\kiwi-hook-test-', [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected temporary test path; cleanup cancelled' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
