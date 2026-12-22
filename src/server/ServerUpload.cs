using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

internal static class ServerUpload
{
    private const long Limit = 4L * 1024 * 1024 * 1024;
    private static readonly object PublishLock = new();

    private static string HashFile(string path)
    {
        using var sha = SHA256.Create();
        using var file = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(file)).ToLowerInvariant();
    }

    private static string FindExisting(string machineDir, string key)
    {
        if (!Directory.Exists(machineDir)) return null;
        foreach (string dayDir in Directory.GetDirectories(machineDir))
        {
            string candidate = Path.Combine(dayDir, key + ".mkv");
            if (File.Exists(candidate)) return candidate;
            candidate = Directory.EnumerateFiles(dayDir, "*-" + key + ".mkv").FirstOrDefault();
            if (candidate != null) return candidate;
        }
        return null;
    }

    public static bool HandleLive(string[] fields, NetworkStream stream, string storage)
    {
        if (fields.Length != 7 || fields[2].Length is < 1 or > 63 ||
            !fields[2].All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_') ||
            !Guid.TryParseExact(fields[3], "N", out var id) ||
            !DateTime.TryParseExact(fields[4], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
            !long.TryParse(fields[5], NumberStyles.None, CultureInfo.InvariantCulture, out var offset) || offset < 0 ||
            !int.TryParse(fields[6], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 0 || count > 65536 || offset > Limit - count)
            return false;
        byte[] buffer = new byte[count];
        stream.ReadExactly(buffer);
        using var storageLock = new FileStream(Path.Combine(storage, ".kiwi-storage.lock"), FileMode.Open, FileAccess.Read, FileShare.Read);
        string key = id.ToString("N");
        lock (PublishLock)
        {
            string machine = Path.Combine(storage, fields[2]);
            if (FindExisting(machine, key) != null)
            {
                stream.Write(Encoding.ASCII.GetBytes("KIWI/1 FINAL\n"));
                return true;
            }
            string folder = Path.Combine(machine, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(folder);
            string partial = Path.Combine(folder, key + ".live.part");
            using var file = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            if (count > 0 && offset == file.Length)
            {
                file.Position = offset;
                file.Write(buffer);
                file.Flush(true);
            }
            stream.Write(Encoding.ASCII.GetBytes("KIWI/1 SIZE " + file.Length.ToString(CultureInfo.InvariantCulture) + "\n"));
        }
        return true;
    }

    public static bool Handle(string[] fields, NetworkStream stream, string storage)
    {
        bool dated = fields.Length == 7 && fields[1] == "PUT2";
        if ((!dated && (fields.Length != 6 || fields[1] != "PUT")) || fields[0] != "KIWI/1" ||
            fields[2].Length is < 1 or > 63 || !fields[2].All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_') ||
            !Guid.TryParseExact(fields[3], "N", out var id) ||
            !long.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length < 1 || length > Limit ||
            fields[5].Length != 64 || !fields[5].All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
            return false;
        DateTime recorded = DateTime.Now;
        if (dated && !DateTime.TryParseExact(fields[6], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out recorded)) return false;
        using var storageLock = new FileStream(Path.Combine(storage, ".kiwi-storage.lock"), FileMode.Open, FileAccess.Read, FileShare.Read);
        string key = id.ToString("N");
        string folder = Path.Combine(storage, fields[2], recorded.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        string targetPath = Path.Combine(folder, dated ? fields[2] + "-" + recorded.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture) + "-" + key + ".mkv" : key + ".mkv");
        string tempPath = Path.Combine(folder, key + "." + Guid.NewGuid().ToString("N") + ".part");
        try
        {
            using (var target = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[65536];
                long remaining = length;
                while (remaining > 0)
                {
                    int count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (count == 0) throw new EndOfStreamException("Transfer interrupted");
                    target.Write(buffer, 0, count);
                    remaining -= count;
                }
                target.Flush(true);
            }
            string actual = HashFile(tempPath);
            if (actual != fields[5]) throw new IOException("Checksum mismatch");
            lock (PublishLock)
            {
                string machineDir = Path.Combine(storage, fields[2]);
                string existing = FindExisting(machineDir, key);
                if (existing != null)
                {
                    if (HashFile(existing) != actual) throw new IOException("Identifier conflict");
                }
                else File.Move(tempPath, targetPath);
                foreach (string dayDir in Directory.GetDirectories(machineDir))
                {
                    string partial = Path.Combine(dayDir, key + ".live.part");
                    if (File.Exists(partial)) File.Delete(partial);
                }
            }
            byte[] response = Encoding.ASCII.GetBytes("KIWI/1 STORED " + key + " " + actual + "\n");
            stream.Write(response);
            Console.WriteLine("STORED " + fields[2] + " " + key);
            return true;
        }
        finally { if (File.Exists(tempPath)) File.Delete(tempPath); }
    }
}
