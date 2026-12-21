using System;
using System.IO;
using System.Threading;

internal static class Agent
{
    public static void Run(string host, int port, bool screen)
    {
        string cachePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.txt");
        Settings settings = Program.Load(cachePath);
        if (settings == null) throw new IOException("No valid cached settings");
        string queue = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "buffer");
        Directory.CreateDirectory(queue);
        Recorder.Recover();
        var stopping = new ManualResetEventSlim(false);
        var uploadStop = new ManualResetEventSlim(false);
        Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e) { e.Cancel = true; stopping.Set(); };
        var uploader = new Thread(delegate()
        {
            while (!uploadStop.Wait(1500))
                try { Recorder.UploadPending(host, port, queue); }
                catch (Exception ex) { Console.Error.WriteLine("UPLOAD " + ex.Message); }
        });
        uploader.IsBackground = true;
        uploader.Start();
        Thread recorder = null;
        try
        {
            while (!stopping.Wait(2000))
            {
                try
                {
                    Settings received;
                    if (Settings.TryParse(Program.Exchange(host, port, "GET"), out received) &&
                        received.Generation > settings.Generation)
                    {
                        settings = received;
                        Program.Save(cachePath, received);
                        Console.WriteLine("SYNCED " + received.Wire);
                    }
                }
                catch (Exception ex) { Console.Error.WriteLine("OFFLINE " + ex.Message); }
                if (settings.Recording)
                {
                    if (recorder == null || !recorder.IsAlive)
                    {
                        Settings snapshot = settings;
                        recorder = new Thread(delegate()
                        {
                            try { Recorder.RecordUnbounded(snapshot, screen); }
                            catch (Exception ex) { Console.Error.WriteLine("ERROR " + ex.Message); }
                        });
                        recorder.IsBackground = true;
                        recorder.Start();
                    }
                }
                else if (recorder != null && recorder.IsAlive)
                {
                    Recorder.StopRecording();
                    recorder.Join(30000);
                }
            }
            if (recorder != null && recorder.IsAlive)
            {
                Recorder.StopRecording();
                recorder.Join(30000);
            }
        }
        finally
        {
            uploadStop.Set();
            uploader.Join(20000);
        }
    }
}
