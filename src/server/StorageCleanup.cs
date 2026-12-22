using System.Globalization;
using System.IO;

internal static class StorageCleanup
{
    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    // Refuse the entire tree if it contains a link, rather than following or deleting it.
    private static bool SafeTree(string path)
    {
        if (IsLink(path)) return false;
        foreach (string entry in Directory.EnumerateFileSystemEntries(path))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
            if ((attributes & FileAttributes.Directory) != 0 && !SafeTree(entry)) return false;
        }
        return true;
    }

    public static int Run(string root, int days)
    {
        if (!Directory.Exists(root)) return 0;
        if (IsLink(root)) throw new IOException("Storage root is a reparse point");
        using var storageLock = new FileStream(Path.Combine(root, ".kiwi-storage.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        DateTime cutoff = DateTime.Today.AddDays(-(days - 1));
        int removed = 0;
        foreach (string machine in Directory.EnumerateDirectories(root))
        {
            string name = Path.GetFileName(machine);
            if (IsLink(machine) || name.Length is < 1 or > 63 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_')) continue;
            foreach (string dayDir in Directory.EnumerateDirectories(machine))
            {
                if (!DateTime.TryParseExact(Path.GetFileName(dayDir), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var day) || !SafeTree(dayDir)) continue;
                foreach (string part in Directory.EnumerateFiles(dayDir, "*.part", SearchOption.AllDirectories))
                {
                    if (File.GetLastWriteTimeUtc(part) >= DateTime.UtcNow.AddDays(-1)) continue;
                    File.Delete(part);
                    Console.WriteLine("REMOVED " + part);
                    removed++;
                }
                if (day >= cutoff || Directory.EnumerateFiles(dayDir, "*.part", SearchOption.AllDirectories).Any()) continue;
                Directory.Delete(dayDir, true);
                Console.WriteLine("REMOVED " + dayDir);
                removed++;
            }
        }
        Console.WriteLine("CLEANED " + removed);
        return 0;
    }
}
