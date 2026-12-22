using System;
using System.IO;
using Microsoft.Win32;

internal static class Autostart
{
    private const string ValueName = "KiwiAgent";

    public static void Install(string host, int port, string source)
    {
        string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Kiwi.Client.exe");
        if (!File.Exists(exe)) throw new IOException("Kiwi.Client.exe not found next to running executable");
        string command = "\"" + exe + "\" agent " + host + " " + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + source;
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
        {
            if (key == null) throw new IOException("Autostart key not accessible");
            key.SetValue(ValueName, command);
        }
        Console.WriteLine("INSTALLED " + command);
    }

    public static void Uninstall()
    {
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
        {
            if (key == null) throw new IOException("Autostart key not accessible");
            if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName);
        }
        Console.WriteLine("UNINSTALLED");
    }
}
