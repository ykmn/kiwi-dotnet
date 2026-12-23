using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Reflection;

if (args.Length == 1 && args[0] == "--version")
{
    Console.WriteLine(Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown");
    return 0;
}

if (args.Length > 0 && args[0] == "cleanup")
{
    if (args.Length != 3 || !int.TryParse(args[1], out var days) || days < 1)
    {
        Console.Error.WriteLine("Usage: Kiwi.Server cleanup RETENTION_DAYS STORAGE_DIR");
        return 2;
    }
    try { return StorageCleanup.Run(Path.GetFullPath(args[2]), days); }
    catch (Exception ex) { Console.Error.WriteLine("CLEANUP " + ex.Message); return 1; }
}

if (args.Length > 0 && args[0] == "estimate")
{
    if (args.Length != 3 || !int.TryParse(args[1], out var days) || days < 1)
    {
        Console.Error.WriteLine("Usage: Kiwi.Server estimate DAYS SETTINGS_DIR");
        return 2;
    }
    string settingsRoot = Path.GetFullPath(args[2]);
    long totalBytes = 0;
    long totalFragments = 0;
    int machines = 0;
    if (Directory.Exists(settingsRoot))
    {
        foreach (string file in Directory.GetFiles(settingsRoot, "*.txt"))
        {
            if (!Settings.TryParse(File.ReadAllText(file).TrimEnd('\r', '\n'), out var s, true)) continue;
            machines++;
            long bytes = s.Bitrate * 86400L * days / 8;
            long fragments = 86400L / s.FragmentSeconds * days;
            totalBytes += bytes;
            totalFragments += fragments;
            Console.WriteLine("MACHINE " + Path.GetFileNameWithoutExtension(file) + " bitrate=" + s.Bitrate +
                " fragment_seconds=" + s.FragmentSeconds + " bytes=" + bytes + " fragments=" + fragments);
        }
    }
    Console.WriteLine("TOTAL machines=" + machines + " days=" + days + " bytes=" + totalBytes + " fragments=" + totalFragments);
    return 0;
}

if ((args.Length < 2 || args.Length > 4) || !IPAddress.TryParse(args[0], out var address) ||
    !int.TryParse(args[1], out var port) || port < 1 || port > 65535)
{
    Console.Error.WriteLine("Usage: Kiwi.Server IP PORT [SETTINGS_DIR [RECORDINGS_DIR]]");
    return 2;
}

var listener = new TcpListener(address, port);
string parentDirectory = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName;
string defaultSettingsDirectory = parentDirectory != null && File.Exists(Path.Combine(parentDirectory, "Kiwi.Server.UI.exe"))
    ? Path.Combine(parentDirectory, "settings") : Path.Combine(AppContext.BaseDirectory, "settings");
var settingsDir = Path.GetFullPath(args.Length >= 3 ? args[2] : defaultSettingsDirectory);
var recordingsDir = Path.GetFullPath(args.Length == 4 ? args[3] : Path.Combine(AppContext.BaseDirectory, "recordings"));
Directory.CreateDirectory(recordingsDir);
using (new FileStream(Path.Combine(recordingsDir, ".kiwi-storage.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite)) { }
_ = Task.Run(() => RetentionScheduler.Run(settingsDir, recordingsDir));
listener.Start();
using var stopSignal = OperatingSystem.IsWindows()
    ? new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\KiwiServerStop-" + Environment.ProcessId)
    : null;
var stopping = new CancellationTokenSource();
RegisteredWaitHandle stopRegistration = null;
if (stopSignal != null)
    stopRegistration = ThreadPool.RegisterWaitForSingleObject(stopSignal, (_, _) => { stopping.Cancel(); listener.Stop(); }, null, -1, true);
Console.WriteLine("LISTENING " + listener.LocalEndpoint);
var slots = new SemaphoreSlim(32);
while (true)
{
    slots.Wait();
    TcpClient accepted;
    try { accepted = listener.AcceptTcpClient(); }
    catch (Exception ex) when (stopping.IsCancellationRequested && ex is SocketException or ObjectDisposedException)
    {
        slots.Release();
        break;
    }
    catch { slots.Release(); throw; }
    _ = Task.Run(() =>
    {
    using var client = accepted;
    client.ReceiveTimeout = 30000;
    client.SendTimeout = 30000;
    try
    {
        using var stream = client.GetStream();
        var buffer = new List<byte>();
        int value = -1;
        while (buffer.Count < 2048 && (value = stream.ReadByte()) != -1 && value != '\n')
            buffer.Add((byte)value);
        var line = Encoding.ASCII.GetString(buffer.ToArray()).TrimEnd('\r');
        var parts = line.Split(' ');
        if (value == '\n' && parts.Length == 4 && parts[0] == "KIWI/1" && parts[1] == "DETAIL" &&
            parts[3].Length is > 0 and <= 63 && parts[3].All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
        {
            try
            {
                byte[] detail = Convert.FromBase64String(parts[2]);
                if (detail.Length > 1200) throw new FormatException();
                string statusDir = Path.Combine(settingsDir, ".status");
                Directory.CreateDirectory(statusDir);
                string path = Path.Combine(statusDir, parts[3] + ".detail");
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.WriteAllBytes(temp, detail); File.Move(temp, path, true); }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                stream.Write(Encoding.ASCII.GetBytes("KIWI/1 OK\n"));
            }
            catch (FormatException) { stream.Write(Encoding.ASCII.GetBytes("KIWI/1 ERROR\n")); }
            return;
        }
        if (value == '\n' && parts.Length == 4 && parts[0] == "KIWI/1" && parts[1] == "STATUS" &&
            (parts[2] == "0" || parts[2] == "1") && parts[3].Length is > 0 and <= 63 &&
            parts[3].All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
        {
            string statusDir = Path.Combine(settingsDir, ".status");
            Directory.CreateDirectory(statusDir);
            string statusPath = Path.Combine(statusDir, parts[3] + ".txt");
            string temporary = statusPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, parts[2] + "\n", Encoding.ASCII);
                File.Move(temporary, statusPath, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            stream.Write(Encoding.ASCII.GetBytes("KIWI/1 OK\n"));
            return;
        }
        if (value == '\n' && parts.Length > 1 && parts[0] == "KIWI/1" && parts[1] == "LIVE")
        {
            if (!ServerUpload.HandleLive(parts, stream, recordingsDir))
                stream.Write(Encoding.ASCII.GetBytes("KIWI/1 ERROR\n"));
            return;
        }
        if (value == '\n' && parts.Length > 1 && parts[0] == "KIWI/1" && (parts[1] == "PUT" || parts[1] == "PUT2"))
        {
            if (!ServerUpload.Handle(parts, stream, recordingsDir))
                stream.Write(Encoding.ASCII.GetBytes("KIWI/1 ERROR\n"));
            return;
        }
        bool valid = value == '\n' && buffer.Count < 256 && parts.Length == 3 && parts[0] == "KIWI/1" &&
            (parts[1] == "HELLO" || parts[1] == "GET") && parts[2].Length is > 0 and <= 63 &&
            parts[2].All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');
        string reply = valid && parts[1] == "HELLO" ? "KIWI/1 OK" : "KIWI/1 ERROR";
        if (valid && parts[1] == "GET")
        {
            var path = Path.Combine(settingsDir, parts[2] + ".txt");
            try
            {
                using var settingsLock = SettingsFiles.Lock(settingsDir);
                if (Settings.TryParse(SettingsFiles.ReadAndMigrate(path), out var settings))
                    reply = settings.Wire;
            }
            catch (IOException ex) { Console.Error.WriteLine("SETTINGS " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Console.Error.WriteLine("SETTINGS " + ex.Message); }
        }
        var response = Encoding.ASCII.GetBytes(reply + "\n");
        stream.Write(response);
        if (valid) Console.WriteLine("CONNECTED " + parts[2]);
    }
    catch (IOException ex) { Console.Error.WriteLine("CONNECTION " + ex.Message); }
    catch (UnauthorizedAccessException ex) { Console.Error.WriteLine("CONNECTION " + ex.Message); }
    catch (Exception ex) { Console.Error.WriteLine("CONNECTION " + ex.Message); }
    finally { slots.Release(); }
    });
}
// Drain all accepted connections before exiting; uploads already in progress may finish.
for (int i = 0; i < 32; i++) slots.Wait();
stopRegistration?.Unregister(null);
Console.WriteLine("STOPPED");
return 0;
