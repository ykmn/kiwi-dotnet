param([string]$Destination = (Join-Path $PSScriptRoot '..\artifacts\portable'))
$ErrorActionPreference = 'Stop'
$version = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '..\VERSION')).Trim()
if ($version -notmatch '^\d+\.\d{2}\.\d{3}$') { throw 'VERSION must use X.YY.ZZZ format' }
$destinationPath = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $destinationPath) {
    if ($PSBoundParameters.ContainsKey('Destination')) { throw "Destination already exists: $destinationPath" }
    $destinationPath = $destinationPath + '-' + [DateTime]::Now.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    Write-Output "Default destination exists; using: $destinationPath"
}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$ffmpeg = Join-Path $PSScriptRoot 'client\tools\ffmpeg.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw 'Framework C# compiler not found' }
if (!(Test-Path -LiteralPath $ffmpeg)) { throw 'client\tools\ffmpeg.exe is required' }
New-Item -ItemType Directory -Path $destinationPath | Out-Null
$serverPath = Join-Path $destinationPath 'server'
$uiPath = Join-Path $destinationPath 'server-ui'
$clientPath = Join-Path $destinationPath 'client'
New-Item -ItemType Directory -Path $clientPath | Out-Null
& dotnet publish (Join-Path $PSScriptRoot 'server\Kiwi.Server.csproj') -c Release -r win-x64 --self-contained true -o $serverPath
if ($LASTEXITCODE -ne 0) { throw 'Server publication failed; package is incomplete' }
& dotnet publish (Join-Path $PSScriptRoot 'server-ui\Kiwi.Server.UI.csproj') -c Release -r win-x64 --self-contained true -o $uiPath
if ($LASTEXITCODE -ne 0) { throw 'UI publication failed; package is incomplete' }
$sources = @('client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$versionSource = Join-Path $clientPath 'Kiwi.VersionInfo.g.cs'
[IO.File]::WriteAllText($versionSource, ('[assembly: System.Reflection.AssemblyInformationalVersion("' + $version + '")]'), [Text.Encoding]::ASCII)
& $compiler /nologo /target:exe /platform:x64 ("/win32icon:" + (Join-Path $PSScriptRoot '..\icons\kiwi.ico')) ("/out:" + (Join-Path $clientPath 'Kiwi.Client.exe')) $sources $versionSource
if ($LASTEXITCODE -ne 0) { throw 'Client compilation failed; package is incomplete' }
& $compiler /nologo /target:winexe /platform:x64 /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll ("/win32icon:" + (Join-Path $PSScriptRoot '..\icons\kiwi.ico')) ("/out:" + (Join-Path $clientPath 'Kiwi.Tray.exe')) (Join-Path $PSScriptRoot 'client\Tray.cs') (Join-Path $PSScriptRoot 'Settings.cs') $versionSource
if ($LASTEXITCODE -ne 0) { throw 'Tray compilation failed; package is incomplete' }
Remove-Item -LiteralPath $versionSource -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\VERSION') -Destination $destinationPath
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'client\tools') -Destination $clientPath -Recurse
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'client\test-recording.ps1') -Destination $clientPath
$deploymentPath = Join-Path $destinationPath 'deployment'
New-Item -ItemType Directory -Path $deploymentPath | Out-Null
foreach ($script in @('remote-preflight.ps1', 'install-remote.ps1', 'manage-remote.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $script) -Destination $deploymentPath
}
Write-Output "Built package: $destinationPath"
Write-Output 'Client requires .NET Framework and an FFmpeg build compatible with the target Windows version.'
Write-Output 'Confirm FFmpeg redistribution and licenses before distribution.'
