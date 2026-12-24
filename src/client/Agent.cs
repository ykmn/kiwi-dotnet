using System;
using System.IO;
using System.Threading;

internal static class Agent
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    private static string ScreenSize()
    {
        IntPtr previous = IntPtr.Zero;
        try
        {
            try { previous = SetThreadDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { }
            int width = GetSystemMetrics(0), height = GetSystemMetrics(1);
            return width > 0 && height > 0 ? width.ToString(System.Globalization.CultureInfo.InvariantCulture) + "x" + height.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unknown";
        }
        catch (Exception) { return "unknown"; }
        finally { if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
    }

    private static string lastError = "none";
    private static string lastSync = "never";
    private static long droppedFragments;
    private static volatile bool bufferFull;
    private static DateTime retryRecordingAfter = DateTime.MinValue;

    private static bool RecordingRequested(string baseDir, Settings settings)
    {
        try
        {
            string[] fields = File.ReadAllText(Path.Combine(baseDir, "recording-override.txt")).Trim().Split(' ');
            if (fields.Length == 2 && String.Equals(fields[0], settings.Revision, StringComparison.OrdinalIgnoreCase))
            {
                if (fields[1] == "1") return true;
                if (fields[1] == "0") return false;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return settings.Recording;
    }

    private static void WriteStatus(string baseDir, Settings settings, bool recordingActive)
    {
        string queue = Path.Combine(baseDir, "buffer");
        long bytes = 0;
        int files = 0;
        double oldest = 0;
        if (Directory.Exists(queue))
        {
            DateTime now = DateTime.UtcNow;
            foreach (string path in Directory.GetFiles(queue, "*.mkv"))
            {
                try
                {
                    FileInfo info = new FileInfo(path);
                    long length = info.Length;
                    files++;
                    bytes += length;
                    double age = (now - info.LastWriteTimeUtc).TotalSeconds;
                    if (oldest < age) oldest = age;
                }
                catch (FileNotFoundException) { }
            }
        }
        string content = "time: " + DateTimeOffset.Now.ToString("o", System.Globalization.CultureInfo.InvariantCulture) + "\n" +
            "screen_size: " + ScreenSize() + "\n" +
            "generation: " + settings.Revision + "\n" +
            "recording_requested: " + (RecordingRequested(baseDir, settings) ? "1" : "0") + "\n" +
            "recording_active: " + (recordingActive ? "1" : "0") + "\n" +
            "queue_files: " + files.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n" +
            "queue_bytes: " + bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n" +
            "oldest_fragment_seconds: " + ((long)oldest).ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n" +
            "last_sync: " + lastSync + "\n" +
            "last_error: " + lastError + "\n" +
            "dropped_fragments: " + droppedFragments.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n";
        string full = Path.Combine(baseDir, "status.txt");
        string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, content);
        if (File.Exists(full)) File.Replace(temp, full, null);
        else File.Move(temp, full);
    }

    private static void EnforceLimit(string baseDir, string queue)
    {
        string limitPath = Path.Combine(baseDir, "buffer-limit.txt");
        long limit;
        try { limit = Int64.Parse(File.ReadAllText(limitPath).Trim(), System.Globalization.CultureInfo.InvariantCulture); }
        catch (Exception) { bufferFull = false; return; }
        if (limit < 1) { bufferFull = false; return; }
        var files = new System.Collections.Generic.List<string>(Directory.GetFiles(queue, "*.mkv"));
        long bytes = 0;
        foreach (string path in Directory.GetFiles(queue))
        {
            try { bytes += new FileInfo(path).Length; }
            catch (FileNotFoundException) { }
        }
        files.Sort(delegate(string a, string b) { return new FileInfo(a).LastWriteTimeUtc.CompareTo(new FileInfo(b).LastWriteTimeUtc); });
        while (bytes > limit && files.Count > 0)
        {
            string path = files[0];
            files.RemoveAt(0);
            long length;
            try { length = new FileInfo(path).Length; File.Delete(path); }
            catch (IOException) { continue; }
            bytes -= length;
            droppedFragments++;
            Console.Error.WriteLine("DROPPED " + path);
        }
        bufferFull = bytes > limit;
        if (bufferFull) lastError = "Buffer limit exceeded by unfinished or locked files";
    }

    public static void Run(string host, int port, bool screen)
    {
        NetworkRetry.Enable();
        bool created;
        using (var mutex = new Mutex(true, @"Local\KiwiAgent", out created))
        {
            if (!created) throw new IOException("Agent already running in this session");
            RunAgent(host, port, screen);
        }
    }

    private static void RunAgent(string host, int port, bool screen)
    {
        string baseDir = Program.DataDirectory;
        string cachePath = Path.Combine(baseDir, "settings.txt");
        Settings settings = Program.Load(cachePath);
        if (settings == null)
        {
            if (!Settings.TryParse(Program.Exchange(host, port, "GET"), out settings)) throw new IOException("No valid UUID settings from server");
            Program.Save(cachePath, settings);
        }
        string queue = Path.Combine(baseDir, "buffer");
        Directory.CreateDirectory(queue);
        Recorder.Recover();
        WriteStatus(baseDir, settings, false);
        var stopping = new ManualResetEventSlim(false);
        var uploadStop = new ManualResetEventSlim(false);
        string stopEventName = @"Global\KiwiAgentStop-" + System.Diagnostics.Process.GetCurrentProcess().SessionId;
        var eventSecurity = new System.Security.AccessControl.EventWaitHandleSecurity();
        foreach (var sid in new[] { System.Security.Principal.WindowsIdentity.GetCurrent().User,
            new System.Security.Principal.SecurityIdentifier("S-1-5-18"),
            new System.Security.Principal.SecurityIdentifier("S-1-5-32-544") })
            eventSecurity.AddAccessRule(new System.Security.AccessControl.EventWaitHandleAccessRule(sid,
                System.Security.AccessControl.EventWaitHandleRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        bool eventCreated;
        var stopEvent = new EventWaitHandle(false, EventResetMode.AutoReset, stopEventName, out eventCreated, eventSecurity);
        if (!eventCreated) { stopEvent.Dispose(); throw new IOException("Agent stop event already exists"); }
        bool wakeCreated;
        var wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Global\KiwiAgentWake-" + System.Diagnostics.Process.GetCurrentProcess().SessionId, out wakeCreated, eventSecurity);
        if (!wakeCreated) { wakeEvent.Dispose(); stopEvent.Dispose(); throw new IOException("Agent wake event already exists"); }
        var wakeRegistration = ThreadPool.RegisterWaitForSingleObject(wakeEvent,
            delegate(object state, bool timedOut) { NetworkRetry.Wake(); Console.WriteLine("WAKE requested by server"); }, null, -1, false);
        var stopRegistration = ThreadPool.RegisterWaitForSingleObject(stopEvent,
            delegate(object state, bool timedOut) { stopping.Set(); }, null, -1, true);
        Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e) { e.Cancel = true; stopping.Set(); };
        var uploader = new Thread(delegate()
        {
            while (!uploadStop.Wait(1500))
                try { Recorder.UploadPending(host, port, queue); }
                catch (RetryDeferredException) { }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    Console.Error.WriteLine("UPLOAD " + ex.Message);
                }
        });
        uploader.IsBackground = true;
        uploader.Start();
        var liveUploader = new Thread(delegate()
        {
            while (!uploadStop.Wait(1000))
                try
                {
                    foreach (string path in Directory.GetFiles(queue, "*.raw"))
                        try { Upload.SendCurrent(host, port, path); }
                        catch (FileNotFoundException) { }
                        catch (RetryDeferredException) { break; }
                        catch (Exception ex) { lastError = ex.Message; Console.Error.WriteLine("LIVE " + ex.Message); }
                }
                catch (Exception ex) { lastError = ex.Message; Console.Error.WriteLine("LIVE " + ex.Message); }
        });
        liveUploader.IsBackground = true;
        liveUploader.Start();
        var limiter = new Thread(delegate()
        {
            while (!uploadStop.Wait(1000))
                try { EnforceLimit(baseDir, queue); }
                catch (Exception ex) { lastError = ex.Message; Console.Error.WriteLine("BUFFER " + ex.Message); }
        });
        limiter.IsBackground = true;
        limiter.Start();
        var reporter = new Thread(delegate()
        {
            while (!uploadStop.Wait(2000))
                try
                {
                    string response = Program.Exchange(host, port, "STATUS " + (Recorder.IsRecording ? "1" : "0"));
                    if (response != "KIWI/1 OK") throw new IOException("Status not accepted");
                    // Extended status is optional: older servers continue to receive the heartbeat.
                    string statusPath = Path.Combine(baseDir, "status.txt");
                    if (File.Exists(statusPath))
                    {
                        string detail = File.ReadAllText(statusPath);
                        if (detail.Length > 700) detail = detail.Substring(0, 700);
                        byte[] payload = System.Text.Encoding.UTF8.GetBytes(detail);
                        if (payload.Length <= 1200)
                            Program.Exchange(host, port, "DETAIL " + Convert.ToBase64String(payload));
                    }
                }
                catch (RetryDeferredException) { }
                catch (Exception ex) { Console.Error.WriteLine("STATUS " + ex.Message); }
        });
        reporter.IsBackground = true;
        reporter.Start();
        Thread recorder = null;
        Settings running = null;
        DateTime nextSync = DateTime.MinValue;
        bool wasSuspended = false;
        try
        {
            while (!stopping.Wait(1000))
            {
              if (NetworkRetry.IsOffline || DateTime.UtcNow >= nextSync)
              {
                nextSync = DateTime.UtcNow.AddSeconds(2);
                try
                {
                    Settings received;
                    if (!Settings.TryParse(Program.Exchange(host, port, "GET"), out received))
                        throw new IOException("Invalid server settings");
                    if (Settings.IsUpdate(settings, received))
                    {
                        Program.Save(cachePath, received);
                        settings = received;
                        lastSync = "OK";
                        Console.WriteLine("SYNCED " + received.Wire);
                    }
                    else lastSync = "OK";
                    if (NetworkRetry.WakeInFlight)
                    {
                        string localOverride = Path.Combine(baseDir, "recording-override.txt");
                        if (File.Exists(localOverride)) File.Delete(localOverride);
                        NetworkRetry.SettingsSucceeded();
                        lastSync = "OK";
                        lastError = "none";
                        Console.WriteLine("WAKE settings received; server recording setting restored");
                    }
                }
                catch (RetryDeferredException) { }
                catch (Exception ex)
                {
                    if (NetworkRetry.WakeInFlight) NetworkRetry.Failed();
                    lastSync = "OFFLINE";
                    lastError = ex.Message;
                    Console.Error.WriteLine("OFFLINE " + ex.Message);
                }
              }
                bool suspended = NetworkRetry.IsSuspended;
                if (suspended && !wasSuspended) { lastSync = "SUSPENDED"; Console.Error.WriteLine("SUSPENDED: server unavailable for three hours; recording and connection attempts stopped"); }
                wasSuspended = suspended;
                bool requested = !suspended && RecordingRequested(baseDir, settings);
                if (recorder != null && recorder.IsAlive &&
                    (!requested || bufferFull || (running != null &&
                    (running.Fps != settings.Fps || running.Bitrate != settings.Bitrate ||
                     running.FragmentSeconds != settings.FragmentSeconds || running.ScalePercent != settings.ScalePercent))))
                {
                    Recorder.StopRecording();
                    recorder.Join(30000);
                }
                if (requested && !bufferFull && DateTime.UtcNow >= retryRecordingAfter)
                {
                    if (recorder == null || !recorder.IsAlive)
                    {
                        lastError = "none";
                        Settings snapshot = new Settings { Revision = settings.Revision, Wire = settings.Wire,
                            Fps = settings.Fps, Bitrate = settings.Bitrate,
                            FragmentSeconds = settings.FragmentSeconds, ScalePercent = settings.ScalePercent, Recording = true };
                        running = snapshot;
                        recorder = new Thread(delegate()
                        {
                            try { Recorder.RecordUnbounded(snapshot, screen); }
                            catch (Exception ex)
                            {
                                lastError = ex.Message;
                                retryRecordingAfter = DateTime.UtcNow.AddSeconds(30);
                                Console.Error.WriteLine("ERROR " + ex.Message);
                            }
                        });
                        recorder.IsBackground = true;
                        recorder.Start();
                    }
                }
                try { WriteStatus(baseDir, settings, recorder != null && recorder.IsAlive); }
                catch (IOException ex) { lastError = ex.Message; Console.Error.WriteLine("STATUS FILE " + ex.Message); }
                catch (UnauthorizedAccessException ex) { lastError = ex.Message; Console.Error.WriteLine("STATUS FILE " + ex.Message); }
            }
        }
        finally
        {
            if (recorder != null && recorder.IsAlive)
            {
                // Stop even when the main loop fails, before waiting for the queue to drain.
                do { Recorder.StopRecording(); } while (!recorder.Join(500));
            }
            uploadStop.Set();
            uploader.Join();
            liveUploader.Join();
            limiter.Join();
            reporter.Join();
            // Shutdown must not inherit the normal 30-minute retry interval.
            NetworkRetry.BeginShutdown();
            // Do not exit until the server has acknowledged every final fragment.
            // While the server is unavailable the process stays alive, so remote
            // shutdown cannot incorrectly report success or stop the server.
            while (true)
            {
                try
                {
                    Recorder.Recover();
                    Recorder.UploadPending(host, port, queue);
                    if (Directory.GetFiles(queue, "*.raw").Length != 0 || Directory.GetFiles(queue, "*.done").Length != 0 || Directory.GetFiles(queue, "*.mkv").Length != 0)
                        throw new IOException("Unfinished recordings remain in the buffer");
                    break;
                }
                catch (RetryDeferredException) { Thread.Sleep(1000); }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                    Console.Error.WriteLine("SHUTDOWN UPLOAD " + ex.Message);
                    Thread.Sleep(1500);
                }
            }
            WriteStatus(baseDir, settings, false);
            stopRegistration.Unregister(null);
            wakeRegistration.Unregister(null);
            wakeEvent.Dispose();
            stopEvent.Dispose();
        }
    }
}
