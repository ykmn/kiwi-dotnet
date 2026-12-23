$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-package-check-' + [guid]::NewGuid().ToString('N'))
$source = Join-Path $root 'source'
$target = Join-Path $root 'target'
$server = $null
function Get-TestPort {
    for ($i = 0; $i -lt 100; $i++) {
        $port = Get-Random -Minimum 49152 -Maximum 65000
        $probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $port)
        try { $probe.Start(); return $port } catch { } finally { $probe.Stop() }
    }
    throw 'No test port available'
}
New-Item -ItemType Directory -Path (Join-Path $source 'tools'), (Join-Path $target 'tools') | Out-Null
try {
    Set-Content -LiteralPath (Join-Path $source 'Kiwi.Client.exe') -Value 'client'
    Set-Content -LiteralPath (Join-Path $source 'Kiwi.Tray.exe') -Value 'tray'
    Set-Content -LiteralPath (Join-Path $source 'tools\ffmpeg.exe') -Value 'ffmpeg'
    Set-Content -LiteralPath (Join-Path $source 'tools\ffprobe.exe') -Value 'ffprobe'
    $global:kiwiToolCopies = 0
    $global:kiwiPackageTarget = $target
    $global:kiwiPackageCalls = 0
    $global:kiwiCorruptTransfer = $true
    $global:kiwiRegistered = $null
    $global:kiwiUpgrade = $false
    $global:kiwiFailRegistration = $false
    $global:kiwiSkipPreflight = $false
    $global:kiwiRemoteVersion = 5
    $global:kiwiLegacyChunks = 0
    $global:kiwiConnectionFailure = $false
    $global:kiwiRunning = $false
    $global:kiwiSignal = $null
    $global:kiwiStopped = $false
    $global:kiwiSessionId = Get-Random -Minimum 60000 -Maximum 65000
    function New-PSSession { param($ComputerName, $ErrorAction, $Credential) if ($global:kiwiConnectionFailure) { throw 'WINRM_DENIED' }; 'mock-session' }
    function Remove-PSSession { param($Session) }
    function Invoke-Command {
        param($Session, $ArgumentList, $ScriptBlock)
        $global:kiwiPackageCalls++
        if ($global:kiwiPackageCalls -eq 1) {
            if (!$global:kiwiSkipPreflight) { & $ScriptBlock @ArgumentList }
            else { return $global:kiwiRemoteVersion }
            return
        }
        if ($global:kiwiPackageCalls -eq 2) {
            $stage = Join-Path $global:kiwiPackageTarget ('.kiwi-update-' + [guid]::NewGuid().ToString('N'))
            New-Item -ItemType Directory -Path (Join-Path $stage 'tools') | Out-Null
            $unchanged = @()
            if ($global:kiwiUpgrade) {
                foreach ($relative in @('tools\ffmpeg.exe', 'tools\ffprobe.exe')) {
                    $path = Join-Path $global:kiwiPackageTarget $relative
                    if ($ArgumentList[1][$relative] -and (Test-Path -LiteralPath $path) -and (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -eq $ArgumentList[1][$relative]) { $unchanged += $relative }
                }
            }
            return [pscustomobject]@{ Root = $global:kiwiPackageTarget; Stage = $stage; Upgrade = $global:kiwiUpgrade; PreviousAutostart = $global:kiwiRegistered; UnchangedTools = $unchanged }
        }
        if ($ScriptBlock.ToString().Contains('KIWI_LEGACY_COPY')) { $global:kiwiLegacyChunks++ }
        & $ScriptBlock @ArgumentList
    }
    function Copy-Item {
        param($LiteralPath, $Destination, $ToSession)
        if ([IO.Path]::GetFileName($Destination) -in @('ffmpeg.exe', 'ffprobe.exe')) { $global:kiwiToolCopies++ }
        Microsoft.PowerShell.Management\Copy-Item -LiteralPath $LiteralPath -Destination $Destination
        if ($global:kiwiCorruptTransfer -and [IO.Path]::GetFileName($Destination) -eq 'Kiwi.Tray.exe') { Add-Content -LiteralPath $Destination -Value 'changed during transfer' }
    }
    function New-ItemProperty { param($Path, $Name, $Value, $PropertyType, [switch]$Force) if ($global:kiwiFailRegistration -and $Value -match '^".*Kiwi\.Tray\.exe"') { throw 'REGISTRATION_FAILED' }; $global:kiwiRegistered = $Value }
    function Get-ItemProperty { param($Path, $Name, $ErrorAction) [pscustomobject]@{ KiwiAgent = $global:kiwiRegistered } }
    function Remove-ItemProperty { param($Path, $Name, $ErrorAction) $global:kiwiRegistered = $null }
    function Get-WmiObject {
        param($ClassName, $Filter)
        if ($global:kiwiRunning) {
            if ($global:kiwiSignal -and $global:kiwiSignal.WaitOne(0)) { $global:kiwiRunning = $false; $global:kiwiStopped = $true }
            else { [pscustomobject]@{ ExecutablePath = (Join-Path $global:kiwiPackageTarget 'Kiwi.Client.exe'); SessionId = $global:kiwiSessionId; ProcessId = 123 } }
        }
    }
    $installer = Join-Path $PSScriptRoot 'install-remote.ps1'
    $arguments = @{ ComputerName = 'TEST-PC'; ServerHost = 'server'; ServerPort = 12345; ClientDirectory = $source }
    $global:kiwiConnectionFailure = $true
    try { & $installer @arguments; throw 'Unavailable WinRM was accepted' }
    catch { if ($_.Exception.Message -notmatch 'Test-WSMan' -or $_.Exception.Message -notmatch 'Enable-PSRemoting' -or $_.Exception.Message -notmatch 'WINRM_DENIED') { throw } }
    $global:kiwiConnectionFailure = $false
    $unusedPort = Get-TestPort
    $arguments.ServerHost = '127.0.0.1'; $arguments.ServerPort = $unusedPort
    try { & $installer @arguments; throw 'Unavailable server was accepted' }
    catch { if ($_.Exception.Message -notmatch 'Не удалось подключиться к серверу') { throw } }
    if ($global:kiwiPackageCalls -ne 1 -or (Test-Path -LiteralPath (Join-Path $target 'Kiwi.Client.exe'))) { throw 'Files were copied despite failed preflight' }
    $arguments.ServerHost = 'server'; $arguments.ServerPort = 12345
    $global:kiwiSkipPreflight = $true
    $global:kiwiPackageCalls = 0
    try { & $installer @arguments 2>$null; throw 'Changed file was accepted' }
    catch { if ($_.Exception.Message -notmatch 'Файл пакета изменился при передаче: Kiwi.Tray.exe') { throw } }
    if ($global:kiwiPackageCalls -lt 3) { throw 'Unsigned package did not reach target validation' }
    Remove-Item -LiteralPath (Join-Path $source 'Kiwi.Tray.exe')
    $global:kiwiPackageCalls = 0
    try { & $installer @arguments; throw 'Missing file was accepted' }
    catch { if ($_.Exception.Message -notmatch 'Файл пакета отсутствует или пуст: Kiwi.Tray.exe') { throw } }
    if ($global:kiwiPackageCalls -ne 0) { throw 'Connected before checking the local package' }
    Set-Content -LiteralPath (Join-Path $source 'Kiwi.Tray.exe') -Value 'tray'
    Microsoft.PowerShell.Management\Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'client\tools\ffmpeg.exe') -Destination (Join-Path $source 'tools\ffmpeg.exe') -Force
    $global:kiwiCorruptTransfer = $false
    $global:kiwiPackageCalls = 0
    $result = & $installer @arguments
    if ($result -notmatch 'Клиент установлен' -or $global:kiwiRegistered -notmatch '^".*Kiwi\.Tray\.exe" server 12345$') { throw 'Unsigned installation or direct autostart did not complete' }
    $global:kiwiUpgrade = $true
    $legacy = 'powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "' + (Join-Path $target 'start.ps1') + '"'
    $global:kiwiRegistered = $legacy
    Set-Content -LiteralPath (Join-Path $target 'start.ps1') -Value 'legacy launcher'
    $settings = Join-Path $root 'server-settings'
    New-Item -ItemType Directory -Path $settings | Out-Null
    $serverPort = Get-TestPort
    $serverDll = Join-Path $PSScriptRoot 'server\bin\Debug\net10.0\Kiwi.Server.dll'
    if (!(Test-Path -LiteralPath $serverDll)) { throw 'Build src/server/Kiwi.Server.csproj before running this test' }
    $server = Start-Process dotnet -ArgumentList @($serverDll, '127.0.0.1', $serverPort, $settings, (Join-Path $root 'recordings')) -WindowStyle Hidden -PassThru
    $ready = $false
    for ($i = 0; $i -lt 100 -and !$ready; $i++) {
        try { $c = [Net.Sockets.TcpClient]::new('127.0.0.1', $serverPort); $c.Close(); $ready = $true }
        catch { Start-Sleep -Milliseconds 100 }
    }
    if (!$ready) { throw 'Test server did not start' }
    $arguments.ServerHost = '127.0.0.1'; $arguments.ServerPort = $serverPort
    $global:kiwiSkipPreflight = $false; $global:kiwiPackageCalls = 0
    try { & $installer @arguments; throw 'Missing server settings were accepted' }
    catch { if ($_.Exception.Message -notmatch 'не вернул настройки' -or $_.Exception.Message -notmatch 'KIWI/1 ERROR') { throw } }
    if ($global:kiwiPackageCalls -ne 1) { throw 'Installation continued without server settings' }
    Set-Content -LiteralPath (Join-Path $settings ($env:COMPUTERNAME + '.txt')) -Value 'KIWI/1 SETTINGS 1 1 2000000 600 0 50'
    $global:kiwiPackageCalls = 0
    Set-Content -LiteralPath (Join-Path $source 'Kiwi.Client.exe') -Value 'client-updated'
    $global:kiwiFailRegistration = $true
    try { & $installer @arguments 2>$null; throw 'Failed autostart was accepted' }
    catch { if ($_.Exception.Message -notmatch 'REGISTRATION_FAILED') { throw }; $updateError = $_.Exception.Message }
    if ((Get-Content -Raw (Join-Path $target 'Kiwi.Client.exe')).Trim() -ne 'client' -or $global:kiwiRegistered -ne $legacy) { throw ('Failed update did not restore files and autostart: ' + (Get-Content -Raw (Join-Path $target 'Kiwi.Client.exe')).Trim() + ' / ' + $global:kiwiRegistered + ' / ' + $updateError) }
    $global:kiwiFailRegistration = $false
    $global:kiwiPackageCalls = 0
    $global:kiwiRunning = $true
    try { & $installer @arguments 2>$null; throw 'Running client without stop signal was accepted' }
    catch { if ($_.Exception.Message -notmatch 'Не удалось штатно остановить процесс') { throw } }
    if ((Get-Content -Raw (Join-Path $target 'Kiwi.Client.exe')).Trim() -ne 'client' -or $global:kiwiRegistered -ne $legacy) { throw 'Files or autostart changed before the client stopped' }
    $global:kiwiSignal = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::AutoReset, ('Global\KiwiAgentStop-' + $global:kiwiSessionId))
    $global:kiwiPackageCalls = 0
    $copiesBeforeUpgrade = $global:kiwiToolCopies
    $result = & $installer @arguments
    if (!$global:kiwiStopped -or $result -notmatch 'Клиент обновлён' -or $global:kiwiPackageCalls -ne 3 -or (Get-Content -Raw (Join-Path $target 'Kiwi.Client.exe')).Trim() -ne 'client-updated') { throw 'Client was not stopped or repeated installation failed' }
    if ($global:kiwiToolCopies -ne $copiesBeforeUpgrade) { throw 'Unchanged ffmpeg was copied during update' }
    $global:kiwiSignal.Dispose(); $global:kiwiSignal = $null
    Set-Content -LiteralPath (Join-Path $source 'tools\ffprobe.exe') -Value 'ffprobE'
    $global:kiwiPackageCalls = 0
    $copiesBeforeUpgrade = $global:kiwiToolCopies
    $result = & $installer @arguments
    if ($global:kiwiToolCopies -ne $copiesBeforeUpgrade -or (Test-Path -LiteralPath (Join-Path $target 'tools\ffprobe.exe'))) { throw 'Unneeded ffprobe was copied' }
    if ($global:kiwiRegistered -notmatch '^".*Kiwi\.Tray\.exe" 127\.0\.0\.1 \d+$') { throw 'Updated autostart still launches PowerShell' }
    $global:kiwiSkipPreflight = $true; $global:kiwiRemoteVersion = 2; $global:kiwiPackageCalls = 0
    [IO.File]::WriteAllBytes((Join-Path $source 'Kiwi.Client.exe'), (New-Object byte[] 150000))
    Set-Content -LiteralPath (Join-Path $source 'tools\ffmpeg.exe') -Value 'not-an-executable'
    try { & $installer @arguments 2>$null; throw 'Invalid FFmpeg was accepted' }
    catch { if ($_.Exception.Message -match 'Файл пакета изменился' -or $_.Exception.Message -eq 'Invalid FFmpeg was accepted') { throw } }
    if ($global:kiwiLegacyChunks -lt 5 -or (Get-Content -Raw (Join-Path $target 'Kiwi.Client.exe')).Trim() -ne 'client-updated') { throw 'PowerShell 2 chunk transfer or preservation of existing files failed' }
    Write-Output 'PASS: preflight, unsigned installation, repeat update and transfer validation (WinRM and registry mocked)'
} finally {
    if ($global:kiwiSignal) { $global:kiwiSignal.Dispose(); $global:kiwiSignal = $null }
    if ($server -and !$server.HasExited) { Stop-Process -Id $server.Id -Force; $server.WaitForExit() }
    Remove-Item -LiteralPath $root -Recurse -Force
}
