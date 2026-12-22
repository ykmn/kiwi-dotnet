using System;
using System.Globalization;

internal sealed class Settings
{
    public long Generation;
    public string Wire;
    public decimal Fps;
    public long Bitrate;
    public int FragmentSeconds;
    public bool Recording;
    public int ScalePercent = 100;

    public static bool TryParse(string line, out Settings settings)
    {
        settings = null;
        if (line == null || line.Length > 200) return false;
        string[] fields = line.Split(' ');
        long generation, bitrate;
        int seconds, scale = 100;
        decimal fps;
        if ((fields.Length != 7 && fields.Length != 8) || fields[0] != "KIWI/1" || fields[1] != "SETTINGS" ||
            !Int64.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out generation) || generation < 0 ||
            !Decimal.TryParse(fields[3], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out fps) || fps < 0.2m || fps > 60m ||
            !Int64.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out bitrate) || bitrate < 1 || bitrate > 1000000000 ||
            !Int32.TryParse(fields[5], NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds < 1 || seconds > 86400 || 86400 % seconds != 0 ||
            (fields[6] != "0" && fields[6] != "1") ||
            (fields.Length == 8 && (!Int32.TryParse(fields[7], NumberStyles.None, CultureInfo.InvariantCulture, out scale) || scale < 1 || scale > 100))) return false;
        settings = new Settings();
        settings.Generation = generation;
        settings.Fps = fps;
        settings.Bitrate = bitrate;
        settings.FragmentSeconds = seconds;
        settings.Recording = fields[6] == "1";
        settings.ScalePercent = scale;
        settings.Wire = String.Format(CultureInfo.InvariantCulture, "KIWI/1 SETTINGS {0} {1} {2} {3} {4}", generation, fps.ToString("G29", CultureInfo.InvariantCulture), bitrate, seconds, fields[6]);
        if (fields.Length == 8) settings.Wire += " " + scale.ToString(CultureInfo.InvariantCulture);
        return true;
    }
}
