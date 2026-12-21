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
        if (settings == null) throw new IOException("No valid cached settings");
        if (!settings.Recording) throw new IOException("Recording disabled in settings");
        if (seconds < 1 || seconds > 3600) throw new IOException("Duration must be between 1 and 3600 seconds");
        int grid = settings.FragmentSeconds;
        if (grid < 1 || grid > 86400 || 86400 % grid != 0) throw new IOException("Invalid fragment duration in settings");
        string app = AppDomain.CurrentDomain.BaseDirectory;
        string ffmpeg = Path.Combine(app, "tools", "ffmpeg.exe");
        if (!File.Exists(ffmpeg)) throw new IOException("Local tools\\ffmpeg.exe is missing");
        string queue = Path.Combine(app, "buffer");
        Directory.CreateDirectory(queue);
        string prefix = (screen ? "screen-" : "synthetic-") + Guid.NewGuid().ToString("N").Substring(0, 24) + "-";
        string pattern = Path.Combine(queue, prefix + "%06d.raw");
        string fps = settings.Fps.ToString("G29", CultureInfo.InvariantCulture);
        string bitrate = settings.Bitrate.ToString(CultureInfo.InvariantCulture);
        string bufferSize = (settings.Bitrate * 2).ToString(CultureInfo.InvariantCulture);
        string frames = Decimal.Ceiling(settings.Fps * seconds).ToString(CultureInfo.InvariantCulture);
        string source = screen ? "-f gdigrab -framerate " + (settings.Fps < 1 ? "5" : fps) + " -draw_mouse 1 -i desktop" :
            "-f lavfi -i testsrc2=size=320x180:rate=" + fps;
        string filter = screen && settings.Fps < 1 ? " -vf fps=" + fps + ":round=up -fps_mode passthrough" : "";
        string arguments = "-hide_banner -loglevel error -nostdin -y " + source + filter +
            " -frames:v " + frames +
            " -an -c:v libx264 -preset ultrafast -pix_fmt yuv420p -b:v " + bitrate + " -maxrate " + bitrate +
            " -bufsize " + bufferSize +
            " -g 1 -flush_packets 1 -f segment -segment_time " + grid.ToString(CultureInfo.InvariantCulture) +
            " -segment_format matroska -segment_format_options live=1:cluster_time_limit=1000:flush_packets=1 \"" + pattern + "\"";
        var info = new ProcessStartInfo(ffmpeg, arguments);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.WorkingDirectory = Path.Combine(app, "tools");
        using (var process = Process.Start(info))
        {
            process.WaitForExit();
            if (process.ExitCode != 0) throw new IOException("FFmpeg exited " + process.ExitCode + "; unfinished files kept in " + queue);
        }
        string[] raw = Directory.GetFiles(queue, prefix + "*.raw");
        if (raw.Length == 0) throw new IOException("FFmpeg produced no fragments");
        Array.Sort(raw, StringComparer.Ordinal);
        foreach (string path in raw)
        {
            string final = Path.Combine(queue, prefix + Guid.NewGuid().ToString("N") + ".mkv");
            File.Move(path, final);
            Console.WriteLine("CLOSED " + final);
        }
    }
}
