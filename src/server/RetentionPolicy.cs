using System.Globalization;
using System.IO;

internal static class RetentionPolicy
{
    public static string PathFor(string settingsDirectory) => Path.Combine(settingsDirectory, ".retention-days");

    // Missing or zero means disabled. Invalid values never enable cleanup.
    public static int Read(string settingsDirectory)
    {
        string path = PathFor(settingsDirectory);
        if (!File.Exists(path)) return 0;
        var file = new FileInfo(path);
        if (file.Length > 16 || !int.TryParse(File.ReadAllText(path).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int days) || days < 0 || days > 36500)
            throw new IOException("Invalid retention policy; automatic cleanup disabled");
        return days;
    }

    public static void Save(string settingsDirectory, int days)
    {
        if (days < 0 || days > 36500) throw new ArgumentOutOfRangeException(nameof(days));
        Directory.CreateDirectory(settingsDirectory);
        string path = PathFor(settingsDirectory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, days.ToString(CultureInfo.InvariantCulture) + "\n");
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
