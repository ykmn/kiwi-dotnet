using System.Text;
using System.IO;
using System.Threading;

// Serializes migration and UI writes across the server and the UI processes.
internal static class SettingsFiles
{
    public static FileStream Lock(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, ".kiwi-settings.lock");
        for (int attempt = 0; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 50) { Thread.Sleep(100); }
        }
    }

    // Caller holds Lock. Invalid files are returned unchanged for display/diagnostics.
    public static string ReadAndMigrate(string path)
    {
        if (new FileInfo(path).Length > 202) return null;
        string wire = File.ReadAllText(path).TrimEnd('\r', '\n');
        if (Settings.TryParse(wire, out _)) return wire;
        if (!Settings.TryParse(wire, out var legacy, true)) return wire;
        string[] fields = legacy.Wire.Split(' ');
        fields[2] = Guid.NewGuid().ToString("D");
        string migrated = String.Join(" ", fields);
        Write(path, migrated, true);
        return migrated;
    }

    // Caller holds Lock; replacement is atomic and never exposes a partial file.
    public static void Write(string path, string wire, bool replace)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path), "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] data = Encoding.ASCII.GetBytes(wire + "\n");
                file.Write(data);
                file.Flush(true);
            }
            File.Move(temp, path, replace);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
