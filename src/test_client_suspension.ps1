$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('kiwi-suspend-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $root 'tools') | Out-Null
try {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'client\tools\ffmpeg.exe') -Destination (Join-Path $root 'tools\ffmpeg.exe')
    $test = Join-Path $root 'SuspensionTest.cs'
    @'
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
internal static class SuspensionTest {
    private static volatile bool healthy = true;
    private static int attempts;
    private static void WaitFor(Func<bool> condition, string message) {
        for (int i = 0; i < 150; i++) { if (condition()) return; Thread.Sleep(100); }
        throw new Exception(message);
    }
    private static int Main(string[] args) {
        string data = args[0];
        Environment.SetEnvironmentVariable("KIWI_DATA_DIR", data);
        File.WriteAllText(Path.Combine(data, "settings.txt"), "KIWI/1 SETTINGS 00000000-0000-0000-0000-000000000001 1 200000 600 1\n");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = new Thread(delegate() {
            try {
                while (true) using (var client = listener.AcceptTcpClient()) {
                    Interlocked.Increment(ref attempts);
                    client.ReceiveTimeout = 3000;
                    using (var stream = client.GetStream()) {
                        var line = new StringBuilder(); int c;
                        while ((c = stream.ReadByte()) >= 0 && c != 10) line.Append((char)c);
                        string request = line.ToString();
                        if (request.StartsWith("KIWI/1 LIVE ")) {
                            string[] fields = request.Split(' '); int remaining = Int32.Parse(fields[6]);
                            byte[] buffer = new byte[65536];
                            while (remaining > 0) { int read = stream.Read(buffer, 0, Math.Min(buffer.Length, remaining)); if (read == 0) break; remaining -= read; }
                        }
                        if (request.StartsWith("KIWI/1 PUT2 ")) {
                            string[] fields = request.Split(' '); long remaining = Int64.Parse(fields[4]);
                            byte[] buffer = new byte[65536];
                            while (remaining > 0) { int read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining)); if (read == 0) break; remaining -= read; }
                            if (healthy && remaining == 0) { byte[] stored = Encoding.ASCII.GetBytes("KIWI/1 STORED " + fields[3] + " " + fields[5] + "\n"); stream.Write(stored, 0, stored.Length); }
                            continue;
                        }
                        if (healthy) {
                            string reply = request.StartsWith("KIWI/1 GET ") ? "KIWI/1 SETTINGS 00000000-0000-0000-0000-000000000001 1 200000 600 1\n" :
                                request.StartsWith("KIWI/1 LIVE ") ? "KIWI/1 FINAL\n" : "KIWI/1 OK\n";
                            byte[] bytes = Encoding.ASCII.GetBytes(reply); stream.Write(bytes, 0, bytes.Length);
                        }
                    }
                }
            } catch (SocketException) { } catch (ObjectDisposedException) { } catch (IOException) { }
        });
        server.IsBackground = true; server.Start();
        Exception failure = null;
        var agent = new Thread(delegate() { try { Agent.Run("127.0.0.1", port, false); } catch (Exception ex) { failure = ex; } });
        agent.IsBackground = true; agent.Start();
        try {
            WaitFor(() => Recorder.IsRecording || failure != null, "recording did not start");
            if (failure != null) throw failure;
            healthy = false;
            WaitFor(() => NetworkRetry.IsOffline, "outage was not detected");
            NetworkRetry.AdvanceForTesting(310000);
            Thread.Sleep(1500);
            healthy = true;
            using (var wake = EventWaitHandle.OpenExisting(@"Global\KiwiAgentWake-" + System.Diagnostics.Process.GetCurrentProcess().SessionId)) wake.Set();
            WaitFor(() => !NetworkRetry.IsOffline && Recorder.IsRecording, "manual wake did not recover from ordinary backoff");
            healthy = false;
            WaitFor(() => NetworkRetry.IsOffline, "second outage was not detected");
            NetworkRetry.AdvanceForTesting(10800001);
            WaitFor(() => NetworkRetry.IsSuspended && !Recorder.IsRecording, "recording was not suspended after three hours");
            File.WriteAllText(Path.Combine(data, "recording-override.txt"), "00000000-0000-0000-0000-000000000001 0");
            int offlineAttempts = attempts;
            Thread.Sleep(2200);
            if (attempts != offlineAttempts) throw new Exception("connection attempted while suspended");
            string wakeName = @"Global\KiwiAgentWake-" + System.Diagnostics.Process.GetCurrentProcess().SessionId;
            using (var wake = EventWaitHandle.OpenExisting(wakeName)) wake.Set();
            WaitFor(() => attempts > offlineAttempts, "wake did not trigger a retry");
            WaitFor(() => NetworkRetry.IsSuspended && !NetworkRetry.WakeInFlight, "failed wake did not return to suspension");
            healthy = true;
            int failedAttempts = attempts;
            Thread.Sleep(2200);
            if (attempts != failedAttempts || Recorder.IsRecording) throw new Exception("failed wake restarted connection or recording");
            using (var wake = EventWaitHandle.OpenExisting(wakeName)) wake.Set();
            WaitFor(() => !NetworkRetry.IsSuspended && Recorder.IsRecording, "successful wake did not restore server recording setting");
            if (File.Exists(Path.Combine(data, "recording-override.txt"))) throw new Exception("stale local override survived wake");
            Console.WriteLine("PASS: three-hour stop, failed wake, manual recovery and server setting");
            return 0;
        } finally {
            try { using (var stop = EventWaitHandle.OpenExisting(@"Global\KiwiAgentStop-" + System.Diagnostics.Process.GetCurrentProcess().SessionId)) stop.Set(); } catch (WaitHandleCannotBeOpenedException) { }
            agent.Join(45000); listener.Stop(); server.Join(3000);
        }
    }
}
'@ | Set-Content -LiteralPath $test -Encoding UTF8
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $exe = Join-Path $root 'SuspensionTest.exe'
    $sources = @('client\Program.cs', 'client\Recorder.cs', 'client\Upload.cs', 'client\Agent.cs', 'client\Autostart.cs', 'client\ClientLog.cs', 'client\NetworkRetry.cs', 'Settings.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    & $compiler /nologo /target:exe /main:SuspensionTest /define:KIWI_TESTING /codepage:65001 ("/out:" + $exe) $test $sources
    if ($LASTEXITCODE -ne 0) { throw 'Suspension test compilation failed' }
    & $exe $root
    if ($LASTEXITCODE -ne 0) { throw 'Suspension integration test failed' }
} finally { if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force } }
