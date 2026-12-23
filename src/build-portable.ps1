param([string]$Destination = (Join-Path $PSScriptRoot '..\artifacts\server-ui'))
$ErrorActionPreference = 'Stop'
$version = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '..\VERSION')).Trim()
if ($version -notmatch '^\d+\.\d{2}\.\d{3}$') { throw 'VERSION must use X.YY.ZZZ format' }
$destinationPath = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $destinationPath) {
    if (!(Test-Path -LiteralPath (Join-Path $destinationPath 'Kiwi.Server.UI.exe') -PathType Leaf)) { throw "Existing destination is not a Kiwi package: $destinationPath" }
    if ((Get-Item -LiteralPath $destinationPath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Package directory cannot be a symbolic link.' }
    $buildPath = $destinationPath + '.build-' + [guid]::NewGuid().ToString('N')
    $backupPath = $buildPath + '.backup'
    & $PSCommandPath -Destination $buildPath
    if (!(Test-Path -LiteralPath (Join-Path $buildPath 'Kiwi.Server.UI.exe') -PathType Leaf)) { throw "Staged package was not built: $buildPath" }
    $prefix = $destinationPath.TrimEnd('\') + '\'
    $skipServer = $false
    foreach ($process in Get-Process -Name 'Kiwi.Server.UI', 'Kiwi.Server', 'Kiwi.Client', 'Kiwi.Tray' -ErrorAction SilentlyContinue) {
        $processPath = try { $process.Path } catch { $null }
        if ($processPath -and $processPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            if ($process.ProcessName -eq 'Kiwi.Server' -and [String]::Equals($processPath, (Join-Path $destinationPath 'server\Kiwi.Server.exe'), [StringComparison]::OrdinalIgnoreCase)) {
                $skipServer = $true
            } else {
                throw "Закройте приложение и остановите клиент из $destinationPath перед обновлением сборки. Готовая промежуточная сборка: $buildPath"
            }
        }
    }
    $files = @(Get-ChildItem -LiteralPath $buildPath -File -Recurse)
    if ($skipServer) {
        foreach ($file in $files) {
            $relative = $file.FullName.Substring($buildPath.TrimEnd('\').Length + 1)
            if (!$relative.StartsWith('server\', [StringComparison]::OrdinalIgnoreCase)) { continue }
            $existing = Join-Path $destinationPath $relative
            if (!(Test-Path -LiteralPath $existing -PathType Leaf) -or (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $existing -Algorithm SHA256).Hash) {
                throw "Файлы сервера изменились. Остановите сервер из $destinationPath перед обновлением сборки. Готовая промежуточная сборка: $buildPath"
            }
        }
        Write-Output 'Работающий сервер не изменился и будет сохранён без перезапуска.'
    }
    $changed = New-Object System.Collections.Generic.List[object]
    try {
        foreach ($file in $files) {
            $relative = $file.FullName.Substring($buildPath.TrimEnd('\').Length + 1)
            if ($relative -eq 'settings' -or $relative.StartsWith('settings\', [StringComparison]::OrdinalIgnoreCase)) { continue }
            if ($skipServer -and $relative.StartsWith('server\', [StringComparison]::OrdinalIgnoreCase)) { continue }
            $target = Join-Path $destinationPath $relative
            $parent = Split-Path -Parent $target
            $current = $destinationPath
            $relativeParent = $parent.Substring($destinationPath.TrimEnd('\').Length).TrimStart('\')
            if ($relativeParent) {
                foreach ($part in $relativeParent.Split('\')) {
                    $current = Join-Path $current $part
                    if (Test-Path -LiteralPath $current) {
                        if ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Ссылка в папке приложения: $current" }
                    } else { New-Item -ItemType Directory -Path $current | Out-Null }
                }
            }
            $temp = $target + '.kiwi-new-' + [guid]::NewGuid().ToString('N')
            try {
                [IO.File]::Copy($file.FullName, $temp)
                if (Test-Path -LiteralPath $target) {
                    if ((Get-Item -LiteralPath $target -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Ссылка вместо файла приложения: $target" }
                    $backup = Join-Path $backupPath $relative
                    [IO.Directory]::CreateDirectory((Split-Path -Parent $backup)) | Out-Null
                    [IO.File]::Replace($temp, $target, $backup)
                    $changed.Add(@{ Target = $target; Backup = $backup })
                } else {
                    [IO.File]::Move($temp, $target)
                    $changed.Add(@{ Target = $target; Backup = $null })
                }
            } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
        }
    } catch {
        $failure = $_
        $rollbackErrors = @()
        for ($i = $changed.Count - 1; $i -ge 0; $i--) {
            try {
                $entry = $changed[$i]
                if ($entry.Backup) { [IO.File]::Replace($entry.Backup, $entry.Target, $null) }
                else { [IO.File]::Delete($entry.Target) }
            } catch { $rollbackErrors += $_.Exception.Message }
        }
        if ($rollbackErrors.Count) { throw "Не удалось обновить сборку: $failure. Не все файлы восстановлены; резервные копии: $backupPath. $($rollbackErrors -join '; ')" }
        throw "Не удалось обновить сборку; прежние файлы восстановлены: $failure. Промежуточная сборка: $buildPath"
    }
    foreach ($generatedPath in @($backupPath, $buildPath)) {
        if (Test-Path -LiteralPath $generatedPath) {
            $resolved = (Resolve-Path -LiteralPath $generatedPath).Path
            if ($resolved -ne $generatedPath -or !$resolved.StartsWith($destinationPath + '.build-', [StringComparison]::OrdinalIgnoreCase)) { throw "Unexpected temporary path: $resolved" }
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
    Write-Output "Updated package: $destinationPath (settings and recordings preserved)"
    return
}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$ffmpeg = Join-Path $PSScriptRoot 'client\tools\ffmpeg.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'Framework C# compiler not found' }
if (!(Test-Path -LiteralPath $ffmpeg)) { throw 'client\tools\ffmpeg.exe is required' }
New-Item -ItemType Directory -Path $destinationPath | Out-Null
$serverPath = Join-Path $destinationPath 'server'
$uiPath = $destinationPath
$clientPath = Join-Path $destinationPath 'client'
New-Item -ItemType Directory -Path $clientPath | Out-Null
& dotnet publish (Join-Path $PSScriptRoot 'server\Kiwi.Server.csproj') -c Release -r win-x64 --self-contained true -o $serverPath
if ($LASTEXITCODE -ne 0) { throw 'Server publication failed; package is incomplete' }
& dotnet publish (Join-Path $PSScriptRoot 'server-ui\Kiwi.Server.UI.csproj') -c Release -r win-x64 --self-contained true -o $uiPath
if ($LASTEXITCODE -ne 0) { throw 'UI publication failed; package is incomplete' }
# Keep the requested runtime satellite languages; English is built into the assemblies.
foreach ($locale in @('cs', 'it', 'ja', 'ko', 'pl', 'pt-BR', 'tr', 'zh-Hans', 'zh-Hant')) {
    foreach ($base in @($uiPath, $serverPath)) {
        $localePath = Join-Path $base $locale
        if (Test-Path -LiteralPath $localePath -PathType Container) { Remove-Item -LiteralPath $localePath -Recurse -Force }
    }
}
New-Item -ItemType Directory -Path (Join-Path $destinationPath 'settings') | Out-Null
$sources = @('client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'client\ClientLog.cs', 'client\NetworkRetry.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$versionSource = Join-Path $clientPath 'Kiwi.VersionInfo.g.cs'
[IO.File]::WriteAllText($versionSource, ('[assembly: System.Reflection.AssemblyInformationalVersion("' + $version + '")]'), [Text.Encoding]::ASCII)
& $compiler /nologo /target:exe /platform:x64 /codepage:65001 ("/win32icon:" + (Join-Path $PSScriptRoot '..\icons\kiwi.ico')) ("/out:" + (Join-Path $clientPath 'Kiwi.Client.exe')) $sources $versionSource
if ($LASTEXITCODE -ne 0) { throw 'Client compilation failed; package is incomplete' }
& $compiler /nologo /target:winexe /platform:x64 /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll ("/win32icon:" + (Join-Path $PSScriptRoot '..\icons\kiwi.ico')) ("/out:" + (Join-Path $clientPath 'Kiwi.Tray.exe')) (Join-Path $PSScriptRoot 'client\Tray.cs') (Join-Path $PSScriptRoot 'client\ClientLog.cs') (Join-Path $PSScriptRoot 'client\NetworkRetry.cs') (Join-Path $PSScriptRoot 'Settings.cs') $versionSource
if ($LASTEXITCODE -ne 0) { throw 'Tray compilation failed; package is incomplete' }
Remove-Item -LiteralPath $versionSource -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\VERSION') -Destination $destinationPath
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\CHANGELOG.md') -Destination $destinationPath
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'client\tools') -Destination $clientPath -Recurse
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'client\test-recording.ps1') -Destination $clientPath
$deploymentPath = Join-Path $destinationPath 'deployment'
if (!(Test-Path -LiteralPath $deploymentPath)) { New-Item -ItemType Directory -Path $deploymentPath | Out-Null }
foreach ($script in @('remote-preflight.ps1', 'install-remote.ps1', 'manage-remote.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $script) -Destination $deploymentPath
}
Write-Output "Built package: $destinationPath"
Write-Output 'Client requires .NET Framework and an FFmpeg build compatible with the target Windows version.'
Write-Output 'Confirm FFmpeg redistribution and licenses before distribution.'
