$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-manage-check-' + [guid]::NewGuid().ToString('N'))
$outside = $root + '-outside'
New-Item -ItemType Directory -Path $root | Out-Null
try {
    New-Item -ItemType Directory -Path (Join-Path $root 'tools') | Out-Null
    foreach ($name in @('Kiwi.Client.exe', 'Kiwi.Tray.exe', 'start.ps1', 'tools\ffmpeg.exe')) { Set-Content -LiteralPath (Join-Path $root $name) -Value 'test' }
    $global:kiwiTestRegistryValue = 'powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "' + (Join-Path $root 'start.ps1') + '"'
    $global:kiwiTestProcesses = @()
    $global:kiwiTestConnectionFailure = $false
    function New-PSSession { param($ComputerName, $ErrorAction, $Credential) if ($global:kiwiTestConnectionFailure) { throw 'ACCESS_DENIED' }; 'mock-session' }
    function Remove-PSSession { param($Session) }
    function Invoke-Command { param($Session, $ArgumentList, $ScriptBlock) & $ScriptBlock @ArgumentList }
    function Get-ItemProperty { param($Path, $Name, $ErrorAction) [pscustomobject]@{ KiwiAgent = $global:kiwiTestRegistryValue } }
    function Remove-ItemProperty { param($Path, $Name, $ErrorAction) $global:kiwiTestRegistryValue = $null }
    function Get-WmiObject { param($ClassName, $Filter) $global:kiwiTestProcesses }
    $manager = Join-Path $PSScriptRoot 'manage-remote.ps1'
    $arguments = @{ ComputerName = 'TEST-PC'; TargetDirectory = $root }
    $status = & $manager @arguments -Action status
    if ($status -ne 'Установлен, остановлен') { throw "Unexpected stopped status: $status" }
    $global:kiwiTestProcesses = @([pscustomobject]@{ ExecutablePath = (Join-Path $root 'Kiwi.Client.exe'); ProcessId = 123; SessionId = 1 })
    $status = & $manager @arguments -Action status
    if ($status -ne 'Запущен') { throw "Unexpected running status: $status" }
    try { & $manager @arguments -Action uninstall; throw 'Running client was removed' }
    catch { if ($_.Exception.Message -notmatch 'Сначала остановите') { throw } }
    if (!(Test-Path -LiteralPath (Join-Path $root 'Kiwi.Client.exe'))) { throw 'Running client executable was removed' }
    $global:kiwiTestRegistryValue = 'different installation'
    try { & $manager @arguments -Action uninstall; throw 'Mismatched installation was removed' }
    catch { if ($_.Exception.Message -notmatch 'не совпадает') { throw } }
    $global:kiwiTestRegistryValue = '"' + (Join-Path $root 'Kiwi.Tray.exe') + '" server 12345'
    $status = & $manager @arguments -Action status
    if ($status -ne 'Запущен') { throw "Direct autostart was not recognized: $status" }
    $sessionId = Get-Random -Minimum 60000 -Maximum 65000
    $wake = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::AutoReset, ('Global\KiwiAgentWake-' + $sessionId))
    try {
        $global:kiwiTestProcesses = @([pscustomobject]@{ ExecutablePath = (Join-Path $root 'Kiwi.Client.exe'); ProcessId = 123; SessionId = $sessionId })
        $status = & $manager @arguments -Action status
        if ($wake.WaitOne(0)) { throw 'Automatic status unexpectedly woke client' }
        try { $status = & $manager @arguments -Action status -Wake } catch { throw "Agent wake failed for session ${sessionId}: $($_.Exception.Message)" }
        if ($status -ne 'Запущен' -or !$wake.WaitOne(0)) { throw 'Manual status did not wake agent' }
    } finally { $wake.Dispose() }
    $trayWake = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::AutoReset, ('Global\KiwiTrayWake-' + $sessionId))
    try {
        $global:kiwiTestProcesses = @([pscustomobject]@{ ExecutablePath = (Join-Path $root 'Kiwi.Tray.exe'); ProcessId = 124; SessionId = $sessionId })
        try { $status = & $manager @arguments -Action status -Wake } catch { throw "Tray wake failed for session ${sessionId}: $($_.Exception.Message)" }
        if ($status -ne 'Запущен' -or !$trayWake.WaitOne(0)) { throw 'Manual status did not wake tray waiting for settings' }
    } finally { $trayWake.Dispose() }
    $global:kiwiTestConnectionFailure = $true
    try { & $manager @arguments -Action status; throw 'Unavailable WinRM was accepted' }
    catch { if ($_.Exception.Message -notmatch 'Test-WSMan' -or $_.Exception.Message -notmatch 'Enable-PSRemoting' -or $_.Exception.Message -notmatch 'ACCESS_DENIED') { throw } }
    $global:kiwiTestConnectionFailure = $false
    $global:kiwiTestProcesses = @()
    Set-Content -LiteralPath (Join-Path $root 'extra.txt') -Value 'extra'
    Set-Content -LiteralPath (Join-Path $root 'tools\ffprobe.exe') -Value 'old tool'
    New-Item -ItemType Directory -Path (Join-Path $root 'extra-dir') | Out-Null
    Set-Content -LiteralPath (Join-Path $root 'extra-dir\nested.txt') -Value 'extra'
    New-Item -ItemType Directory -Path $outside | Out-Null
    Set-Content -LiteralPath (Join-Path $outside 'keep.txt') -Value 'keep'
    New-Item -ItemType Junction -Path (Join-Path $root 'link') -Target $outside | Out-Null
    $result = & $manager @arguments -Action uninstall
    if ($global:kiwiTestRegistryValue -or (Test-Path -LiteralPath $root) -or $result -notmatch 'Клиент удалён') { throw 'Uninstall did not remove autostart and client files' }
    if (!(Test-Path -LiteralPath (Join-Path $outside 'keep.txt'))) { throw 'Uninstall followed a link outside the client directory' }
    Write-Output 'PASS: legacy and direct autostart, safe uninstall and WinRM instructions (WinRM and processes mocked)'
} finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
    if (Test-Path -LiteralPath $outside) { Remove-Item -LiteralPath $outside -Recurse -Force }
}
