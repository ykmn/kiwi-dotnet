using System.Net;
using System.Net.Sockets;
using System.Text;

if (args.Length > 0 && args[0] == "cleanup")
{
    if (args.Length != 3 || !int.TryParse(args[1], out var days) || days < 1)
    {
        Console.Error.WriteLine("Usage: Kiwi.Server cleanup RETENTION_DAYS STORAGE_DIR");
        return 2;
    }
    string root = Path.GetFullPath(args[2]);
    if (!Directory.Exists(root)) return 0;
    DateTime cutoff = DateTime.Today.AddDays(-(days - 1));
    int removed = 0;
    foreach (string machineDir in Directory.GetDirectories(root))
    {
        foreach (string stale in Directory.GetFiles(machineDir, "*.part", SearchOption.AllDirectories))
        {
            if (File.GetLastWriteTimeUtc(stale) < DateTime.UtcNow.AddDays(-1))
            {
                File.Delete(stale);
                removed++;
                Console.WriteLine("REMOVED " + stale);
            }
        }
        foreach (string dayDir in Directory.GetDirectories(machineDir))
        {
            string name = Path.GetFileName(dayDir);
            if (!DateTime.TryParseExact(name, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var day) || day >= cutoff) continue;
            Directory.Delete(dayDir, true);
            removed++;
            Console.WriteLine("REMOVED " + dayDir);
        }
    }
    Console.WriteLine("CLEANED " + removed);
    return 0;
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
            if (!Settings.TryParse(File.ReadAllText(file).TrimEnd('\r', '\n'), out var s)) continue;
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
var settingsDir = Path.GetFullPath(args.Length >= 3 ? args[2] : Path.Combine(AppContext.BaseDirectory, "settings"));
var recordingsDir = Path.GetFullPath(args.Length == 4 ? args[3] : Path.Combine(AppContext.BaseDirectory, "recordings"));
listener.Start();
Console.WriteLine("LISTENING " + listener.LocalEndpoint);
while (true)
{
    using var client = listener.AcceptTcpClient();
    client.ReceiveTimeout = 30000;
    client.SendTimeout = 30000;
    try
    {
        using var stream = client.GetStream();
        var buffer = new List<byte>();
        int value = -1;
        while (buffer.Count < 256 && (value = stream.ReadByte()) != -1 && value != '\n')
            buffer.Add((byte)value);
        var line = Encoding.ASCII.GetString(buffer.ToArray()).TrimEnd('\r');
        var parts = line.Split(' ');
        if (value == '\n' && parts.Length > 1 && parts[0] == "KIWI/1" && parts[1] == "PUT")
        {
            if (!ServerUpload.Handle(parts, stream, recordingsDir))
                stream.Write(Encoding.ASCII.GetBytes("KIWI/1 ERROR\n"));
            continue;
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
                if (new FileInfo(path).Length <= 202 && Settings.TryParse(File.ReadAllText(path).TrimEnd('\r', '\n'), out var settings))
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
}
