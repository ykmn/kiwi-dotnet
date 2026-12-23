using System.IO;

namespace Kiwi.Server.UI;

internal static class ClientShutdown
{
    public static async Task StopAll(IEnumerable<string> computers, Func<string, string, Task<string>> remote, Action<string, string, int, int> progress, IDictionary<string, DateTime> confirmedStopped)
    {
        string[] names = computers.ToArray();
        var failures = new List<string>();
        for (int i = 0; i < names.Length; i++)
        {
            string computer = names[i];
            if (confirmedStopped != null && confirmedStopped.ContainsKey(computer)) continue;
            try
            {
                progress?.Invoke(computer, "status", i + 1, names.Length);
                string status = (await remote(computer, "status")).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
                if (status == "Не установлен" || status == "Установлен, остановлен") { if (confirmedStopped != null) confirmedStopped[computer] = DateTime.UtcNow; continue; }
                if (status != "Запущен") throw new IOException(status);
                progress?.Invoke(computer, "stop", i + 1, names.Length);
                await remote(computer, "stop");
                if (confirmedStopped != null) confirmedStopped[computer] = DateTime.UtcNow;
            }
            catch (Exception ex) { failures.Add(computer + ": " + ex.Message); }
        }
        if (failures.Count > 0) throw new IOException("Не удалось остановить всех клиентов. Сервер оставлен работающим.\n" + String.Join("\n", failures));
    }
}
