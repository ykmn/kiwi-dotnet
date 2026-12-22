using System;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

internal static class Upload
{
    private const long Limit = 4L * 1024 * 1024 * 1024;

    private static long LiveRequest(string host, int port, string id, string stamp, long offset, byte[] data, int count)
    {
        using (var client = new TcpClient())
        {
            var pending = client.BeginConnect(host, port, null, null);
            using (pending.AsyncWaitHandle)
                if (!pending.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException("Connection timed out");
            client.EndConnect(pending);
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 5000;
            using (var stream = client.GetStream())
            {
                string header = String.Format(CultureInfo.InvariantCulture, "KIWI/1 LIVE {0} {1} {2} {3} {4}\n", Environment.MachineName, id, stamp, offset, count);
                byte[] bytes = Encoding.ASCII.GetBytes(header);
                stream.Write(bytes, 0, bytes.Length);
                if (count > 0) stream.Write(data, 0, count);
                var response = new StringBuilder();
                int value = -1;
                while (response.Length < 100 && (value = stream.ReadByte()) != -1 && value != '\n') response.Append((char)value);
                if (value != '\n') throw new IOException("Invalid live response");
                if (response.ToString() == "KIWI/1 FINAL") return -1;
                const string prefix = "KIWI/1 SIZE ";
                long size;
                if (!response.ToString().StartsWith(prefix, StringComparison.Ordinal) ||
                    !Int64.TryParse(response.ToString().Substring(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out size) || size < 0 || size > Limit)
                    throw new IOException("Invalid live response");
                return size;
            }
        }
    }

    public static void SendCurrent(string host, int port, string path)
    {
        string id = Recorder.RawId(path);
        string stamp = File.GetCreationTime(path).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            long offset = LiveRequest(host, port, id, stamp, 0, null, 0);
            long available = file.Length;
            byte[] data = new byte[65536];
            for (int i = 0; i < 64 && offset >= 0 && offset < available; i++)
            {
                file.Position = offset;
                int count = file.Read(data, 0, (int)Math.Min(data.Length, available - offset));
                if (count == 0) break;
                long next = LiveRequest(host, port, id, stamp, offset, data, count);
                if (next >= 0 && next != offset + count) throw new IOException("Live offset mismatch");
                offset = next;
            }
        }
    }

    public static void Send(string host, int port, string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        int separator = stem.LastIndexOf('-');
        Guid id;
        if (!String.Equals(Path.GetExtension(path), ".mkv", StringComparison.OrdinalIgnoreCase) || separator < 0 ||
            !Guid.TryParseExact(stem.Substring(separator + 1), "N", out id))
            throw new IOException("Expected MKV filename ending in -<32-digit UUID>.mkv");
        string key = id.ToString("N");
        int previous = stem.LastIndexOf('-', separator - 1);
        string stamp = previous >= 0 ? stem.Substring(previous + 1, separator - previous - 1) : "";
        DateTime recorded;
        bool dated = DateTime.TryParseExact(stamp, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out recorded);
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
                string header = dated
                    ? String.Format(CultureInfo.InvariantCulture, "KIWI/1 PUT2 {0} {1} {2} {3} {4}\n", Environment.MachineName, key, size, hash, stamp)
                    : String.Format(CultureInfo.InvariantCulture, "KIWI/1 PUT {0} {1} {2} {3}\n", Environment.MachineName, key, size, hash);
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
