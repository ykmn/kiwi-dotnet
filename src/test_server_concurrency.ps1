$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-check-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$store = Join-Path $root 'store'
$settings = Join-Path $root 'settings'
$old = Join-Path $store 'TEST\2000-01-01'
New-Item -ItemType Directory -Path $old, $settings | Out-Null
$id = '0123456789abcdef0123456789abcdef'
$data = [Text.Encoding]::ASCII.GetBytes('recording')
[IO.File]::WriteAllBytes((Join-Path $old ($id + '.mkv')), $data)
$hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($data)).ToLowerInvariant()
$probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$probe.Start(); $port = $probe.LocalEndpoint.Port; $probe.Stop()
$dll = Join-Path $PSScriptRoot 'server\bin\Debug\net10.0\Kiwi.Server.dll'
$server = Start-Process dotnet -ArgumentList @($dll, '127.0.0.1', $port, $settings, $store) -WindowStyle Hidden -PassThru
try {
    $connected = $false
    for ($i = 0; $i -lt 100 -and !$connected; $i++) {
        try { $held = [Net.Sockets.TcpClient]::new('127.0.0.1', $port); $connected = $true }
        catch { Start-Sleep -Milliseconds 100 }
    }
    if (!$connected) { throw 'Server did not start' }
    $held.GetStream().WriteByte(75)
    $statusClient = [Net.Sockets.TcpClient]::new('127.0.0.1', $port)
    $statusClient.ReceiveTimeout = 3000
    $statusStream = $statusClient.GetStream()
    $statusBytes = [Text.Encoding]::ASCII.GetBytes("KIWI/1 STATUS 1 TEST`n")
    $statusStream.Write($statusBytes, 0, $statusBytes.Length)
    if (([IO.StreamReader]::new($statusStream)).ReadLine() -ne 'KIWI/1 OK') { throw 'Status was not accepted' }
    $statusClient.Close()
    if ((Get-Content -Raw (Join-Path $settings '.status\TEST.txt')).Trim() -ne '1') { throw 'Status was not saved' }
    $client = [Net.Sockets.TcpClient]::new('127.0.0.1', $port)
    $client.ReceiveTimeout = 3000
    $stream = $client.GetStream()
    $header = [Text.Encoding]::ASCII.GetBytes("KIWI/1 PUT TEST $id $($data.Length) $hash`n")
    $stream.Write($header, 0, $header.Length); $stream.Write($data, 0, $data.Length)
    $reader = [IO.StreamReader]::new($stream)
    if ($reader.ReadLine() -ne "KIWI/1 STORED $id $hash") { throw 'Retry failed' }
    $client.Close(); $held.Close()
    if (@(Get-ChildItem $store -Filter ($id + '.mkv') -Recurse).Count -ne 1) { throw 'Duplicate created' }
    $datedId = '1123456789abcdef0123456789abcdef'
    $stamp = '20201231235958'
    function Send-Dated {
        $c = [Net.Sockets.TcpClient]::new('127.0.0.1', $port)
        try {
            $c.ReceiveTimeout = 3000
            $s = $c.GetStream()
            $line = [Text.Encoding]::ASCII.GetBytes("KIWI/1 PUT2 TEST $datedId $($data.Length) $hash $stamp`n")
            $s.Write($line, 0, $line.Length); $s.Write($data, 0, $data.Length)
            return ([IO.StreamReader]::new($s)).ReadLine()
        } finally { $c.Close() }
    }
    if ((Send-Dated) -ne "KIWI/1 STORED $datedId $hash") { throw 'Dated upload failed' }
    if ((Send-Dated) -ne "KIWI/1 STORED $datedId $hash") { throw 'Dated retry failed' }
    $expected = Join-Path $store ("TEST\2020-12-31\TEST-2020-12-31-23-59-58-$datedId.mkv")
    if (!(Test-Path -LiteralPath $expected)) { throw 'Recording date was not retained' }
    if (@(Get-ChildItem $store -Filter ("*-$datedId.mkv") -Recurse).Count -ne 1) { throw 'Dated retry created a duplicate' }
    Write-Output 'PASS: concurrent requests, recording date and retry across dates'
} finally {
    if ($server -and !$server.HasExited) { Stop-Process -Id $server.Id }
    Remove-Item -LiteralPath $root -Recurse -Force
}
