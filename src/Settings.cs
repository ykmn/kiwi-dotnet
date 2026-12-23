using System;
using System.Globalization;

internal sealed class Settings
{
    public string Revision;
    public string Wire;
    public decimal Fps;
    public long Bitrate;
    public int FragmentSeconds;
    public bool Recording;
    public int ScalePercent = 100;

    public static bool TryParse(string line, out Settings settings)
    {
        return TryParse(line, out settings, false);
    }

    public static bool TryParse(string line, out Settings settings, bool allowLegacy)
    {
        settings = null;
        if (line == null || line.Length > 200) return false;
        string[] fields = line.Split(' ');
        long generation, bitrate;
        Guid uuid;
        int seconds, scale = 100;
        decimal fps;
        if (fields.Length != 7 && fields.Length != 8) return false;
        bool numeric = allowLegacy && Int64.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out generation) && generation >= 0;
        bool isUuid = Guid.TryParseExact(fields[2], "D", out uuid);
        if (fields[0] != "KIWI/1" || fields[1] != "SETTINGS" || (!numeric && !isUuid) ||
            !Decimal.TryParse(fields[3], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out fps) || fps < 0.2m || fps > 60m ||
            !Int64.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out bitrate) || bitrate < 1 || bitrate > 1000000000 ||
            !Int32.TryParse(fields[5], NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds < 1 || seconds > 86400 || 86400 % seconds != 0 ||
            (fields[6] != "0" && fields[6] != "1") ||
            (fields.Length == 8 && (!Int32.TryParse(fields[7], NumberStyles.None, CultureInfo.InvariantCulture, out scale) || scale < 1 || scale > 100))) return false;
        settings = new Settings();
        settings.Revision = isUuid ? fields[2].ToLowerInvariant() : fields[2];
        settings.Fps = fps;
        settings.Bitrate = bitrate;
        settings.FragmentSeconds = seconds;
        settings.Recording = fields[6] == "1";
        settings.ScalePercent = scale;
        settings.Wire = String.Format(CultureInfo.InvariantCulture, "KIWI/1 SETTINGS {0} {1} {2} {3} {4}", settings.Revision, fps.ToString("G29", CultureInfo.InvariantCulture), bitrate, seconds, fields[6]);
        if (fields.Length == 8) settings.Wire += " " + scale.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    public static bool IsUpdate(Settings current, Settings received)
    {
        if (current == null) return true;
        if (current.Revision == received.Revision)
        {
            if (current.Wire != received.Wire) throw new System.IO.IOException("Stale or conflicting settings generation");
            return false;
        }
        return true;
    }
}
