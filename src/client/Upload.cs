using System;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

internal static class Upload
{
    private const long Limit = 4L * 1024 * 1024 * 1024;

    public static void Send(string host, int port, string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        int separator = stem.LastIndexOf('-');
        Guid id;
        if (!String.Equals(Path.GetExtension(path), ".mkv", StringComparison.OrdinalIgnoreCase) || separator < 0 ||
            !Guid.TryParseExact(stem.Substring(separator + 1), "N", out id))
            throw new IOException("Expected MKV filename ending in -<32-digit UUID>.mkv");
        string key = id.ToString("N");
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var sha = SHA256.Create())
        using (var client = new TcpClient())
        {
            long size = file.Length;
            if (size <= 0 || size > Limit) throw new IOException("Invalid file size");
            string hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
            file.Position = 0;
            var pending = client.BeginConnect(host, port, null, null);
            using (pending.AsyncWaitHandle)
                if (!pending.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException("Connection timed out");
            client.EndConnect(pending);
            client.ReceiveTimeout = 30000;
            client.SendTimeout = 30000;
            using (var stream = client.GetStream())
            {
                string header = String.Format(CultureInfo.InvariantCulture, "KIWI/1 PUT {0} {1} {2} {3}\n", Environment.MachineName, key, size, hash);
                byte[] bytes = Encoding.ASCII.GetBytes(header);
                stream.Write(bytes, 0, bytes.Length);
                byte[] buffer = new byte[65536];
                long remaining = size;
                while (remaining > 0)
                {
                    int count = file.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                    if (count == 0) throw new EndOfStreamException("Source file changed");
                    stream.Write(buffer, 0, count);
                    remaining -= count;
                }
                var response = new StringBuilder();
                int value = -1;
                while (response.Length < 256 && (value = stream.ReadByte()) != -1 && value != '\n') response.Append((char)value);
                string expected = "KIWI/1 STORED " + key + " " + hash;
                if (value != '\n' || response.ToString() != expected) throw new IOException("Invalid or rejected server confirmation: " + response);
                Console.WriteLine("STORED " + key + " " + hash);
            }
        }
    }
}
