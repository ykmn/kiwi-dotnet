using System.IO;

namespace Kiwi.Server.UI;

internal static class AppPaths
{
    public static string Resolve(string value)
    {
        if (String.IsNullOrWhiteSpace(value)) throw new IOException("Укажите путь.");
        return Path.GetFullPath(value.Trim(), AppContext.BaseDirectory);
    }
}
