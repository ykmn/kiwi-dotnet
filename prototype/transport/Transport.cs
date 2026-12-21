using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

// Experimental protocol. A single server process owns its storage directory.
class Transport
{
    const long Limit = 4L * 1024 * 1024 * 1024;
    static readonly Encoding Ascii = Encoding.ASCII;

    static string Hash(string path)
    {
        using (var sha = SHA256.Create())
        using (var file = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
    }
    static void WriteLine(Stream s, string line)
    {
        byte[] bytes = Ascii.GetBytes(line + "\n");
        s.Write(bytes, 0, bytes.Length);
        s.Flush();
    }
    static string ReadLine(Stream s)
    {
        var b = new StringBuilder();
        while (b.Length < 256)
        {
            int c = s.ReadByte();
            if (c < 0) throw new EndOfStreamException();
            if (c == 10) return b.ToString();
            if (c < 32 || c > 126) throw new IOException("Invalid header");
            b.Append((char)c);
        }
        throw new IOException("Header too long");
    }
    static void CopyExactly(Stream input, Stream output, long remaining)
    {
        var buffer = new byte[65536];
        while (remaining > 0)
        {
            int n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (n == 0) throw new EndOfStreamException("Transfer interrupted");
            output.Write(buffer, 0, n);
            remaining -= n;
        }
    }
    static void Enqueue(string queue, string path)
    {
        Directory.CreateDirectory(queue);
        string id = Guid.NewGuid().ToString("N");
        string partial = Path.Combine(queue, id + ".tmp");
        string ready = Path.Combine(queue, id + ".mkv");
        try
        {
            using (var source = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (source.Length <= 0 || source.Length > Limit) throw new IOException("Invalid file size");
                CopyExactly(source, target, source.Length);
                target.Flush(true);
            }
            File.Move(partial, ready);
            Console.WriteLine("QUEUED " + id);
        }
        finally { if (File.Exists(partial)) File.Delete(partial); }
    }
    static void Send(string host, int port, string queue)
    {
        Directory.CreateDirectory(queue);
        string[] files = Directory.GetFiles(queue, "*.mkv");
        Array.Sort(files, StringComparer.Ordinal);
        foreach (string path in files)
        {
            string id = Path.GetFileNameWithoutExtension(path);
            Guid parsed;
            if (!Guid.TryParseExact(id, "N", out parsed)) throw new IOException("Invalid queue filename: " + id);
            // FileShare.Read denies modifications or deletion during hashing and transfer.
            using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create())
            using (var client = new TcpClient())
            {
                long length = file.Length;
                if (length <= 0 || length > Limit) throw new IOException("Invalid file size");
                string hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
                file.Position = 0;
                client.ReceiveTimeout = 15000; client.SendTimeout = 15000;
                client.Connect(host, port);
                using (var stream = client.GetStream())
                {
                    WriteLine(stream, "KIWI1 " + id + " " + length + " " + hash);
                    CopyExactly(file, stream, length);
                    string result = ReadLine(stream);
                    if (result != "OK " + id + " " + hash) throw new IOException("Server rejected transfer: " + result);
                }
            }
            File.Delete(path);
            Console.WriteLine("ACK " + id);
        }
    }
    static void Watch(string host, int port, string queue)
    {
        while (true)
        {
            try { Send(host, port, queue); }
            catch (Exception ex) { Console.Error.WriteLine("RETRY: " + ex.Message); }
            Thread.Sleep(2000);
        }
    }
    static void ServeOne(TcpClient client, string storage)
    {
        client.ReceiveTimeout = 15000; client.SendTimeout = 15000;
        string partial = null;
        try
        {
            using (var stream = client.GetStream())
            {
                string[] fields = ReadLine(stream).Split(' ');
                Guid id; long size;
                if (fields.Length != 4 || fields[0] != "KIWI1" || !Guid.TryParseExact(fields[1], "N", out id) ||
                    !Int64.TryParse(fields[2], out size) || size <= 0 || size > Limit || fields[3].Length != 64)
                    throw new IOException("Invalid request");
                string key = id.ToString("N");
                string final = Path.Combine(storage, key + ".mkv");
                partial = Path.Combine(storage, key + "." + Guid.NewGuid().ToString("N") + ".part");
                using (var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    CopyExactly(stream, target, size);
                    target.Flush(true);
                }
                string hash = Hash(partial);
                if (!String.Equals(hash, fields[3], StringComparison.Ordinal)) throw new IOException("Hash mismatch");
                if (File.Exists(final))
                {
                    if (Hash(final) != hash) { WriteLine(stream, "CONFLICT " + key); return; }
                    File.Delete(partial); partial = null;
                }
                else
                {
                    File.Move(partial, final); partial = null;
                }
                WriteLine(stream, "OK " + key + " " + hash);
                Console.WriteLine("STORED " + key);
            }
        }
        finally { if (partial != null && File.Exists(partial)) File.Delete(partial); }
    }
    static void Server(string address, int port, string storage)
    {
        Directory.CreateDirectory(storage);
        var listener = new TcpListener(IPAddress.Parse(address), port);
        listener.Start();
        Console.WriteLine("LISTENING " + address + ":" + port);
        try
        {
            while (true)
            {
                using (var client = listener.AcceptTcpClient())
                {
                    try { ServeOne(client, storage); }
                    catch (Exception ex) { Console.Error.WriteLine("REQUEST ERROR: " + ex.Message); }
                }
            }
        }
        finally { listener.Stop(); }
    }
    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 3 && args[0] == "enqueue") Enqueue(args[1], args[2]);
            else if (args.Length == 4 && args[0] == "send") Send(args[1], Int32.Parse(args[2]), args[3]);
            else if (args.Length == 4 && args[0] == "watch") Watch(args[1], Int32.Parse(args[2]), args[3]);
            else if (args.Length == 4 && args[0] == "serve") Server(args[1], Int32.Parse(args[2]), args[3]);
            else { Console.Error.WriteLine("Usage: Transport enqueue QUEUE FILE | send HOST PORT QUEUE | watch HOST PORT QUEUE | serve IP PORT STORAGE"); return 2; }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("ERROR: " + ex.Message); return 1; }
    }
}

