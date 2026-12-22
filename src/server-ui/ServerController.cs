using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace Kiwi.Server.UI;

internal static class ServerController
{
    private sealed class ServerRecord
    {
        public int ProcessId { get; set; }
        public long StartTicks { get; set; }
        public string Executable { get; set; }
        public int Port { get; set; }
        public string Address { get; set; }
        public string Recordings { get; set; }
    }

    private static string RecordPath(string directory) => Path.Combine(AppPaths.Resolve(directory), ".kiwi-server-process.json");
    private static string StorageConfigPath(string directory) => Path.Combine(AppPaths.Resolve(directory), ".kiwi-storage-path");

    public static string LoadStoragePath(string directory)
    {
        string path = StorageConfigPath(directory);
        if (!File.Exists(path)) return null;
        string value = File.ReadAllText(path).Trim();
        if (String.IsNullOrEmpty(value) || !Path.IsPathFullyQualified(value)) throw new IOException("Сохранённый путь хранилища некорректен.");
        return Path.GetFullPath(value);
    }

    public static void SaveStoragePath(string directory, string storage)
    {
        directory = AppPaths.Resolve(directory);
        storage = AppPaths.Resolve(storage);
        Directory.CreateDirectory(directory);
        string path = StorageConfigPath(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, storage); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static bool PortInUse(int port) => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint => endpoint.Port == port);

    public static Process Find(string directory)
    {
        string path = RecordPath(directory);
        if (!File.Exists(path)) return null;
        var record = JsonSerializer.Deserialize<ServerRecord>(File.ReadAllText(path)) ?? throw new IOException("Файл состояния сервера повреждён.");
        Process process;
        try { process = Process.GetProcessById(record.ProcessId); }
        catch (ArgumentException) { return null; }
        try
        {
            if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != record.StartTicks ||
                !String.Equals(process.MainModule?.FileName, record.Executable, StringComparison.OrdinalIgnoreCase))
            { process.Dispose(); return null; }
            return process;
        }
        catch { process.Dispose(); throw; }
    }

    public static (int Id, string Executable, string Address, int Port, string Recordings)? Details(string directory)
    {
        using var process = Find(directory);
        if (process == null) return null;
        var record = JsonSerializer.Deserialize<ServerRecord>(File.ReadAllText(RecordPath(directory))) ?? throw new IOException("Файл состояния сервера повреждён.");
        if (record.ProcessId != process.Id || record.StartTicks != process.StartTime.ToUniversalTime().Ticks) throw new IOException("Состояние сервера изменилось. Обновите статус.");
        return (record.ProcessId, record.Executable, record.Address, record.Port, record.Recordings);
    }

    public static (string Executable, string Address, int Port, string Recordings)? SavedConfiguration(string directory)
    {
        string path = RecordPath(directory);
        if (!File.Exists(path)) return null;
        var record = JsonSerializer.Deserialize<ServerRecord>(File.ReadAllText(path)) ?? throw new IOException("Файл состояния сервера повреждён.");
        return (record.Executable, record.Address, record.Port, record.Recordings);
    }

    public static async Task Start(string executable, string ip, string portText, string settingsDirectory, string recordingsDirectory)
    {
        if (!IPAddress.TryParse(ip, out _)) throw new IOException("Укажите IP-адрес прослушивания, например 0.0.0.0.");
        if (!Int32.TryParse(portText, out int port) || port < 1 || port > 65535) throw new IOException("Укажите порт от 1 до 65535.");
        executable = AppPaths.Resolve(executable);
        settingsDirectory = AppPaths.Resolve(settingsDirectory);
        recordingsDirectory = AppPaths.Resolve(recordingsDirectory);
        if (!File.Exists(executable)) throw new IOException("Не найден файл сервера: " + executable);
        using (var existing = Find(settingsDirectory))
            if (existing != null) throw new IOException("Сервер уже запущен для этой папки настроек.");
        if (PortInUse(port)) throw new IOException($"Порт {port} уже занят. Проверьте другой запущенный сервер или измените порт.");
        Directory.CreateDirectory(settingsDirectory);
        Directory.CreateDirectory(recordingsDirectory);
        SaveStoragePath(settingsDirectory, recordingsDirectory);
        string probe = Path.Combine(settingsDirectory, ".kiwi-write-" + Guid.NewGuid().ToString("N"));
        try { using (File.Create(probe)) { } }
        finally { if (File.Exists(probe)) File.Delete(probe); }
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(executable) };
        foreach (var argument in new[] { ip, port.ToString(), settingsDirectory, recordingsDirectory }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить сервер.");
        var record = new ServerRecord { ProcessId = process.Id, StartTicks = process.StartTime.ToUniversalTime().Ticks, Executable = executable, Port = port, Address = ip, Recordings = recordingsDirectory };
        try
        {
            string path = RecordPath(settingsDirectory);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temporary, JsonSerializer.Serialize(record)); File.Move(temporary, path, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        catch (Exception ex)
        {
            bool stopped = false;
            for (int i = 0; i < 20 && !process.HasExited; i++)
            {
                try { using var stop = EventWaitHandle.OpenExisting(@"Local\KiwiServerStop-" + process.Id); stop.Set(); stopped = true; break; }
                catch (WaitHandleCannotBeOpenedException) { await Task.Delay(100); }
            }
            throw new IOException(stopped ? "Не удалось сохранить состояние; серверу отправлен запрос остановки: " + ex.Message : "Сервер запущен, но состояние управления сохранить не удалось. Проверьте процесс вручную: " + ex.Message, ex);
        }
        for (int i = 0; i < 100; i++)
        {
            if (process.HasExited) throw new IOException("Сервер завершился при запуске. Проверьте адрес, порт и доступ к папкам.");
            if (PortInUse(port)) return;
            await Task.Delay(100);
        }
        throw new IOException("Сервер запущен, но порт ещё не открылся. Проверьте состояние процесса и настройки.");
    }

    public static async Task Stop(string directory)
    {
        using var process = Find(directory) ?? throw new IOException("Сервер, управляемый из этого интерфейса, не найден.");
        if (process.SessionId != Process.GetCurrentProcess().SessionId) throw new IOException("Сервер запущен в другом сеансе Windows; остановите его из этого сеанса.");
        try { using var signal = EventWaitHandle.OpenExisting(@"Local\KiwiServerStop-" + process.Id); signal.Set(); }
        catch (WaitHandleCannotBeOpenedException) { throw new IOException("Сервер не поддерживает штатную остановку из интерфейса. Обновите сервер или остановите его в исходном окне."); }
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60)); }
        catch (TimeoutException) { throw new IOException("Сервер ещё завершает активные подключения. Подождите и проверьте состояние; принудительная остановка не выполнялась."); }
    }
}
