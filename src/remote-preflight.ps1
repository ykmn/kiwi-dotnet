param(
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]{0,252}$')][string]$ComputerName,
    [Parameter(Mandatory = $true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]{0,252}$')][string]$ServerHost,
    [Parameter(Mandatory = $true)][ValidateRange(1, 65535)][int]$ServerPort,
    [System.Management.Automation.PSCredential]$Credential
)
$ErrorActionPreference = 'Stop'
$session = $null
try {
    $connection = @{ ComputerName = $ComputerName; ErrorAction = 'Stop' }
    if ($Credential) { $connection.Credential = $Credential }
    $session = New-PSSession @connection
    Invoke-Command -Session $session -ArgumentList $ServerHost, $ServerPort -ScriptBlock {
        param($ServerHost, $ServerPort)
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        $admin = (New-Object Security.Principal.WindowsPrincipal($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        $framework = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue
        $netRelease = if ($framework) { $framework.Release } else { $null }
        $connected = $false
        $errorText = $null
        $client = New-Object System.Net.Sockets.TcpClient
        try {
            $pending = $client.BeginConnect($ServerHost, $ServerPort, $null, $null)
            try {
                if (!$pending.AsyncWaitHandle.WaitOne(5000, $false)) { throw 'TCP connection timed out' }
                $client.EndConnect($pending)
                $connected = $true
            } finally { $pending.AsyncWaitHandle.Close() }
        } catch { $errorText = $_.Exception.Message } finally { $client.Close() }
        $os = Get-WmiObject Win32_OperatingSystem -ErrorAction Stop
        New-Object PSObject -Property @{
            ComputerName = $env:COMPUTERNAME
            OS = $os.Caption
            OSVersion = $os.Version
            ServicePack = $os.ServicePackMajorVersion
            Is64Bit = [Environment]::Is64BitOperatingSystem
            PowerShellVersion = $PSVersionTable.PSVersion.ToString()
            Administrator = $admin
            FrameworkRelease = $netRelease
            ServerReachable = $connected
            ServerError = $errorText
        }
    } | Select-Object ComputerName, OS, OSVersion, ServicePack, Is64Bit, PowerShellVersion, Administrator, FrameworkRelease, ServerReachable, ServerError
} finally {
    if ($session) { Remove-PSSession -Session $session }
}
