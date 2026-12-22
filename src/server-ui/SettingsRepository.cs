using System.Globalization;
using System.IO;
using System.Text;

namespace Kiwi.Server.UI;

internal static class SettingsRepository
{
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

    public static long Save(string directory, string name, bool creating, string originalWire, string fpsText, string rateText, string minutesText, bool recording)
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
        rateText = rateText.Split('—')[0].Trim().Replace(',', '.');
        if (!decimal.TryParse(rateText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var rate) || rate <= 0 || rate > 1000 || rate * 1000000m != decimal.Truncate(rate * 1000000m))
            throw new IOException("Введите битрейт от 0,000001 до 1000 Мбит/с.");
        if (!decimal.TryParse(minutesText.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var minutes) || minutes <= 0 || minutes > 1440)
            throw new IOException("Введите длительность от одной секунды до 1440 минут.");
        decimal seconds = minutes * 60m;
        decimal roundedSeconds = decimal.Round(seconds, 0, MidpointRounding.AwayFromZero);
        if (Math.Abs(seconds - roundedSeconds) > 0.000001m) throw new IOException("Длительность должна составлять целое число секунд.");
        string wire = $"KIWI/1 SETTINGS {generation} {fpsText.Trim().Replace(',', '.')} {(long)(rate * 1000000m)} {roundedSeconds.ToString(CultureInfo.InvariantCulture)} {(recording ? 1 : 0)}";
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
