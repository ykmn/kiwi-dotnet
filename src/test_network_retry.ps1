$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-retry-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
try {
    $test = Join-Path $root 'RetryTest.cs'
    @'
using System;
internal static class RetryTest {
    private static void Assert(bool value, string message) { if (!value) throw new Exception(message); }
    private static int Main() {
        var retry = new RetrySchedule();
        Assert(retry.TryBegin(0), "first attempt");
        retry.Failed(0);
        for (long time = 1000; time <= 10000; time += 1000) {
            Assert(!retry.TryBegin(time - 1), "attempt was too early");
            Assert(retry.TryBegin(time), "attempt missing");
            Assert(!retry.TryBegin(time), "parallel probe allowed");
            retry.Failed(time);
        }
        Assert(!retry.TryBegin(24999) && retry.TryBegin(25000), "15 second interval");
        retry.Failed(25000);
        Assert(retry.TryBegin(310000), "five minute boundary");
        retry.Failed(310000);
        var manual = new RetrySchedule();
        manual.Failed(0);
        manual.Failed(310000);
        manual.Wake(310001);
        Assert(manual.TryBegin(310001), "manual wake did not bypass backoff");
        manual.Wake(310002);
        manual.Failed(310003);
        Assert(manual.TryBegin(310003), "wake during a probe was lost");
        manual.Failed(310003);
        Assert(!manual.TryBegin(310004), "failed wake caused repeated immediate retries");
        Assert(!retry.TryBegin(2109999) && retry.TryBegin(2110000), "30 minute interval");
        var shuttingDown = new RetrySchedule();
        shuttingDown.Failed(0);
        shuttingDown.Failed(310000);
        Assert(!shuttingDown.TryBegin(310001), "long retry interval missing");
        shuttingDown.BeginShutdown(310001);
        Assert(shuttingDown.TryBegin(310001, false) && !shuttingDown.TryBegin(310001, false), "shutdown did not immediately retry or allowed parallel attempts");
        shuttingDown.Failed(310001);
        Assert(!shuttingDown.TryBegin(325000, false) && shuttingDown.TryBegin(325001, false), "shutdown retry interval incorrect");
        shuttingDown.Failed(325001);
        shuttingDown.Wake(325002);
        Assert(shuttingDown.TryBegin(325002, false), "wake did not expedite shutdown retry");
        var suspendedShutdown = new RetrySchedule();
        suspendedShutdown.Failed(0);
        Assert(suspendedShutdown.IsSuspended(10800000), "shutdown suspension setup");
        suspendedShutdown.BeginShutdown(10800000);
        Assert(!suspendedShutdown.IsSuspended(10800000) && suspendedShutdown.TryBegin(10800000, false), "shutdown did not leave suspended state");
        retry.Failed(2110000);
        Assert(!retry.IsSuspended(10799999), "suspended too soon");
        Assert(retry.IsSuspended(10800000), "did not suspend after three hours");
        Assert(!retry.TryBegin(10800000) && !retry.TryBegin(20000000), "suspended client attempted connection");
        retry.Wake(20000000);
        Assert(!retry.TryBegin(20000000, false), "upload used the wake probe");
        Assert(retry.TryBegin(20000000) && !retry.TryBegin(20000000), "wake did not allow exactly one settings probe");
        retry.Failed(20000001);
        Assert(retry.IsSuspended(20000001) && !retry.TryBegin(30000000), "failed wake resumed automatic retries");
        retry.Wake(30000000);
        Assert(retry.TryBegin(30000000), "second wake failed");
        retry.Succeeded();
        Assert(retry.TryBegin(30000001) && !retry.IsOffline && !retry.IsSuspended(30000001), "success did not reset schedule");
        Console.WriteLine("PASS: retry phases, three-hour suspension, manual wake and recovery reset");
        return 0;
    }
}
'@ | Set-Content -LiteralPath $test -Encoding UTF8
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $exe = Join-Path $root 'RetryTest.exe'
    & $compiler /nologo /target:exe ("/out:" + $exe) $test (Join-Path $PSScriptRoot 'client\NetworkRetry.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Retry test compilation failed' }
    & $exe
    if ($LASTEXITCODE -ne 0) { throw 'Retry test failed' }
    $networkTest = Join-Path $root 'NetworkTest.cs'
    @'
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
internal static class NetworkTest {
    private static volatile bool healthy;
    private static int attempts;
    private static int Main() {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var thread = new Thread(delegate() {
            try {
                while (true) using (var client = listener.AcceptTcpClient()) {
                    Interlocked.Increment(ref attempts);
                    client.ReceiveTimeout = 2000;
                    using (var stream = client.GetStream()) {
                        int value; do { value = stream.ReadByte(); } while (value >= 0 && value != 10);
                        if (healthy) { byte[] reply = Encoding.ASCII.GetBytes("KIWI/1 OK\n"); stream.Write(reply, 0, reply.Length); }
                    }
                }
            } catch (SocketException) { } catch (ObjectDisposedException) { }
        });
        thread.IsBackground = true;
        thread.Start();
        try {
            NetworkRetry.Enable();
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 3200) {
                try { Program.Exchange("127.0.0.1", port, "HELLO"); } catch (IOException) { }
                Thread.Sleep(100);
            }
            if (attempts < 3 || attempts > 4) throw new Exception("Unexpected attempts while server closes connections: " + attempts);
            healthy = true;
            bool connected = false;
            clock.Restart();
            while (clock.ElapsedMilliseconds < 2500 && !connected) {
                try { connected = Program.Exchange("127.0.0.1", port, "HELLO") == "KIWI/1 OK"; } catch (IOException) { }
                if (!connected) Thread.Sleep(100);
            }
            if (!connected || NetworkRetry.IsOffline) throw new Exception("Recovery did not reset the schedule");
            if (Program.Exchange("127.0.0.1", port, "HELLO") != "KIWI/1 OK") throw new Exception("Normal operation did not resume");
            Console.WriteLine("PASS: failed protocol responses are throttled and recovery resets retry state");
            return 0;
        } finally { listener.Stop(); thread.Join(3000); }
    }
}
'@ | Set-Content -LiteralPath $networkTest -Encoding UTF8
    $networkExe = Join-Path $root 'NetworkTest.exe'
    $sources = @('client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'client\ClientLog.cs', 'client\NetworkRetry.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    & $compiler /nologo /target:exe /main:NetworkTest /codepage:65001 ("/out:" + $networkExe) $networkTest $sources
    if ($LASTEXITCODE -ne 0) { throw 'Network integration test compilation failed' }
    & $networkExe
    if ($LASTEXITCODE -ne 0) { throw 'Network integration test failed' }
} finally { if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force } }
