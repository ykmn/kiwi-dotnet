using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

// Laboratory protocol: no authentication or encryption; use on loopback or isolated networks only.
class LiveTransport
{
    const int ChunkSize = 65536;
    const long MaxFile = 4L * 1024 * 1024 * 1024;
    static readonly object LocksGuard = new object();
    static readonly Dictionary<string, object> Locks = new Dictionary<string, object>();
    static readonly Encoding Ascii = Encoding.ASCII;

    static string FfmpegPath()
    {
        string path = Environment.GetEnvironmentVariable("KIWI_FFMPEG");
        return String.IsNullOrEmpty(path) ? "ffmpeg" : path;
    }
    static object LockFor(string id)
    {
        lock (LocksGuard) { if (!Locks.ContainsKey(id)) Locks.Add(id, new object()); return Locks[id]; }
    }
    static void Line(Stream s, string text)
    {
        byte[] bytes = Ascii.GetBytes(text + "\n"); s.Write(bytes, 0, bytes.Length); s.Flush();
    }
    static string ReadLine(Stream s)
    {
        var line = new StringBuilder();
        while (line.Length < 256)
        {
            int c = s.ReadByte();
            if (c < 0) throw new EndOfStreamException();
            if (c == 10) return line.ToString();
            if (c < 32 || c > 126) throw new IOException("invalid header");
            line.Append((char)c);
        }
        throw new IOException("header too long");
    }
    static void ReadExactly(Stream s, byte[] buffer, int count)
    {
        int offset = 0;
        while (offset < count) { int n = s.Read(buffer, offset, count - offset); if (n == 0) throw new EndOfStreamException(); offset += n; }
    }
    static string FileHash(string path)
    {
        using (var file = File.OpenRead(path)) using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
    }
    static string Id(string value)
    {
        Guid id; if (!Guid.TryParseExact(value, "N", out id)) throw new IOException("invalid id"); return id.ToString("N");
    }
    static void Handle(TcpClient client, string directory)
    {
        client.ReceiveTimeout = 15000; client.SendTimeout = 15000;
        using (var s = client.GetStream())
        {
            string[] p = ReadLine(s).Split(' ');
            if (p.Length < 2) throw new IOException("invalid command");
            string id = Id(p[1]);
            string tmp = Path.Combine(directory, id + ".part");
            string final = Path.Combine(directory, id + ".mkv");
            if (p[0] == "HEAD" && p.Length == 2)
            {
                lock (LockFor(id))
                {
                    string path = File.Exists(final) ? final : tmp;
                    long size = File.Exists(path) ? new FileInfo(path).Length : 0;
                    Line(s, "SIZE " + size);
                }
            }
            else if (p[0] == "RESET" && p.Length == 2)
            {
                lock (LockFor(id))
                {
                    if (File.Exists(final)) throw new IOException("already finalized");
                    if (File.Exists(tmp)) File.Delete(tmp);
                    Line(s, "RESET " + id);
                }
            }
            else if (p[0] == "PUT" && p.Length == 4)
            {
                long offset; int count;
                if (!Int64.TryParse(p[2], out offset) || !Int32.TryParse(p[3], out count) || offset < 0 || count < 1 || count > ChunkSize || offset > MaxFile - count) throw new IOException("invalid chunk");
                byte[] data = new byte[count]; ReadExactly(s, data, count);
                lock (LockFor(id))
                {
                    string path = File.Exists(final) ? final : tmp;
                    using (var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
                    {
                        if (offset > file.Length) throw new IOException("missing bytes");
                        int already = (int)Math.Min(count, file.Length - offset);
                        if (already > 0)
                        {
                            byte[] old = new byte[already]; file.Position = offset; ReadExactly(file, old, already);
                            for (int i = 0; i < already; i++) if (old[i] != data[i]) throw new IOException("chunk conflict");
                        }
                        if (already < count)
                        {
                            if (path == final) throw new IOException("finalized file");
                            file.Position = offset + already; file.Write(data, already, count - already); file.Flush(true);
                        }
                        Line(s, "SIZE " + file.Length);
                    }
                }
            }
            else if (p[0] == "FIN" && p.Length == 4)
            {
                long size;
                if (!Int64.TryParse(p[2], out size) || size <= 0 || size > MaxFile || p[3].Length != 64) throw new IOException("invalid final request");
                lock (LockFor(id))
                {
                    string path = File.Exists(final) ? final : tmp;
                    if (!File.Exists(path) || new FileInfo(path).Length != size || FileHash(path) != p[3]) { Line(s, path == final ? "CONFLICT" : "REWIND"); return; }
                    if (path == tmp) File.Move(tmp, final);
                    Line(s, "OK " + id + " " + p[3]);
                }
            }
            else throw new IOException("invalid command");
        }
    }
    static void Serve(string address, int port, string directory)
    {
        Directory.CreateDirectory(directory);
        var listener = new TcpListener(IPAddress.Parse(address), port); listener.Start();
        Console.WriteLine("LISTENING " + address + ":" + port);
        while (true)
        {
            TcpClient client = listener.AcceptTcpClient();
            ThreadPool.QueueUserWorkItem(delegate(object ignored) {
                using (client) { try { Handle(client, directory); } catch (Exception ex) { Console.Error.WriteLine("REQUEST: " + ex.Message); } }
            });
        }
    }
    static string Request(string host, int port, string header, byte[] bytes, int count)
    {
        using (var client = new TcpClient())
        {
            client.ReceiveTimeout = 15000; client.SendTimeout = 15000; client.Connect(host, port);
            using (var s = client.GetStream())
            {
                Line(s, header); if (count > 0) { s.Write(bytes, 0, count); s.Flush(); }
                return ReadLine(s);
            }
        }
    }
    static long Size(string host, int port, string id)
    {
        string[] fields = Request(host, port, "HEAD " + id, null, 0).Split(' ');
        long size; if (fields.Length != 2 || fields[0] != "SIZE" || !Int64.TryParse(fields[1], out size) || size < 0 || size > MaxFile) throw new IOException("bad size response");
        return size;
    }
    // One transfer attempt; closed=false permits a file that is still growing.
    static void Upload(string host, int port, string path, bool closed)
    {
        UploadAttempt(host, port, path, closed, true);
    }
    static void Reset(string host, int port, string id)
    {
        if (Request(host, port, "RESET " + id, null, 0) != "RESET " + id) throw new IOException("reset failed");
    }
    static void UploadAttempt(string host, int port, string path, bool closed, bool canReset)
    {
        string id = Id(Path.GetFileNameWithoutExtension(path));
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            long offset = Size(host, port, id);
            if (offset > file.Length) { if (!closed || !canReset) throw new IOException("server ahead of local file"); Reset(host, port, id); offset = 0; canReset = false; }
            byte[] data = new byte[ChunkSize];
            while (offset < file.Length)
            {
                file.Position = offset; int count = file.Read(data, 0, (int)Math.Min(data.Length, file.Length - offset));
                if (count == 0) break;
                string response = Request(host, port, "PUT " + id + " " + offset + " " + count, data, count);
                string[] fields = response.Split(' '); long received;
                if (fields.Length != 2 || fields[0] != "SIZE" || !Int64.TryParse(fields[1], out received) || received != offset + count) throw new IOException("unexpected chunk response");
                offset = received;
            }
        }
        if (closed)
        {
            long length = new FileInfo(path).Length; string hash = FileHash(path);
            string answer = Request(host, port, "FIN " + id + " " + length + " " + hash, null, 0);
            if (answer == "REWIND" && canReset) { Reset(host, port, id); UploadAttempt(host, port, path, true, false); return; }
            if (answer != "OK " + id + " " + hash) throw new IOException("final response mismatch: " + answer);
            File.Delete(path); Console.WriteLine("ACK " + id);
        }
    }
    // Derive a stable recovery ID, distinct from the original live upload ID.
    static string RecoveryId(string id)
    {
        id = Id(id);
        int first = Int32.Parse(id.Substring(0, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (first ^ 8).ToString("x", CultureInfo.InvariantCulture) + id.Substring(1);
    }
    static void Recover(string queue)
    {
        Directory.CreateDirectory(queue);
        // A .done marker means remux succeeded before the source was renamed.
        foreach (string marker in Directory.GetFiles(queue, "*.done"))
        {
            string id = Id(Path.GetFileNameWithoutExtension(marker));
            string repair = Path.Combine(queue, RecoveryId(id) + ".repair");
            string output = Path.Combine(queue, RecoveryId(id) + ".mkv");
            if (File.Exists(repair))
            {
                if (File.Exists(output)) throw new IOException("recovery name collision: " + output);
                File.Move(repair, output);
            }
            // Preserve marker until a later cleanup: it records that recovery was already attempted.
        }
        foreach (string original in Directory.GetFiles(queue, "*.open"))
        {
            // Refuse to recover a file still held by an encoder from a previous run.
            using (var exclusive = new FileStream(original, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            string id = Id(Path.GetFileNameWithoutExtension(original));
            string repair = Path.Combine(queue, RecoveryId(id) + ".repair");
            string output = Path.Combine(queue, RecoveryId(id) + ".mkv");
            string marker = Path.Combine(queue, id + ".done");
            if (File.Exists(output) || File.Exists(marker)) throw new IOException("recovery name collision: " + original);
            if (File.Exists(repair)) File.Delete(repair);
            string arguments = "-hide_banner -loglevel error -y -i \"" + Path.GetFullPath(original) + "\" -map 0:v:0 -c copy -f matroska \"" + Path.GetFullPath(repair) + "\"";
            var info = new ProcessStartInfo(FfmpegPath(), arguments); info.UseShellExecute = false; info.CreateNoWindow = true;
            using (var process = Process.Start(info)) { process.WaitForExit(); if (process.ExitCode != 0) throw new IOException("cannot recover " + original); }
            if (!File.Exists(repair) || new FileInfo(repair).Length == 0) throw new IOException("empty recovery: " + original);
            using (var file = new FileStream(repair, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) file.Flush(true);
            File.Move(original, marker);
            File.Move(repair, output);
            Console.WriteLine("RECOVERED " + id + " " + RecoveryId(id));
        }
    }
    static void Drain(string host, int port, string queue, int seconds)
    {
        if (seconds < 1) throw new IOException("invalid drain timeout");
        Directory.CreateDirectory(queue);
        DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            string[] pending = Directory.GetFiles(queue, "*.mkv");
            if (pending.Length == 0) return;
            foreach (string path in pending)
            {
                try { Upload(host, port, path, true); }
                catch (Exception ex) { Console.Error.WriteLine("RETRY " + Path.GetFileName(path) + ": " + ex.Message); }
            }
            if (Directory.GetFiles(queue, "*.mkv").Length == 0) return;
            if (DateTime.UtcNow >= deadline) throw new IOException("drain timeout");
            Thread.Sleep(500);
        }
    }
    static volatile bool Running;
    static volatile bool Producing;
    static Process CurrentProcess;
    static readonly object ProcessLock = new object();
    static void TransferWorker(string host, int port, string queue, bool current)
    {
        while (Running)
        {
            try
            {
                string[] paths = Directory.GetFiles(queue, current ? "*.open" : "*.mkv");
                Array.Sort(paths, StringComparer.Ordinal);
                foreach (string path in paths)
                {
                    if (!Running) break;
                    try { Upload(host, port, path, !current); }
                    catch (Exception ex) { Console.Error.WriteLine("RETRY " + Path.GetFileName(path) + ": " + ex.Message); }
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("QUEUE: " + ex.Message); }
            Thread.Sleep(500);
        }
    }
    static void CloseCompleted(string queue, string prefix, bool all)
    {
        string[] paths = Directory.GetFiles(queue, prefix + "*.open");
        Array.Sort(paths, StringComparer.Ordinal);
        int count = all ? paths.Length : Math.Max(0, paths.Length - 1);
        for (int i = 0; i < count; i++)
        {
            string id = Id(Path.GetFileNameWithoutExtension(paths[i]));
            try
            {
                File.Move(paths[i], Path.Combine(queue, id + ".mkv"));
                Console.WriteLine("CLOSED " + id + " " + DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture));
            }
            catch (FileNotFoundException) { }
        }
    }
    static void Record(string source, string fps, int grid, string host, int port, string queue, int seconds)
    {
        double rate;
        if ((source != "synthetic" && source != "screen") || !Double.TryParse(fps, NumberStyles.Float, CultureInfo.InvariantCulture, out rate) || rate < 0.2 || rate > 20 || grid < 2 || grid > 86400 || 86400 % grid != 0 || seconds < 1)
            throw new IOException("invalid record parameters; grid must divide one day");
        Directory.CreateDirectory(queue);
        Recover(queue);
        Running = true; Producing = true;
        var live = new Thread(delegate() { TransferWorker(host, port, queue, true); });
        var backlog = new Thread(delegate() { TransferWorker(host, port, queue, false); });
        live.IsBackground = true; backlog.IsBackground = true; live.Start(); backlog.Start();
        string prefix = Guid.NewGuid().ToString("N").Substring(0, 24);
        Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e) {
            e.Cancel = true; Producing = false;
            lock (ProcessLock) { if (CurrentProcess != null && !CurrentProcess.HasExited) { try { CurrentProcess.StandardInput.WriteLine("q"); } catch (IOException) { } } }
        };
        try
        {
            string captureRate = rate < 1 ? "5" : fps;
            string input = source == "screen" ? "-f gdigrab -framerate " + captureRate + " -draw_mouse 1 -i desktop" : "-re -f lavfi -i testsrc2=size=320x180:rate=" + captureRate;
            string filter = rate < 1 ? " -vf fps=" + fps + ":round=up -fps_mode passthrough" : "";
            string pattern = Path.Combine(queue, prefix + "%08d.open");
            string arguments = "-hide_banner -loglevel error -y " + input + filter + " -map 0:v:0 -an -c:v libx264 -preset ultrafast -tune zerolatency -pix_fmt yuv420p -g 1 -flush_packets 1 -f segment -segment_time " + grid.ToString(CultureInfo.InvariantCulture) + " -segment_atclocktime 1 -reset_timestamps 1 -segment_format matroska -segment_format_options live=1:cluster_time_limit=1000:flush_packets=1 \"" + Path.GetFullPath(pattern) + "\"";
            var info = new ProcessStartInfo(FfmpegPath(), arguments); info.UseShellExecute = false; info.RedirectStandardInput = true; info.CreateNoWindow = true;
            Console.WriteLine("START " + prefix + " " + DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture));
            using (var process = Process.Start(info))
            {
                lock (ProcessLock) { CurrentProcess = process; }
                DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
                bool requested = false;
                while (!process.WaitForExit(100))
                {
                    CloseCompleted(queue, prefix, false);
                    if (!requested && (!Producing || DateTime.UtcNow >= deadline))
                    {
                        try { process.StandardInput.WriteLine("q"); process.StandardInput.Flush(); }
                        catch (IOException) { }
                        requested = true;
                    }
                }
                lock (ProcessLock) { CurrentProcess = null; }
                if (process.ExitCode != 0) throw new IOException("ffmpeg exited " + process.ExitCode + "; unfinished files kept");
            }
            CloseCompleted(queue, prefix, true);
        }
        finally { Producing = false; Running = false; live.Join(20000); backlog.Join(20000); }
    }
    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 4 && args[0] == "serve") Serve(args[1], Int32.Parse(args[2]), args[3]);
            else if (args.Length == 5 && args[0] == "drain") Drain(args[1], Int32.Parse(args[2]), args[3], Int32.Parse(args[4]));
            else if (args.Length == 2 && args[0] == "recover") Recover(args[1]);
            else if (args.Length == 8 && args[0] == "record") Record(args[1], args[2], Int32.Parse(args[3]), args[4], Int32.Parse(args[5]), args[6], Int32.Parse(args[7]));
            else if (args.Length == 5 && args[0] == "upload") Upload(args[1], Int32.Parse(args[2]), args[3], args[4] == "closed");
            else { Console.Error.WriteLine("serve IP PORT DIR | drain HOST PORT QUEUE TIMEOUT_SECONDS | recover QUEUE | upload HOST PORT FILE open|closed | record synthetic|screen FPS GRID_SECONDS HOST PORT QUEUE DURATION_SECONDS"); return 2; }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine("ERROR: " + ex.Message); return 1; }
    }
}















