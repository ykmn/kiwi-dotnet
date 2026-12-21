using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

internal static class Recorder
{
    public static void Record(Settings settings, int seconds, bool screen)
    {
        if (settings == null) throw new IOException("No valid cached settings");
        if (!settings.Recording) throw new IOException("Recording disabled in settings");
        if (seconds < 1 || seconds > 60) throw new IOException("Duration must be between 1 and 60 seconds");
        string app = AppDomain.CurrentDomain.BaseDirectory;
        string ffmpeg = Path.Combine(app, "tools", "ffmpeg.exe");
        if (!File.Exists(ffmpeg)) throw new IOException("Local tools\\ffmpeg.exe is missing");
        string outputDir = Path.Combine(app, "buffer");
        Directory.CreateDirectory(outputDir);
        string output = Path.Combine(outputDir, (screen ? "screen-" : "synthetic-") + Guid.NewGuid().ToString("N") + ".mkv");
        string fps = settings.Fps.ToString("G29", CultureInfo.InvariantCulture);
        string bitrate = settings.Bitrate.ToString(CultureInfo.InvariantCulture);
        string bufferSize = (settings.Bitrate * 2).ToString(CultureInfo.InvariantCulture);
        string frames = Decimal.Ceiling(settings.Fps * seconds).ToString(CultureInfo.InvariantCulture);
        string source = screen ? "-f gdigrab -framerate " + (settings.Fps < 1 ? "5" : fps) + " -draw_mouse 1 -i desktop" :
            "-f lavfi -i testsrc2=size=320x180:rate=" + fps;
        string filter = screen && settings.Fps < 1 ? " -vf fps=" + fps + ":round=up -fps_mode passthrough" : "";
        string arguments = "-hide_banner -loglevel error -nostdin -n " + source + filter +
            " -frames:v " + frames +
            " -an -c:v libx264 -preset ultrafast -pix_fmt yuv420p -b:v " + bitrate + " -maxrate " + bitrate +
            " -bufsize " + bufferSize + " -f matroska \"" + output + "\"";
        var info = new ProcessStartInfo(ffmpeg, arguments);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.WorkingDirectory = Path.Combine(app, "tools");
        using (var process = Process.Start(info))
        {
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException("FFmpeg exited " + process.ExitCode + "; output may be incomplete: " + output);
        }
        Console.WriteLine("RECORDED " + output);
    }

    public static void RecordSegments(Settings settings, int seconds, bool screen)
    {
        Record(settings, seconds, screen, null, 0);
    }

    public static void RecordLive(Settings settings, int seconds, bool screen, string host, int port)
    {
        Record(settings, seconds, screen, host, port);
    }

    public static void RecordUnbounded(Settings settings, bool screen)
    {
        Record(settings, 0, screen, null, 0);
    }

    public static void UploadPending(string host, int port, string queue)
    {
        TransferPending(host, port, queue);
    }

    public static void Recover()
    {
        string app = AppDomain.CurrentDomain.BaseDirectory;
        string ffmpeg = Path.Combine(app, "tools", "ffmpeg.exe");
        if (!File.Exists(ffmpeg)) throw new IOException("Local tools\\ffmpeg.exe is missing");
        string queue = Path.Combine(app, "buffer");
        if (!Directory.Exists(queue)) return;
        foreach (string original in Directory.GetFiles(queue, "*.raw"))
        {
            try { using (new FileStream(original, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
            catch (IOException) { continue; }
            string id = Path.GetFileNameWithoutExtension(original);
            string done = Path.Combine(queue, id + ".done");
            if (File.Exists(done)) continue;
            string repair = original + ".repair";
            if (File.Exists(repair)) File.Delete(repair);
            string arguments = "-hide_banner -loglevel error -y -i \"" + Path.GetFullPath(original) +
                "\" -map 0:v:0 -c copy -f matroska \"" + Path.GetFullPath(repair) + "\"";
            var info = new ProcessStartInfo(ffmpeg, arguments);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            int exit = 1;
            for (int attempt = 0; attempt < 5 && exit != 0; attempt++)
            {
                if (attempt > 0) System.Threading.Thread.Sleep(400);
                using (var process = Process.Start(info))
                {
                    process.WaitForExit();
                    exit = process.ExitCode;
                }
            }
            if (exit != 0) throw new IOException("Cannot recover " + original);
            if (!File.Exists(repair) || new FileInfo(repair).Length == 0) throw new IOException("Empty recovery: " + original);
            string final = Path.Combine(queue, id.Substring(0, id.Length - 7) + "-" + Guid.NewGuid().ToString("N") + ".mkv");
            File.Move(original, done);
            File.Move(repair, final);
            Console.WriteLine("RECOVERED " + final);
        }
    }

    private static readonly object ProcessLock = new object();
    private static Process CurrentProcess;

    public static void StopRecording()
    {
        lock (ProcessLock)
        {
            if (CurrentProcess != null && !CurrentProcess.HasExited)
            {
                try { CurrentProcess.StandardInput.WriteLine("q"); CurrentProcess.StandardInput.Flush(); }
                catch (IOException) { }
                catch (InvalidOperationException) { }
            }
        }
    }

    private static string CurrentRaw(string queue, string prefix)
    {
        string current = null;
        foreach (string path in Directory.GetFiles(queue, prefix + "*.raw"))
            if (current == null || StringComparer.Ordinal.Compare(path, current) > 0) current = path;
        return current;
    }

    private static void PublishClosed(string queue, string prefix)
    {
        string current = CurrentRaw(queue, prefix);
        foreach (string path in Directory.GetFiles(queue, prefix + "*.raw"))
        {
            if (String.Equals(path, current, StringComparison.Ordinal)) continue;
            string final = Path.Combine(queue, prefix + Guid.NewGuid().ToString("N") + ".mkv");
            try { File.Move(path, final); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            Console.WriteLine("CLOSED " + final);
        }
    }

    private static void TransferPending(string host, int port, string queue)
    {
        string[] pending = Directory.GetFiles(queue, "*.mkv");
        Array.Sort(pending, StringComparer.Ordinal);
        foreach (string file in pending)
        {
            try { Upload.Send(host, port, file); File.Delete(file); }
            catch (Exception ex) { Console.Error.WriteLine("PENDING " + file + " " + ex.Message); }
        }
    }

    private static void TransferWorker(string host, int port, string queue, System.Threading.ManualResetEventSlim producing)
    {
        while (!producing.Wait(1500))
            TransferPending(host, port, queue);
        TransferPending(host, port, queue);
    }

    private static void Record(Settings settings, int seconds, bool screen, string host, int port)
    {
        if (settings == null) throw new IOException("No valid cached settings");
        if (!settings.Recording) throw new IOException("Recording disabled in settings");
        if (seconds < 0 || seconds > 3600) throw new IOException("Duration must be between 0 and 3600 seconds");
        if (host != null && (port < 1 || port > 65535)) throw new IOException("Invalid server port");
        int grid = settings.FragmentSeconds;
        if (grid < 1 || grid > 86400 || 86400 % grid != 0) throw new IOException("Invalid fragment duration in settings");
        string app = AppDomain.CurrentDomain.BaseDirectory;
        string ffmpeg = Path.Combine(app, "tools", "ffmpeg.exe");
        if (!File.Exists(ffmpeg)) throw new IOException("Local tools\\ffmpeg.exe is missing");
        string queue = Path.Combine(app, "buffer");
        Directory.CreateDirectory(queue);
        Recover();
        string prefix = (screen ? "screen-" : "synthetic-") + Guid.NewGuid().ToString("N").Substring(0, 24) + "-";
        string pattern = Path.Combine(queue, prefix + "%06d.raw");
        string fps = settings.Fps.ToString("G29", CultureInfo.InvariantCulture);
        string bitrate = settings.Bitrate.ToString(CultureInfo.InvariantCulture);
        string bufferSize = (settings.Bitrate * 2).ToString(CultureInfo.InvariantCulture);
        string frames = Decimal.Ceiling(settings.Fps * seconds).ToString(CultureInfo.InvariantCulture);
        string source = screen ? "-f gdigrab -framerate " + (settings.Fps < 1 ? "5" : fps) + " -draw_mouse 1 -i desktop" :
            (seconds == 0 || host != null ? "-re " : "") + "-f lavfi -i testsrc2=size=320x180:rate=" + fps;
        string filter = screen && settings.Fps < 1 ? " -vf fps=" + fps + ":round=up -fps_mode passthrough" : "";
        string arguments = "-hide_banner -loglevel error " + (seconds == 0 ? "" : "-nostdin ") + "-y " + source + filter +
            (seconds == 0 ? "" : " -frames:v " + frames) +
            " -an -c:v libx264 -preset ultrafast" + (seconds == 0 || host != null ? " -tune zerolatency" : "") + " -pix_fmt yuv420p -b:v " + bitrate + " -maxrate " + bitrate +
            " -bufsize " + bufferSize +
            " -g 1 -flush_packets 1 -f segment -segment_time " + grid.ToString(CultureInfo.InvariantCulture) +
            " -segment_format matroska -segment_format_options live=1:cluster_time_limit=1000:flush_packets=1 \"" + pattern + "\"";
        var info = new ProcessStartInfo(ffmpeg, arguments);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.WorkingDirectory = Path.Combine(app, "tools");
        if (seconds == 0) info.RedirectStandardInput = true;
        var producing = new System.Threading.ManualResetEventSlim(false);
        System.Threading.Thread worker = null;
        if (host != null)
        {
            worker = new System.Threading.Thread(delegate() { TransferWorker(host, port, queue, producing); });
            worker.IsBackground = true;
            worker.Start();
        }
        try
        {
            using (var process = Process.Start(info))
            {
                lock (ProcessLock) { CurrentProcess = process; }
                while (!process.WaitForExit(500))
                    PublishClosed(queue, prefix);
                lock (ProcessLock) { CurrentProcess = null; }
                if (process.ExitCode != 0) throw new IOException("FFmpeg exited " + process.ExitCode + "; unfinished files kept in " + queue);
            }
            PublishClosed(queue, prefix);
            string[] raw = Directory.GetFiles(queue, prefix + "*.raw");
            if (raw.Length == 0 && host == null) throw new IOException("FFmpeg produced no fragments");
            Array.Sort(raw, StringComparer.Ordinal);
            foreach (string path in raw)
            {
                string final = Path.Combine(queue, prefix + Guid.NewGuid().ToString("N") + ".mkv");
                File.Move(path, final);
                Console.WriteLine("CLOSED " + final);
            }
        }
        finally
        {
            if (worker != null)
            {
                producing.Set();
                worker.Join(20000);
            }
        }
    }
}
