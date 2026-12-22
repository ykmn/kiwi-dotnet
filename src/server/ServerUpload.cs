using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

internal static class ServerUpload
{
    private const long Limit = 4L * 1024 * 1024 * 1024;

    private static string HashFile(string path)
    {
        using var sha = SHA256.Create();
        using var file = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(file)).ToLowerInvariant();
    }

    public static bool Handle(string[] fields, NetworkStream stream, string storage)
    {
        if (fields.Length != 6 || fields[0] != "KIWI/1" || fields[1] != "PUT" ||
            fields[2].Length is < 1 or > 63 || !fields[2].All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_') ||
            !Guid.TryParseExact(fields[3], "N", out var id) ||
            !long.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length < 1 || length > Limit ||
            fields[5].Length != 64 || !fields[5].All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f'))
            return false;
        string key = id.ToString("N");
        string folder = Path.Combine(storage, fields[2], DateTime.Now.ToString("yyyy-MM-dd"));
        Directory.CreateDirectory(folder);
        string targetPath = Path.Combine(folder, key + ".mkv");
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
            if (File.Exists(targetPath))
            {
                if (HashFile(targetPath) != actual) throw new IOException("Identifier conflict");
            }
            else File.Move(tempPath, targetPath);
            byte[] response = Encoding.ASCII.GetBytes("KIWI/1 STORED " + key + " " + actual + "\n");
            stream.Write(response);
            Console.WriteLine("STORED " + fields[2] + " " + key);
            return true;
        }
        finally { if (File.Exists(tempPath)) File.Delete(tempPath); }
    }
}
