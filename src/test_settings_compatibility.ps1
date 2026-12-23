$ErrorActionPreference = 'Stop'
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('kiwi-compat-build-' + [guid]::NewGuid().ToString('N'))
try {
    [IO.Directory]::CreateDirectory($testRoot) | Out-Null
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $sources = @('test_settings_compatibility.cs', 'client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'client\ClientLog.cs', 'client\NetworkRetry.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    $exe = Join-Path $testRoot 'compat.exe'
    & $compiler /nologo /target:exe /main:SettingsCompatibilityTest /codepage:65001 ("/out:" + $exe) $sources
    if ($LASTEXITCODE -ne 0) { throw 'Compatibility test compilation failed' }
    & $exe
    if ($LASTEXITCODE -ne 0) { throw 'Compatibility test failed' }
} finally {
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}
