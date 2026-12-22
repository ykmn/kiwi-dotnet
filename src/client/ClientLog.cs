using System;
using System.IO;
using System.Text;
using System.Threading;

internal static class ClientLog
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);
    private static string directory;
    private static readonly object Gate = new object();

    public static void Initialize(string dataDirectory)
    {
        directory = Path.Combine(dataDirectory, "log");
        uint previous = SetErrorMode(0x0001 | 0x0002 | 0x8000);
        SetErrorMode(previous | 0x0001 | 0x0002 | 0x8000);
    }

    public static void Write(string message)
    {
        try
        {
            if (directory == null) return;
            DateTime now = DateTime.Now;
            string line = now.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) +
                " [" + System.Diagnostics.Process.GetCurrentProcess().ProcessName + "] " + message + Environment.NewLine;
            byte[] bytes = new UTF8Encoding(false).GetBytes(line);
            lock (Gate)
            {
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".log");
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
                            stream.Write(bytes, 0, bytes.Length);
                        break;
                    }
                    catch (IOException) { if (attempt >= 19) throw; Thread.Sleep(50); }
                }
            }
        }
        catch (Exception) { /* Logging must never interrupt recording or show a dialog. */ }
    }

    public static void CaptureConsole()
    {
        Console.SetOut(new LogWriter(Console.Out, "INFO"));
        Console.SetError(new LogWriter(Console.Error, "ERROR"));
    }

    private sealed class LogWriter : TextWriter
    {
        private readonly TextWriter original;
        private readonly string level;
        public LogWriter(TextWriter original, string level) { this.original = original; this.level = level; }
        public override Encoding Encoding { get { return original.Encoding; } }
        public override void WriteLine(string value) { original.WriteLine(value); ClientLog.Write(level + " " + value); }
        public override void Flush() { original.Flush(); }
    }
}
