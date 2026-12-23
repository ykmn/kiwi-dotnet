using System.Globalization;
using System.IO;
using System.Text;

namespace Kiwi.Server.UI;

internal static class SettingsRepository
{
    public static bool TryParseBitrate(string text, out decimal rate)
    {
        string value = (text ?? "").Split('—')[0].Trim().Replace(',', '.');
        return decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out rate) &&
            rate > 0 && rate <= 1000 && rate * 1000000m == decimal.Truncate(rate * 1000000m);
    }
    public static string ReadDetails(string directory, string name, DateTime now)
    {
        try
        {
            var heartbeat = new FileInfo(Path.Combine(directory, ".status", name + ".txt"));
            if (!heartbeat.Exists) return "Нет сообщений от агента";
            string seen = heartbeat.LastWriteTime.ToString("g", CultureInfo.CurrentCulture);
            var detail = new FileInfo(Path.Combine(directory, ".status", name + ".detail"));
            string prefix = "Последний сигнал: " + seen;
            if (!detail.Exists || detail.Length > 1200 || (now - detail.LastWriteTimeUtc).TotalSeconds > 15 || (now - heartbeat.LastWriteTimeUtc).TotalSeconds > 15)
                return prefix + "\nПодробные данные недоступны";
            var fields = File.ReadAllLines(detail.FullName).Select(line => line.Split(new[] { ": " }, 2, StringSplitOptions.None)).Where(pair => pair.Length == 2).GroupBy(pair => pair[0]).ToDictionary(group => group.Key, group => group.Last()[1]);
            string Get(string key) => fields.TryGetValue(key, out var value) ? value : "—";
            string State(string value) => value == "1" ? "вкл." : value == "0" ? "выкл." : "—";
            return prefix + "\nВерсия настроек: " + Get("generation") +
                "\nЗапрошено / работает: " + State(Get("recording_requested")) + " / " + State(Get("recording_active")) +
                "\nОчередь: " + Get("queue_files") + " файлов, " + Get("queue_bytes") + " байт" +
                "\nВозраст: " + Get("oldest_fragment_seconds") + " с; потери: " + Get("dropped_fragments") +
                "\nПоследняя ошибка: " + Get("last_error");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "Состояние недоступно: " + ex.Message;
        }
    }
    public static string ReadScreenSize(string directory, string name, DateTime now)
    {
        try
        {
            var heartbeat = new FileInfo(Path.Combine(directory, ".status", name + ".txt"));
            var detail = new FileInfo(Path.Combine(directory, ".status", name + ".detail"));
            if (!heartbeat.Exists || !detail.Exists || detail.Length > 1200 ||
                (now - heartbeat.LastWriteTimeUtc).TotalSeconds is < -5 or > 15 ||
                (now - detail.LastWriteTimeUtc).TotalSeconds is < -5 or > 15) return "Недоступен";
            string value = File.ReadLines(detail.FullName).LastOrDefault(line => line.StartsWith("screen_size: ", StringComparison.Ordinal))?.Substring("screen_size: ".Length);
            string[] dimensions = value?.Split('x');
            if (dimensions?.Length != 2 || !Int32.TryParse(dimensions[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width) ||
                !Int32.TryParse(dimensions[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height) || width <= 0 || height <= 0 || width > 100000 || height > 100000) return "Недоступен";
            return $"{width} × {height} пикс.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return "Недоступен"; }
    }

    public static IEnumerable<(string Name, string Wire)> Load(string directory)
    {
        if (!Directory.Exists(directory)) yield break;
        foreach (string path in Directory.EnumerateFiles(directory, "*.txt").OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            yield return (Path.GetFileNameWithoutExtension(path), new FileInfo(path).Length <= 202 ? File.ReadAllText(path).TrimEnd('\r', '\n') : null);
    }

    public static (bool Connected, bool Recording) ReadStatus(string directory, string name, DateTime now)
    {
        try
        {
            string path = Path.Combine(directory, ".status", name + ".txt");
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 4) return (false, false);
            double age = (now - file.LastWriteTimeUtc).TotalSeconds;
            string value = File.ReadAllText(path).Trim();
            bool fresh = age >= -5 && age <= 15 && (value == "0" || value == "1");
            return (fresh, fresh && value == "1");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (false, false);
        }
    }

    public static long Save(string directory, string name, bool creating, string originalWire, string fpsText, string rateText, string minutesText, bool recording, string scaleText)
    {
        if (name.Length is < 1 or > 63 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
            throw new IOException("Имя должно содержать от 1 до 63 латинских букв, цифр, дефисов или подчёркиваний.");
        string path = Path.Combine(directory, name + ".txt");
        long generation = 1;
        if (creating)
        {
            if (File.Exists(path)) throw new IOException("Компьютер с таким именем уже существует.");
        }
        else
        {
            if (originalWire == null || !File.Exists(path)) throw new IOException("Файл настроек больше не существует. Обновите список.");
            string current = File.ReadAllText(path).TrimEnd('\r', '\n');
            if (current != originalWire) throw new IOException("Настройки изменились извне. Обновите список перед сохранением.");
            if (!Settings.TryParse(current, out var old) || old.Generation == Int64.MaxValue) throw new IOException("Невозможно увеличить версию настроек.");
            generation = old.Generation + 1;
        }
        if (!TryParseBitrate(rateText, out var rate))
            throw new IOException("Введите битрейт от 0,000001 до 1000 Мбит/с.");
        if (!decimal.TryParse(minutesText.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var minutes) || minutes <= 0 || minutes > 1440)
            throw new IOException("Введите длительность от одной секунды до 1440 минут.");
        decimal seconds = minutes * 60m;
        decimal roundedSeconds = decimal.Round(seconds, 0, MidpointRounding.AwayFromZero);
        if (Math.Abs(seconds - roundedSeconds) > 0.000001m) throw new IOException("Длительность должна составлять целое число секунд.");
        string scaleValue = scaleText.Trim();
        if (scaleValue.EndsWith("%", StringComparison.Ordinal)) scaleValue = scaleValue.Substring(0, scaleValue.Length - 1).Trim();
        if (!int.TryParse(scaleValue, NumberStyles.None, CultureInfo.InvariantCulture, out int scale) || scale < 1 || scale > 100)
            throw new IOException("Масштаб записи должен быть целым числом от 1 до 100%.");
        string wire = $"KIWI/1 SETTINGS {generation} {fpsText.Trim().Replace(',', '.')} {(long)(rate * 1000000m)} {roundedSeconds.ToString(CultureInfo.InvariantCulture)} {(recording ? 1 : 0)}" + (scale == 100 ? "" : " " + scale.ToString(CultureInfo.InvariantCulture));
        if (!Settings.TryParse(wire, out var parsed))
            throw new IOException("Проверьте значения: FPS 0,2–60; длительность должна делить сутки без остатка.");
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] data = Encoding.ASCII.GetBytes(parsed.Wire + "\n");
                file.Write(data);
                file.Flush(true);
            }
            File.Move(temp, path, !creating);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return generation;
    }

    public static void Delete(string directory, string name, string originalWire)
    {
        string path = Path.Combine(directory, name + ".txt");
        if (!File.Exists(path) || originalWire == null || File.ReadAllText(path).TrimEnd('\r', '\n') != originalWire)
            throw new IOException("Файл изменился или недоступен. Обновите список.");
        File.Delete(path);
    }
}
