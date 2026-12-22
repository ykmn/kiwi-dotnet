param(
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]{0,252}$')][string]$ComputerName,
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]{0,252}$')][string]$ServerHost,
    [Parameter(Mandatory = $true)][ValidateRange(1, 65535)][int]$ServerPort,
    [Parameter(Mandatory = $true)][string]$ClientDirectory,
    [Parameter(Mandatory = $true)][ValidatePattern('^[0-9A-Fa-f]{40,64}$')][string]$SignerThumbprint,
    [System.Management.Automation.PSCredential]$Credential
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $ClientDirectory).Path
$manifest = Join-Path $source 'kiwi-package.ps1'
$signature = Get-AuthenticodeSignature -LiteralPath $manifest
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $SignerThumbprint) { throw 'Package signature is invalid or signer does not match.' }
$files = @('Kiwi.Client.exe', 'tools\ffmpeg.exe')
$lines = Get-Content -LiteralPath $manifest
foreach ($relative in $files) {
    $item = Join-Path $source $relative
    $expected = @($lines | Where-Object { $_ -match ('^# KIWI-SHA256 [0-9A-F]{64} ' + [regex]::Escape($relative) + '$') })
    if ($expected.Count -ne 1 -or $expected[0].Split(' ')[2] -ne (Get-FileHash -LiteralPath $item -Algorithm SHA256).Hash) { throw "Invalid package file: $relative" }
}
$session = $null
$installedRoot = $null
try {
    $connection = @{ ComputerName = $ComputerName; ErrorAction = 'Stop' }
    if ($Credential) { $connection.Credential = $Credential }
    $session = New-PSSession @connection
    $installedRoot = Invoke-Command -Session $session -ScriptBlock {
        $ErrorActionPreference = 'Stop'
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        if (!(New-Object Security.Principal.WindowsPrincipal($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'An elevated administrator session is required.' }
        if ($PSVersionTable.PSVersion.Major -lt 5) { throw 'PowerShell 5 or later is required on the target for file transfer.' }
        if (![IO.Directory].GetMethod('CreateDirectory', [Type[]]@([string], [Security.AccessControl.DirectorySecurity]))) { throw 'Windows PowerShell with .NET Framework is required on the target.' }
        if (![Environment]::Is64BitOperatingSystem) { throw 'A 64-bit target is required.' }
        $release = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue).Release
        if (!$release -or $release -lt 378389) { throw '.NET Framework 4.5 or later is required.' }
        $existing = Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -Name 'KiwiAgent' -ErrorAction SilentlyContinue
        if ($existing) { throw 'KiwiAgent autostart already exists and will not be overwritten.' }
        $root = Join-Path $env:ProgramData 'Kiwi'
        if (Test-Path -LiteralPath $root) { throw "Installation directory already exists: $root. Existing installations are not overwritten." }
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
        $root
    }
    Copy-Item -LiteralPath $manifest -Destination (Join-Path $installedRoot 'kiwi-package.ps1') -ToSession $session
    Copy-Item -LiteralPath (Join-Path $source 'Kiwi.Client.exe') -Destination (Join-Path $installedRoot 'Kiwi.Client.exe') -ToSession $session
    Copy-Item -LiteralPath (Join-Path $source 'tools\ffmpeg.exe') -Destination (Join-Path $installedRoot 'tools\ffmpeg.exe') -ToSession $session
    Invoke-Command -Session $session -ArgumentList $installedRoot, $ServerHost, $ServerPort, $SignerThumbprint -ScriptBlock {
        param($root, $hostName, $port, $thumbprint)
        $ErrorActionPreference = 'Stop'
        $manifest = Join-Path $root 'kiwi-package.ps1'
        $signature = Get-AuthenticodeSignature -LiteralPath $manifest
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $thumbprint) { throw 'Target rejected package signature.' }
        $lines = Get-Content -LiteralPath $manifest
        foreach ($relative in @('Kiwi.Client.exe', 'tools\ffmpeg.exe')) {
            $matches = @($lines | Where-Object { $_ -match ('^# KIWI-SHA256 [0-9A-F]{64} ' + [regex]::Escape($relative) + '$') })
            if ($matches.Count -ne 1 -or $matches[0].Split(' ')[2] -ne (Get-FileHash -LiteralPath (Join-Path $root $relative) -Algorithm SHA256).Hash) { throw "Target rejected package file: $relative" }
        }
        $ffmpeg = Join-Path $root 'tools\ffmpeg.exe'
        $devices = (& $ffmpeg -hide_banner -devices 2>&1 | Out-String)
        if ($LASTEXITCODE -ne 0 -or $devices -notmatch '\bgdigrab\b') { throw 'FFmpeg cannot run on the target or lacks gdigrab.' }
        $encoders = (& $ffmpeg -hide_banner -encoders 2>&1 | Out-String)
        if ($LASTEXITCODE -ne 0 -or $encoders -notmatch '\blibx264\b') { throw 'FFmpeg lacks the libx264 encoder.' }
        $launcher = Join-Path $root 'start.ps1'
        $content = @(
            '$ErrorActionPreference = ''Stop''',
            '$env:KIWI_DATA_DIR = Join-Path $env:LOCALAPPDATA ''Kiwi''',
            '[void][IO.Directory]::CreateDirectory($env:KIWI_DATA_DIR)',
            ('$client = Join-Path $env:ProgramData ''Kiwi\Kiwi.Client.exe'''),
            ("& `$client sync $hostName $port"),
            ('if ($LASTEXITCODE -eq 0) { & $client agent ' + $hostName + ' ' + $port + ' screen }')
        )
        [IO.File]::WriteAllLines($launcher, [string[]]$content, [Text.Encoding]::ASCII)
        $run = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'
        $command = 'powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "' + $launcher + '"'
        New-ItemProperty -Path $run -Name 'KiwiAgent' -Value $command -PropertyType String -Force | Out-Null
        Write-Output "Installed to $root. Agent starts at the next interactive sign-in."
    }
} catch {
    if ($installedRoot) { Write-Error "Installation failed. Protected partial files may remain at $installedRoot; autostart may require inspection. $($_.Exception.Message)" -ErrorAction Continue }
    throw
} finally {
    if ($session) { Remove-PSSession -Session $session }
}
