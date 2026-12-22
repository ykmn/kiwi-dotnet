using System.IO;

internal static class RetentionScheduler
{
    public static async Task Run(string settingsDirectory, string recordingsDirectory)
    {
        int previous = 0;
        DateTime next = DateTime.MinValue;
        while (true)
        {
            try
            {
                int days = RetentionPolicy.Read(settingsDirectory);
                if (days != previous) { previous = days; next = DateTime.MinValue; }
                if (days > 0 && DateTime.UtcNow >= next)
                {
                    StorageCleanup.Run(recordingsDirectory, days);
                    next = DateTime.UtcNow.AddHours(1);
                    WriteStatus(settingsDirectory, "OK " + DateTimeOffset.UtcNow.ToString("o") + " retention_days=" + days);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine("AUTO CLEANUP " + ex.Message);
                next = DateTime.UtcNow.AddMinutes(1);
                try { WriteStatus(settingsDirectory, "ERROR " + DateTimeOffset.UtcNow.ToString("o") + " " + ex.Message.Replace('\r', ' ').Replace('\n', ' ')); }
                catch (Exception statusError) when (statusError is IOException or UnauthorizedAccessException) { Console.Error.WriteLine("AUTO CLEANUP STATUS " + statusError.Message); }
            }
            await Task.Delay(TimeSpan.FromSeconds(15));
        }
    }

    private static void WriteStatus(string directory, string value)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, ".cleanup-status");
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, value + "\n"); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
