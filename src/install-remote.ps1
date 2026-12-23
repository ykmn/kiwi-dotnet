param(
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]{0,252}$')][string]$ComputerName,
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]{0,252}$')][string]$ServerHost,
    [Parameter(Mandatory = $true)][ValidateRange(1, 65535)][int]$ServerPort,
    [Parameter(Mandatory = $true)][string]$ClientDirectory,
    [string]$TargetDirectory = 'C:\ProgramData\KiwiClient',
    [switch]$ReportProgress,
    [System.Management.Automation.PSCredential]$Credential
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
function Send-Progress([int]$percent, [string]$message) {
    if ($ReportProgress) { [Console]::Out.WriteLine("KIWI-PROGRESS|$percent|$message") }
}
function Copy-LegacyFile($session, [string]$sourcePath, [string]$destination, [int]$startPercent, [int]$endPercent) {
    $stream = [IO.File]::OpenRead($sourcePath)
    try {
        $buffer = New-Object byte[] 65536
        [long]$offset = 0
        $lastPercent = -1
        while (($count = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $encoded = [Convert]::ToBase64String($buffer, 0, $count)
            Invoke-Command -Session $session -ArgumentList $destination, $offset, $encoded -ScriptBlock {
                param($path, $position, $data)
                # KIWI_LEGACY_COPY: bounded chunks fit the older WinRM envelope.
                $bytes = [Convert]::FromBase64String($data)
                $mode = if ($position -eq 0) { [IO.FileMode]::CreateNew } else { [IO.FileMode]::Open }
                $file = New-Object IO.FileStream($path, $mode, [IO.FileAccess]::Write, [IO.FileShare]::None)
                try { [void]$file.Seek($position, [IO.SeekOrigin]::Begin); $file.Write($bytes, 0, $bytes.Length) } finally { $file.Close() }
            }
            $offset += $count
            $percent = $startPercent + [int](($endPercent - $startPercent) * $offset / $stream.Length)
            if ($percent -gt $lastPercent) { Send-Progress $percent "Передача файла $([IO.Path]::GetFileName($sourcePath)): $offset из $($stream.Length) байт."; $lastPercent = $percent }
        }
    } finally { $stream.Close() }
}
Send-Progress 5 'Проверка файлов клиентского пакета.'
$source = (Resolve-Path -LiteralPath $ClientDirectory).Path
$files = @('Kiwi.Client.exe', 'Kiwi.Tray.exe', 'tools\ffmpeg.exe')
$hashes = @{}
foreach ($relative in $files) {
    $item = Join-Path $source $relative
    if (!(Test-Path -LiteralPath $item -PathType Leaf) -or (Get-Item -LiteralPath $item).Length -eq 0) { throw "Файл пакета отсутствует или пуст: $relative" }
    $hashes[$relative] = (Get-FileHash -LiteralPath $item -Algorithm SHA256).Hash
}
$session = $null
$installedRoot = $null
$stageRoot = $null
try {
    $connection = @{ ComputerName = $ComputerName; ErrorAction = 'Stop' }
    if ($Credential) { $connection.Credential = $Credential }
    Send-Progress 15 "Подключение к $ComputerName через WinRM."
    try { $session = New-PSSession @connection }
    catch {
        throw "Не удалось подключиться к $ComputerName через WinRM. На сервере выполните Test-WSMan $ComputerName. На целевом компьютере запустите Windows PowerShell от администратора и выполните Enable-PSRemoting -Force; проверьте службу WinRM, сетевую доступность и правила брандмауэра (обычно TCP 5985, для HTTPS — 5986). При отказе в доступе проверьте права администратора и настройки доверия. Подробности: $($_.Exception.Message)"
    }
    Send-Progress 25 "Проверка соединения с сервером ${ServerHost}:${ServerPort} и настроек компьютера."
    $remotePSVersion = Invoke-Command -Session $session -ArgumentList $ServerHost, $ServerPort -ScriptBlock {
        param($hostName, $port)
        $client = New-Object Net.Sockets.TcpClient
        try {
            try {
                $pending = $client.BeginConnect($hostName, $port, $null, $null)
                try {
                    if (!$pending.AsyncWaitHandle.WaitOne(5000, $false)) { throw 'Превышено время ожидания подключения.' }
                    $client.EndConnect($pending)
                } finally { $pending.AsyncWaitHandle.Close() }
            } catch { throw "Не удалось подключиться к серверу ${hostName}:${port} с компьютера $env:COMPUTERNAME. Проверьте запуск сервера, адрес, порт и брандмауэр. $($_.Exception.Message)" }
            $client.ReceiveTimeout = 5000
            $client.SendTimeout = 5000
            $stream = $client.GetStream()
            $request = [Text.Encoding]::ASCII.GetBytes("KIWI/1 GET $env:COMPUTERNAME`n")
            $stream.Write($request, 0, $request.Length)
            $response = New-Object Text.StringBuilder
            while ($response.Length -lt 256) {
                $value = $stream.ReadByte()
                if ($value -eq -1 -or $value -eq 10) { break }
                [void]$response.Append([char]$value)
            }
            if ($value -ne 10 -or $response.ToString().TrimEnd("`r") -notmatch '^KIWI/1 SETTINGS [0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12} [0-9.]+ [0-9]+ [0-9]+ [01]( (100|[1-9][0-9]?))?$') {
                $reply = $response.ToString().TrimEnd("`r")
                if (!$reply) { $reply = '(пустой ответ)' }
                throw "Сервер ${hostName}:${port} не вернул настройки для $env:COMPUTERNAME. Ответ сервера: $reply. Проверьте файл $env:COMPUTERNAME.txt в папке настроек на вкладке «Компьютеры», запущенный сервер и его версию. Для масштаба менее 100% требуется обновлённый сервер."
            }
            $PSVersionTable.PSVersion.Major
        } finally { $client.Close() }
    }
    Send-Progress 35 'Проверка прав, системы и папки на хосте.'
    $prepared = Invoke-Command -Session $session -ArgumentList $TargetDirectory, $hashes -ScriptBlock {
        param($targetDirectory, $expectedHashes)
        $ErrorActionPreference = 'Stop'
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        if (!(New-Object Security.Principal.WindowsPrincipal($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'На хосте требуется сеанс с правами администратора.' }
        if ($PSVersionTable.PSVersion.Major -lt 2) { throw 'На хосте требуется Windows PowerShell версии 2 или новее.' }
        if (![IO.Directory].GetMethod('CreateDirectory', [Type[]]@([string], [Security.AccessControl.DirectorySecurity]))) { throw 'На хосте требуется Windows PowerShell с .NET Framework.' }
        if ([IntPtr]::Size -ne 8 -and $env:PROCESSOR_ARCHITEW6432 -notmatch '^(AMD64|ARM64)$') { throw 'На хосте требуется 64-разрядная Windows.' }
        $release = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue).Release
        if (!$release -or $release -lt 378389) { throw 'На хосте требуется .NET Framework 4.5 или новее.' }
        if ($targetDirectory -notmatch '^[A-Za-z]:\\' -or $targetDirectory.IndexOfAny([IO.Path]::GetInvalidPathChars()) -ge 0) { throw 'Укажите абсолютный локальный путь к папке установки.' }
        $root = [IO.Path]::GetFullPath($targetDirectory).TrimEnd('\')
        if ($root.Length -le 3 -or $root -match '^[A-Za-z]:$') { throw 'Нельзя использовать корень диска как папку установки.' }
        $existing = (Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'KiwiAgent' -ErrorAction SilentlyContinue).KiwiAgent
        $legacy = 'powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "' + (Join-Path $root 'start.ps1') + '"'
        $trayPattern = '^"' + [regex]::Escape((Join-Path $root 'Kiwi.Tray.exe')) + '" [A-Za-z0-9][A-Za-z0-9._-]{0,252} [0-9]{1,5}$'
        $upgrade = $false
        if ($existing) {
            if ($existing -ne $legacy -and $existing -notmatch $trayPattern) { throw 'Автозапуск KiwiAgent относится к другой папке или имеет неизвестный формат. Проверьте путь установки.' }
            if (!(Test-Path -LiteralPath $root -PathType Container)) { throw 'Автозапуск существует, но папка клиента отсутствует. Проверьте установку вручную.' }
            if ((Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Папка клиента является ссылкой; обновление отменено.' }
            foreach ($relative in @('Kiwi.Client.exe','Kiwi.Tray.exe','tools\ffmpeg.exe')) {
                if (!(Test-Path -LiteralPath (Join-Path $root $relative) -PathType Leaf)) { throw "Установка неполная, отсутствует $relative. Проверьте её перед обновлением." }
                if ((Get-Item -LiteralPath (Join-Path $root $relative) -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Файл $relative является ссылкой; обновление отменено." }
            }
            if ((Get-Item -LiteralPath (Join-Path $root 'tools') -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Папка tools является ссылкой; обновление отменено.' }
            $upgrade = $true
        } else {
            if (Test-Path -LiteralPath $root) { throw "Папка установки уже существует, но автозапуск не найден: $root. Проверьте оставшиеся файлы вручную." }
            $security = New-Object System.Security.AccessControl.DirectorySecurity
            $security.SetAccessRuleProtection($true, $false)
            $inherit = [Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit'
            $propagation = [Security.AccessControl.PropagationFlags]::None
            $allow = [Security.AccessControl.AccessControlType]::Allow
            foreach ($sid in @('S-1-5-18', 'S-1-5-32-544')) {
                $rule = New-Object Security.AccessControl.FileSystemAccessRule((New-Object Security.Principal.SecurityIdentifier($sid)), 'FullControl', $inherit, $propagation, $allow)
                $security.AddAccessRule($rule)
            }
            $rule = New-Object Security.AccessControl.FileSystemAccessRule((New-Object Security.Principal.SecurityIdentifier('S-1-5-32-545')), 'ReadAndExecute', $inherit, $propagation, $allow)
            $security.AddAccessRule($rule)
            [void][IO.Directory]::CreateDirectory($root, $security)
            [void][IO.Directory]::CreateDirectory((Join-Path $root 'tools'))
        }
        $stage = Join-Path $root ('.kiwi-update-' + [guid]::NewGuid().ToString('N'))
        [void][IO.Directory]::CreateDirectory((Join-Path $stage 'tools'))
        $unchanged = @()
        if ($upgrade) {
            foreach ($relative in @('tools\ffmpeg.exe')) {
                $path = Join-Path $root $relative
                if (!$expectedHashes[$relative] -or !(Test-Path -LiteralPath $path -PathType Leaf)) { continue }
                if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Файл $relative является ссылкой; обновление отменено." }
                $hasher = [Security.Cryptography.SHA256]::Create()
                $file = [IO.File]::OpenRead($path)
                try { $hash = [BitConverter]::ToString($hasher.ComputeHash($file)).Replace('-', '') } finally { $file.Close(); $hasher.Clear() }
                if ($hash -eq $expectedHashes[$relative]) { $unchanged += $relative }
            }
        }
        New-Object PSObject -Property @{ Root = $root; Stage = $stage; Upgrade = $upgrade; PreviousAutostart = $existing; UnchangedTools = $unchanged }
    }
    $installedRoot = $prepared.Root
    $stageRoot = $prepared.Stage
    Send-Progress 45 'Копирование клиента.'
    if ($remotePSVersion -lt 5) { Copy-LegacyFile $session (Join-Path $source 'Kiwi.Client.exe') (Join-Path $stageRoot 'Kiwi.Client.exe') 45 51 }
    else { Copy-Item -LiteralPath (Join-Path $source 'Kiwi.Client.exe') -Destination (Join-Path $stageRoot 'Kiwi.Client.exe') -ToSession $session }
    Send-Progress 52 'Копирование приложения для трея.'
    if ($remotePSVersion -lt 5) { Copy-LegacyFile $session (Join-Path $source 'Kiwi.Tray.exe') (Join-Path $stageRoot 'Kiwi.Tray.exe') 52 59 }
    else { Copy-Item -LiteralPath (Join-Path $source 'Kiwi.Tray.exe') -Destination (Join-Path $stageRoot 'Kiwi.Tray.exe') -ToSession $session }
    foreach ($relative in @('tools\ffmpeg.exe')) {
        if (!$hashes[$relative]) { continue }
        if (@($prepared.UnchangedTools) -contains $relative) { Send-Progress 70 "Файл $relative не изменился; копирование пропущено."; continue }
        Send-Progress 60 "Копирование $relative; это может занять несколько минут."
        if ($remotePSVersion -lt 5) { Copy-LegacyFile $session (Join-Path $source $relative) (Join-Path $stageRoot $relative) 60 79 }
        else { Copy-Item -LiteralPath (Join-Path $source $relative) -Destination (Join-Path $stageRoot $relative) -ToSession $session }
    }
    Send-Progress 80 'Проверка файлов и FFmpeg; при обновлении ожидается штатная остановка клиента.'
    Invoke-Command -Session $session -ArgumentList $installedRoot, $stageRoot, $ServerHost, $ServerPort, $hashes, $prepared.Upgrade, $prepared.PreviousAutostart, $prepared.UnchangedTools -ScriptBlock {
        param($root, $stage, $hostName, $port, $expectedHashes, $upgrade, $previousAutostart, $unchangedTools)
        $ErrorActionPreference = 'Stop'
        function Get-TargetHash([string]$path) {
            $hasher = [Security.Cryptography.SHA256]::Create()
            $file = [IO.File]::OpenRead($path)
            try { [BitConverter]::ToString($hasher.ComputeHash($file)).Replace('-', '') } finally { $file.Close(); $hasher.Clear() }
        }
        foreach ($relative in $expectedHashes.Keys) {
            $path = if (@($unchangedTools) -contains $relative) { Join-Path $root $relative } else { Join-Path $stage $relative }
            if (!$expectedHashes[$relative] -or $expectedHashes[$relative] -ne (Get-TargetHash $path)) { throw "Файл пакета изменился при передаче: $relative" }
        }
        $ffmpeg = if (@($unchangedTools) -contains 'tools\ffmpeg.exe') { Join-Path $root 'tools\ffmpeg.exe' } else { Join-Path $stage 'tools\ffmpeg.exe' }
        $devices = (& $ffmpeg -hide_banner -devices 2>&1 | Out-String)
        if ($LASTEXITCODE -ne 0 -or $devices -notmatch '\bgdigrab\b') { throw 'FFmpeg не запускается на хосте или не поддерживает gdigrab.' }
        $encoders = (& $ffmpeg -hide_banner -encoders 2>&1 | Out-String)
        if ($LASTEXITCODE -ne 0 -or $encoders -notmatch '\blibx264\b') { throw 'В FFmpeg отсутствует кодировщик libx264.' }
        $run = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
        $exe = Join-Path $root 'Kiwi.Client.exe'
        $tray = Join-Path $root 'Kiwi.Tray.exe'
        $installedFfmpeg = Join-Path $root 'tools\ffmpeg.exe'
        function Get-ClientProcesses {
            $all = @(Get-WmiObject Win32_Process -Filter "Name='Kiwi.Client.exe' OR Name='Kiwi.Tray.exe' OR Name='ffmpeg.exe'")
            if (@($all | Where-Object { !$_.ExecutablePath }).Count) { throw 'Не удалось определить пути всех процессов клиента и FFmpeg; обновление отменено.' }
            @($all | Where-Object { @($exe, $tray, $installedFfmpeg) -contains $_.ExecutablePath })
        }
        if ($upgrade) {
            $processes = @(Get-ClientProcesses)
            foreach ($process in @($processes | Where-Object { $_.ExecutablePath -eq $exe })) {
                try { $signal = [Threading.EventWaitHandle]::OpenExisting(('Global\KiwiAgentStop-' + $process.SessionId)); try { [void]$signal.Set() } finally { $signal.Close() } }
                catch { throw "Не удалось штатно остановить процесс $($process.ProcessId): $($_.Exception.Message)" }
            }
            $deadline = [DateTime]::UtcNow.AddSeconds(90)
            while (@(Get-ClientProcesses).Count -gt 0 -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 500 }
            if (@(Get-ClientProcesses).Count -gt 0) { throw 'Клиент или FFmpeg ещё работает. Закройте окно ошибки клиента или остановите клиент и повторите обновление.' }
        }
        $changed = New-Object System.Collections.ArrayList
        $disabledAutostart = $false
        try {
            if ($upgrade) {
                $current = (Get-ItemProperty -Path $run -Name 'KiwiAgent' -ErrorAction SilentlyContinue).KiwiAgent
                if ($current -ne $previousAutostart) { throw 'Автозапуск изменился во время установки; обновление отменено.' }
                Remove-ItemProperty -Path $run -Name 'KiwiAgent' -ErrorAction Stop
                $disabledAutostart = $true
                if (@(Get-ClientProcesses).Count -gt 0) { throw 'Клиент запустился во время обновления; повторите операцию.' }
            }
            $index = 0
            foreach ($relative in $expectedHashes.Keys) {
                if (@($unchangedTools) -contains $relative) { continue }
                $from = Join-Path $stage $relative
                $to = Join-Path $root $relative
                $backup = Join-Path $stage ('backup-' + $index)
                $existed = Test-Path -LiteralPath $to -PathType Leaf
                if ($existed) { [IO.File]::Replace($from, $to, $backup) } else { [IO.File]::Move($from, $to) }
                [void]$changed.Add((New-Object PSObject -Property @{ Destination = $to; Backup = if ($existed) { $backup } else { $null } }))
                $index++
            }
            $command = '"' + $tray + '" ' + $hostName + ' ' + $port
            New-ItemProperty -Path $run -Name 'KiwiAgent' -Value $command -PropertyType String -Force | Out-Null
        } catch {
            $problem = $_.Exception.Message
            $rollbackErrors = @()
            for ($i = $changed.Count - 1; $i -ge 0; $i--) {
                try {
                    if ($changed[$i].Backup) { [IO.File]::Replace($changed[$i].Backup, $changed[$i].Destination, (Join-Path $stage ('rollback-' + $i))) }
                    elseif (Test-Path -LiteralPath $changed[$i].Destination) { [IO.File]::Delete($changed[$i].Destination) }
                } catch { $rollbackErrors += $_.Exception.Message }
            }
            if ($disabledAutostart) { try { New-ItemProperty -Path $run -Name 'KiwiAgent' -Value $previousAutostart -PropertyType String -Force | Out-Null } catch { $rollbackErrors += $_.Exception.Message } }
            if ($rollbackErrors.Count) { throw "Обновление не завершено: $problem. Не удалось полностью восстановить прежние файлы; резервные копии сохранены в $stage. $($rollbackErrors -join '; ')" }
            throw "Установка не завершена: $problem. Прежние файлы и автозапуск восстановлены, если они существовали."
        }
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction Stop
        if ($upgrade) { Write-Output "Клиент обновлён в $root и остановлен. Нажмите «Запустить клиент» или дождитесь входа пользователя." }
        else { Write-Output "Клиент установлен в $root. Автозапуск сработает при следующем входе пользователя." }
    }
    Send-Progress 100 'Установка завершена.'
} catch {
    $failure = $_
    if ($session -and $stageRoot -and $failure.Exception.Message -notmatch 'резервные копии сохранены') {
        try {
            Invoke-Command -Session $session -ArgumentList $installedRoot, $stageRoot -ScriptBlock {
                param($root, $stage)
                $expectedPrefix = [IO.Path]::GetFullPath($root).TrimEnd('\') + '\.kiwi-update-'
                $full = [IO.Path]::GetFullPath($stage)
                if ($full.StartsWith($expectedPrefix, [StringComparison]::OrdinalIgnoreCase) -and $full.Substring($expectedPrefix.Length) -match '^[0-9a-f]{32}$' -and (Test-Path -LiteralPath $full -PathType Container)) {
                    if ((Get-Item -LiteralPath $full -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { return }
                    if (@(Get-ChildItem -LiteralPath $full -Filter 'backup-*' -Force).Count -eq 0) { Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction Stop }
                }
            }
        } catch { }
    }
    if ($installedRoot) { Write-Error "Установка не завершена. В $installedRoot могли остаться файлы; проверьте папку и автозапуск перед повторной попыткой. $($failure.Exception.Message)" -ErrorAction Continue }
    throw $failure
} finally {
    if ($session) { Remove-PSSession -Session $session }
}
