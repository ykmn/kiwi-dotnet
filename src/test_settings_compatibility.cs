using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;

internal static class SettingsCompatibilityTest
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static Settings Parse(string revision, int recording)
    {
        Settings result;
        Check(Settings.TryParse("KIWI/1 SETTINGS " + revision + " 1 2000000 600 " + recording, out result, true), "Parse failed: " + revision);
        return result;
    }
    private static void Main()
    {
        string id = "12345678-1234-4abc-8123-123456789abc";
        string other = "abcdef01-2345-4678-9012-abcdefabcdef";
        Settings legacy, uuid = Parse(id.ToUpperInvariant(), 1), next = Parse(other, 0), invalid;
        Check(Settings.TryParse("KIWI/1 SETTINGS 42 1 2000000 600 0", out legacy, true), "Legacy migration parser failed");
        Check(uuid.Revision == id, "UUID normalization failed");
        Check(!Settings.TryParse(legacy.Wire, out invalid), "Client parser accepted numeric revision");
        Check(!Settings.TryParse("KIWI/1 SETTINGS invalid 1 2000000 600 1", out invalid, true), "Invalid identifier accepted");
        Check(Settings.IsUpdate(uuid, next) && Settings.IsUpdate(next, uuid), "UUID update rejected");
        Check(!Settings.IsUpdate(uuid, Parse(id, 1)), "Identical settings changed");
        try { Settings.IsUpdate(uuid, Parse(id, 0)); throw new Exception("UUID conflict accepted"); } catch (IOException) { }

        string directory = Path.Combine(Path.GetTempPath(), "kiwi-compat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string cache = Path.Combine(directory, "settings.txt");
            File.WriteAllText(cache, legacy.Wire + "\n");
            Check(Program.Load(cache) == null, "Client accepted a numeric cache");
            TcpListener server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            int port = ((IPEndPoint)server.LocalEndpoint).Port;
            Exception failure = null;
            Thread responder = new Thread(delegate()
            {
                try
                {
                    using (TcpClient client = server.AcceptTcpClient())
                    using (NetworkStream stream = client.GetStream())
                    {
                        while (stream.ReadByte() != '\n') { }
                        byte[] data = Encoding.ASCII.GetBytes(uuid.Wire + "\n");
                        stream.Write(data, 0, data.Length);
                    }
                }
                catch (Exception ex) { failure = ex; }
            });
            responder.IsBackground = true;
            responder.Start();
            MethodInfo run = typeof(Program).GetMethod("Run", BindingFlags.NonPublic | BindingFlags.Static);
            int exit = (int)run.Invoke(null, new object[] { new[] { "sync", "127.0.0.1", port.ToString(), cache } });
            if (!responder.Join(10000)) { server.Stop(); throw new Exception("Test server did not receive a connection"); }
            server.Stop();
            if (failure != null) throw failure;
            Check(exit == 0 && Program.Load(cache).Wire == uuid.Wire, "UUID sync or cache failed");
            MethodInfo requested = typeof(Agent).GetMethod("RecordingRequested", BindingFlags.NonPublic | BindingFlags.Static);
            File.WriteAllText(Path.Combine(directory, "recording-override.txt"), id + " 0");
            Check(!(bool)requested.Invoke(null, new object[] { directory, uuid }), "UUID override ignored");
            Check(!(bool)requested.Invoke(null, new object[] { directory, next }), "Old override affected new configuration");
            File.WriteAllText(Path.Combine(directory, "recording-override.txt"), "42 1");
            Check((bool)requested.Invoke(null, new object[] { directory, legacy }), "Legacy override ignored");
            Check((bool)requested.Invoke(null, new object[] { directory, uuid }), "Legacy override affected UUID configuration");
            Console.WriteLine("PASS: UUID-only client sync, conflicts, legacy cache replacement and recording overrides");
        }
        finally { Directory.Delete(directory, true); }
    }
}
