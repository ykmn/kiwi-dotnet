using System.IO;

namespace Kiwi.Server.UI;

internal static class ClientShutdown
{
    public static async Task StopAll(IEnumerable<string> computers, Func<string, string, Task<string>> remote, Action<string, int, int> progress)
    {
        string[] names = computers.ToArray();
        var failures = new List<string>();
        for (int i = 0; i < names.Length; i++)
        {
            string computer = names[i];
            progress?.Invoke(computer, i + 1, names.Length);
            try
            {
                string status = (await remote(computer, "status")).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
                if (status == "Не установлен" || status == "Установлен, остановлен") continue;
                if (status != "Запущен") throw new IOException(status);
                await remote(computer, "stop");
            }
            catch (Exception ex) { failures.Add(computer + ": " + ex.Message); }
        }
        if (failures.Count > 0) throw new IOException("Не удалось остановить всех клиентов. Сервер оставлен работающим.\n" + String.Join("\n", failures));
    }
}
