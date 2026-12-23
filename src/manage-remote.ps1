param(
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]{0,252}$')][string]$ComputerName,
    [Parameter(Mandatory = $true)][ValidateSet('status','start','stop','uninstall')][string]$Action,
    [string]$TargetDirectory = 'C:\ProgramData\KiwiClient',
    [switch]$Wake,
    [System.Management.Automation.PSCredential]$Credential
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$connection = @{ ComputerName = $ComputerName; ErrorAction = 'Stop' }
if ($Credential) { $connection.Credential = $Credential }
try { $session = New-PSSession @connection }
catch {
    throw "Не удалось подключиться к $ComputerName через WinRM. На сервере выполните Test-WSMan $ComputerName. На целевом компьютере запустите Windows PowerShell от администратора и выполните Enable-PSRemoting -Force; проверьте службу WinRM, сетевую доступность и правила брандмауэра (обычно TCP 5985, для HTTPS — 5986). При отказе в доступе проверьте права администратора и настройки доверия. Подробности: $($_.Exception.Message)"
}
try {
    Invoke-Command -Session $session -ArgumentList $Action, $TargetDirectory, ([bool]$Wake) -ScriptBlock {
        param($action, $targetDirectory, $wake)
        $ErrorActionPreference = 'Stop'
        if ($targetDirectory -notmatch '^[A-Za-z]:\\') { throw 'Укажите абсолютный локальный путь к папке клиента.' }
        $root = [IO.Path]::GetFullPath($targetDirectory).TrimEnd('\')
        if ($root.Length -le 3) { throw 'Нельзя использовать корень диска как папку клиента.' }
        $launcher = Join-Path $root 'start.ps1'
        $exe = Join-Path $root 'Kiwi.Client.exe'
        $tray = Join-Path $root 'Kiwi.Tray.exe'
        $ffmpeg = Join-Path $root 'tools\ffmpeg.exe'
        $run = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
        $expected = 'powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "' + $launcher + '"'
        $registered = (Get-ItemProperty -Path $run -Name 'KiwiAgent' -ErrorAction SilentlyContinue).KiwiAgent
        $directPattern = '^"' + [regex]::Escape($tray) + '" (?<host>[A-Za-z0-9][A-Za-z0-9._-]{0,252}) (?<port>[0-9]{1,5})$'
        $direct = $registered -and $registered -match $directPattern
        $directArguments = if ($direct) { $Matches.host + ' ' + $Matches.port } else { $null }
        function Get-KiwiProcesses {
            $all = @(Get-WmiObject Win32_Process -Filter "Name='Kiwi.Client.exe' OR Name='Kiwi.Tray.exe' OR Name='ffmpeg.exe'")
            if (@($all | Where-Object { !$_.ExecutablePath }).Count) { throw 'Не удалось определить пути всех процессов клиента и FFmpeg. Проверьте права администратора.' }
            @($all | Where-Object { @($exe, $tray, $ffmpeg) -contains $_.ExecutablePath })
        }
        $exists = Test-Path -LiteralPath $root
        if ($exists -and ((Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Папка установки является ссылкой; операция отменена.' }
        $owned = $exists -and ($registered -eq $expected -or $direct)
        $installed = $owned -and (Test-Path -LiteralPath $exe -PathType Leaf) -and (Test-Path -LiteralPath $tray -PathType Leaf) -and ($direct -or (Test-Path -LiteralPath $launcher -PathType Leaf)) -and (Test-Path -LiteralPath $ffmpeg -PathType Leaf)
        $processes = @(Get-KiwiProcesses)
        if ($action -eq 'status') {
            $clientProcesses = @($processes | Where-Object { $_.ExecutablePath -eq $exe -or $_.ExecutablePath -eq $tray })
            if ($wake -and $installed -and $clientProcesses.Count -gt 0) {
                foreach ($sessionId in @($clientProcesses | Select-Object -ExpandProperty SessionId -Unique)) {
                    $sent = $false
                    foreach ($eventName in @(('Global\KiwiAgentWake-' + $sessionId), ('Global\KiwiTrayWake-' + $sessionId))) {
                        try { $signal = [Threading.EventWaitHandle]::OpenExisting($eventName); try { [void]$signal.Set(); $sent = $true } finally { $signal.Close() }; break }
                        catch [Threading.WaitHandleCannotBeOpenedException] { }
                    }
                    if (!$sent) { throw 'Запущенный клиент не поддерживает пробуждение. Обновите клиент на компьютере.' }
                }
            }
            if ($installed -and $clientProcesses.Count -gt 0) { 'Запущен' }
            elseif ($installed) { 'Установлен, остановлен' }
            elseif (!$exists -and !$registered) { 'Не установлен' }
            else { 'Ошибка: установка неполная или путь не совпадает с автозапуском.' }
            if ($installed) {
                $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
                if ($version) { 'Версия: ' + $version }
            }
            return
        }
        if (!$owned) { throw 'Установка не найдена или её путь не совпадает с автозапуском. Проверьте указанную папку.' }
        if ($action -eq 'stop') {
            foreach ($process in @($processes | Where-Object { $_.ExecutablePath -eq $tray })) {
                try { $signal = [Threading.EventWaitHandle]::OpenExisting(('Global\KiwiTrayStop-' + $process.SessionId)); try { [void]$signal.Set() } finally { $signal.Close() } }
                catch [Threading.WaitHandleCannotBeOpenedException] { }
                catch { throw "Не удалось запросить остановку трея $($process.ProcessId): $($_.Exception.Message)" }
            }
            foreach ($process in @($processes | Where-Object { $_.ExecutablePath -eq $exe })) {
                try { $signal = [Threading.EventWaitHandle]::OpenExisting(('Global\KiwiAgentStop-' + $process.SessionId)); try { [void]$signal.Set() } finally { $signal.Close() } }
                catch { throw "Не удалось запросить остановку процесса $($process.ProcessId): $($_.Exception.Message)" }
            }
            $deadline = [DateTime]::UtcNow.AddSeconds(90)
            do { Start-Sleep -Milliseconds 500; $processes = @(Get-KiwiProcesses) } while ($processes.Count -gt 0 -and [DateTime]::UtcNow -lt $deadline)
            if ($processes.Count -gt 0) { throw 'Клиент или FFmpeg ещё работает. Удаление невозможно; проверьте процессы на хосте.' }
            'Клиент остановлен.'
            return
        }
        if ($action -eq 'uninstall') {
            if ($processes.Count -gt 0) { throw 'Сначала остановите клиент и дождитесь завершения всех его процессов.' }
            $allowed = @('Kiwi.Client.exe','Kiwi.Tray.exe','kiwi-package.ps1','start.ps1','tools')
            $unexpected = @(Get-ChildItem -LiteralPath $root -Force | Where-Object { $allowed -notcontains $_.Name -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) })
            $toolsDir = Join-Path $root 'tools'
            if (Test-Path -LiteralPath $toolsDir) { $unexpected += @(Get-ChildItem -LiteralPath $toolsDir -Force | Where-Object { $_.Name -ne 'ffmpeg.exe' -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) }) }
            if ($unexpected.Count -gt 0) { throw 'В папке есть посторонние файлы или ссылки. Удаление отменено; проверьте папку вручную.' }
            Remove-ItemProperty -Path $run -Name 'KiwiAgent' -ErrorAction Stop
            if (@(Get-KiwiProcesses).Count -gt 0) {
                New-ItemProperty -Path $run -Name 'KiwiAgent' -Value $registered -PropertyType String -Force | Out-Null
                throw 'Клиент запустился во время удаления. Автозапуск восстановлен; остановите клиент и повторите операцию.'
            }
            try { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction Stop }
            catch { throw "Автозапуск удалён, но папку удалить не удалось: $($_.Exception.Message)" }
            'Клиент удалён. Пользовательские данные и записи сохранены.'
            return
        }
        if (!$installed) { throw 'Установка неполная: проверьте наличие файлов клиента и FFmpeg.' }
        if ($processes.Count -gt 0) { throw 'Клиент уже запущен или его процессы ещё завершаются.' }
        $explorers = @(Get-WmiObject Win32_Process -Filter "Name='explorer.exe'" | Where-Object { $_.SessionId -ne 0 })
        $sessions = @($explorers | Select-Object -ExpandProperty SessionId -Unique)
        if ($sessions.Count -ne 1) { throw 'Для запуска нужен ровно один активный пользовательский сеанс с рабочим столом.' }
        $owner = $explorers[0].GetOwner()
        if ($owner.ReturnValue -ne 0 -or !$owner.User) { throw 'Не удалось определить пользователя рабочего стола.' }
        $user = if ($owner.Domain) { $owner.Domain + '\' + $owner.User } else { $owner.User }
        $task = 'KiwiStart-' + [guid]::NewGuid().ToString('N')
        $folder = $null
        try {
            $scheduler = New-Object -ComObject 'Schedule.Service'
            $scheduler.Connect()
            $folder = $scheduler.GetFolder('\')
            $definition = $scheduler.NewTask(0)
            $definition.Principal.UserId = $user
            $definition.Principal.LogonType = 3 # Interactive token; no password is stored.
            $definition.Principal.RunLevel = 0
            $definition.Settings.Enabled = $true
            $definition.Settings.Hidden = $true
            $definition.Settings.ExecutionTimeLimit = 'PT0S'
            $definition.Settings.DisallowStartIfOnBatteries = $false
            $definition.Settings.StopIfGoingOnBatteries = $false
            $taskAction = $definition.Actions.Create(0)
            if ($direct) { $taskAction.Path = $tray; $taskAction.Arguments = $directArguments }
            else { $taskAction.Path = 'powershell.exe'; $taskAction.Arguments = '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "' + $launcher + '"' }
            $registeredTask = $folder.RegisterTaskDefinition($task, $definition, 6, $user, $null, 3, $null)
            [void]$registeredTask.Run($null)
            $deadline = [DateTime]::UtcNow.AddSeconds(30)
            do { Start-Sleep -Milliseconds 500; $processes = @(Get-KiwiProcesses) } while (!@($processes | Where-Object { $_.ExecutablePath -eq $tray }).Count -and [DateTime]::UtcNow -lt $deadline)
            if (!@($processes | Where-Object { $_.ExecutablePath -eq $tray }).Count) { throw 'Приложение не запустилось в пользовательском сеансе. Проверьте журнал планировщика заданий на хосте.' }
            'Запуск клиента запрошен в пользовательском сеансе.'
        } finally { if ($folder) { try { $folder.DeleteTask($task, 0) } catch { } } }
    }
} finally { Remove-PSSession -Session $session }
