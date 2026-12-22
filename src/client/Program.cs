using System;
using System.IO;
using System.Net.Sockets;
using System.Text;

internal static class Program
{
    public static string DataDirectory
    {
        get
        {
            string value = Environment.GetEnvironmentVariable("KIWI_DATA_DIR");
            return String.IsNullOrEmpty(value) ? AppDomain.CurrentDomain.BaseDirectory : Path.GetFullPath(value);
        }
    }
    public static string Exchange(string host, int port, string command)
    {
        using (var client = new TcpClient())
        {
            var connection = client.BeginConnect(host, port, null, null);
            using (connection.AsyncWaitHandle)
                if (!connection.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
                    throw new IOException("Connection timed out");
            client.EndConnect(connection);
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 5000;
            using (var stream = client.GetStream())
            {
                byte[] message = Encoding.ASCII.GetBytes("KIWI/1 " + command + " " + Environment.MachineName + "\n");
                stream.Write(message, 0, message.Length);
                var response = new StringBuilder();
                int value = -1;
                while (response.Length < 256 && (value = stream.ReadByte()) != -1 && value != '\n')
                    response.Append((char)value);
                if (value != '\n') throw new IOException("Invalid server response");
                return response.ToString().TrimEnd('\r');
            }
        }
    }

    public static Settings Load(string path)
    {
        Settings settings;
        if (!File.Exists(path) || new FileInfo(path).Length > 202 ||
            !Settings.TryParse(File.ReadAllText(path).TrimEnd('\r', '\n'), out settings)) return null;
        return settings;
    }

    public static void Save(string path, Settings settings)
    {
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full));
        string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] data = Encoding.ASCII.GetBytes(settings.Wire + "\n");
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data, 0, data.Length);
                file.Flush(true);
            }
            if (File.Exists(full)) File.Replace(temp, full, null);
            else File.Move(temp, full);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            ClientLog.Initialize(DataDirectory);
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e) { ClientLog.Write("Необработанная ошибка клиента: " + e.ExceptionObject); };
            ClientLog.CaptureConsole();
            ClientLog.Write("Запуск клиента: " + String.Join(" ", args));
            int result = Run(args);
            ClientLog.Write("Завершение клиента, код " + result);
            return result;
        }
        catch (Exception ex) { ClientLog.Write("Необработанная ошибка клиента: " + ex); return 1; }
    }

    private static int Run(string[] args)
    {
        if (args.Length == 1 && args[0] == "--version")
        {
            object[] attributes = System.Reflection.Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false);
            Console.WriteLine(attributes.Length == 0 ? "unknown" : ((System.Reflection.AssemblyInformationalVersionAttribute)attributes[0]).InformationalVersion);
            return 0;
        }
        if (args.Length > 0 && args[0] == "send")
        {
            int sendPort;
            if (args.Length != 4 || !Int32.TryParse(args[2], out sendPort) || sendPort < 1 || sendPort > 65535)
            {
                Console.Error.WriteLine("Usage: Kiwi.Client send HOST PORT FILE");
                return 2;
            }
            try { Upload.Send(args[1], sendPort, args[3]); return 0; }
            catch (Exception ex) { Console.Error.WriteLine("ERROR " + ex.Message); return 1; }
        }
        if (args.Length > 0 && (args[0] == "record-synthetic" || args[0] == "record-screen"))
        {
            int seconds;
            if (args.Length != 2 || !Int32.TryParse(args[1], out seconds))
            {
                Console.Error.WriteLine("Usage: Kiwi.Client record-synthetic|record-screen SECONDS");
                return 2;
            }
            try
            {
                Recorder.Record(Load(Path.Combine(DataDirectory, "settings.txt")), seconds, args[0] == "record-screen");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine("ERROR " + ex.Message); return 1; }
        }
        if (args.Length > 0 && (args[0] == "record-synthetic-segments" || args[0] == "record-screen-segments"))
        {
            int seconds;
            if (args.Length != 2 || !Int32.TryParse(args[1], out seconds))
            {
                Console.Error.WriteLine("Usage: Kiwi.Client record-synthetic-segments|record-screen-segments SECONDS");
                return 2;
            }
            try
            {
                Recorder.RecordSegments(Load(Path.Combine(DataDirectory, "settings.txt")), seconds, args[0] == "record-screen-segments");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine("ERROR " + ex.Message); return 1; }
        }
        if (args.Length > 0 && (args[0] == "record-synthetic-live" || args[0] == "record-screen-live"))
        {
            int seconds, livePort;
            if (args.Length != 4 || !Int32.TryParse(args[1], out seconds) ||
                !Int32.TryParse(args[3], out livePort) || livePort < 1 || livePort > 65535)
            {
                Console.Error.WriteLine("Usage: Kiwi.Client record-synthetic-live|record-screen-live SECONDS HOST PORT");
                return 2;
            }
            try
            {
                Recorder.RecordLive(Load(Path.Combine(DataDirectory, "settings.txt")), seconds, args[0] == "record-screen-live", args[2], livePort);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine("ERROR " + ex.Message); return 1; }
        }
        if (args.Length > 0 && args[0] == "agent")
        {
            int agentPort;
            if (args.Length != 4 || (args[3] != "synthetic" && args[3] != "screen") ||
                !Int32.TryParse(args[2], out agentPort) || agentPort < 1 || agentPort > 65535)
            {
                Console.Error.WriteLine("Usage: Kiwi.Client agent HOST PORT synthetic|screen");
                return 2;
            }
            try { Agent.Run(args[1], agentPort, args[3] == "screen"); return 0; }
            catch (Exception ex) { Console.Error.WriteLine("ERROR " + ex.Message); return 1; }
        }
        if (args.Length > 0 && args[0] == "install-autostart")
        {
            int autoPort;
            if (args.Length != 4 || (args[3] != "synthetic" && args[3] != "screen") ||
                !Int32.TryParse(args[2], out autoPort) || autoPort < 1 || autoPort > 65535)
            {
                Console.Error.WriteLine("Usage: Kiwi.Client install-autostart HOST PORT synthetic|screen");
                return 2;
            }
            try { Autostart.Install(args[1], autoPort, args[3]); return 0; }
            catch (Exception ex) { Console.Error.WriteLine("ERROR " + ex.Message); return 1; }
        }
        if (args.Length > 0 && args[0] == "uninstall-autostart")
        {
            if (args.Length != 1)
            {
                Console.Error.WriteLine("Usage: Kiwi.Client uninstall-autostart");
                return 2;
            }
            try { Autostart.Uninstall(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine("ERROR " + ex.Message); return 1; }
        }
        if (args.Length > 0 && args[0] == "recover")
        {
            if (args.Length != 1)
            {
                Console.Error.WriteLine("Usage: Kiwi.Client recover");
                return 2;
            }
            try { Recorder.Recover(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine("ERROR " + ex.Message); return 1; }
        }
        if (args.Length > 0 && args[0] == "drain")
        {
            int drainPort;
            if (args.Length != 3 || !Int32.TryParse(args[2], out drainPort) || drainPort < 1 || drainPort > 65535)
            {
                Console.Error.WriteLine("Usage: Kiwi.Client drain HOST PORT");
                return 2;
            }
            string queue = Path.Combine(DataDirectory, "buffer");
            if (!Directory.Exists(queue)) return 0;
            int pending = 0;
            foreach (string file in Directory.GetFiles(queue, "*.mkv"))
            {
                try { Upload.Send(args[1], drainPort, file); File.Delete(file); }
                catch (Exception ex) { pending++; Console.Error.WriteLine("PENDING " + file + " " + ex.Message); }
            }
            return pending == 0 ? 0 : 1;
        }
        bool sync = args.Length > 0 && args[0] == "sync";
        int offset = sync ? 1 : 0;
        int port;
        if ((sync ? args.Length != 3 && args.Length != 4 : args.Length != 2) ||
            !Int32.TryParse(args[offset + 1], out port) || port < 1 || port > 65535)
        {
            Console.Error.WriteLine("Usage: Kiwi.Client HOST PORT | sync HOST PORT [CACHE_FILE]");
            return 2;
        }
        string host = args[offset];
        string path = sync && args.Length == 4 ? args[3] : Path.Combine(DataDirectory, "settings.txt");
        try
        {
            if (!sync)
            {
                if (Exchange(host, port, "HELLO") != "KIWI/1 OK") throw new IOException("Invalid server response");
                Console.WriteLine("CONNECTED " + host + ":" + port);
                return 0;
            }
            Settings cached = Load(path);
            try
            {
                Settings received;
                if (!Settings.TryParse(Exchange(host, port, "GET"), out received)) throw new IOException("Invalid server settings");
                if (cached != null && (received.Generation < cached.Generation ||
                    (received.Generation == cached.Generation && received.Wire != cached.Wire)))
                    throw new IOException("Stale or conflicting settings generation");
                if (cached == null || received.Wire != cached.Wire) Save(path, received);
                Console.WriteLine("SYNCED " + received.Wire);
            }
            catch (Exception ex)
            {
                if (cached == null) throw;
                Console.Error.WriteLine("OFFLINE " + ex.Message);
                Console.WriteLine("CACHED " + cached.Wire);
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR " + ex.Message);
            return 1;
        }
    }
}
