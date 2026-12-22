param([Parameter(Mandatory = $true)][string]$ComputerName)
$ErrorActionPreference = 'Stop'
$installer = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path (Join-Path $PSScriptRoot 'install-remote.ps1'))))
$manager = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path (Join-Path $PSScriptRoot 'manage-remote.ps1'))))
$worker = @'
$ErrorActionPreference = 'Stop'
try {
    if ($PSVersionTable.PSVersion.Major -ne 2) { throw 'PowerShell 2 was not selected' }
    if ([IntPtr]::Size -ne 8 -and $env:PROCESSOR_ARCHITEW6432 -notmatch '^(AMD64|ARM64)$') { throw '64-bit Windows detection failed' }
    foreach ($data in @('__INSTALLER__', '__MANAGER__')) {
        $text = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($data)).TrimStart([char]0xFEFF)
        [void][ScriptBlock]::Create($text)
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { if ($sha.ComputeHash([byte[]](1,2,3)).Length -ne 32) { throw 'SHA-256 unavailable' } } finally { $sha.Clear() }
    if (![IO.Directory].GetMethod('CreateDirectory', [Type[]]@([string], [Security.AccessControl.DirectorySecurity]))) { throw 'Secure directory creation unavailable' }
    $probe = Join-Path ([IO.Path]::GetTempPath()) ('kiwi-ps2-' + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        $file = New-Object IO.FileStream($probe, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $bytes = [Convert]::FromBase64String('AQID'); $file.Write($bytes, 0, $bytes.Length) } finally { $file.Close() }
        if (([IO.File]::ReadAllBytes($probe)).Length -ne 3) { throw 'Chunk transfer API unavailable' }
    } finally { if ([IO.File]::Exists($probe)) { [IO.File]::Delete($probe) } }
    Write-Output 'PASS: PowerShell 2 parser, hash and secure directory API'
    exit 0
} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
'@
$worker = $worker.Replace('__INSTALLER__', $installer).Replace('__MANAGER__', $manager)
Invoke-Command -ComputerName $ComputerName -ArgumentList $worker -ScriptBlock {
    param($source)
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $start.Arguments = '-Version 2 -NoProfile -NonInteractive -Command -'
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true; $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.ReadToEndAsync(); $errors = $process.StandardError.ReadToEndAsync()
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($source))
        $process.StandardInput.WriteLine("Invoke-Expression ([Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('$encoded')))"); $process.StandardInput.Close()
        if (!$process.WaitForExit(30000)) { $process.Kill(); throw 'PowerShell 2 parser timed out' }
        if ($process.ExitCode -ne 0 -or $output.Result -notmatch 'PASS: PowerShell 2') { throw ('PowerShell 2 validation failed: ' + $errors.Result + $output.Result) }
        $output.Result.Trim()
    } finally { $process.Dispose() }
}
