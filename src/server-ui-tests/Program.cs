using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Kiwi.Server.UI;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "kiwi-ui-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            _ = new App();
            var window = new MainWindow();
            T Control<T>(string name) where T : class => (T)window.FindName(name);
            void Invoke(string name) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(window, new object[] { window, new RoutedEventArgs() });
            Control<TextBox>("DirectoryBox").Text = root;
            Invoke("Refresh_Click");
            Invoke("Add_Click");
            Control<TextBox>("NameBox").Text = "TEST-PC";
            Control<TextBox>("FpsBox").Text = "1,5";
            Invoke("Save_Click");
            string path = Path.Combine(root, "TEST-PC.txt");
            if (File.ReadAllText(path).Trim() != "KIWI/1 SETTINGS 1 1.5 2000000 600 0") throw new Exception("Initial settings were not saved correctly");
            Control<TextBox>("BitrateBox").Text = "3000000";
            Control<CheckBox>("RecordingBox").IsChecked = true;
            Invoke("Save_Click");
            if (File.ReadAllText(path).Trim() != "KIWI/1 SETTINGS 2 1.5 3000000 600 1") throw new Exception("Updated settings were not saved correctly");
            File.WriteAllText(path, "KIWI/1 SETTINGS 3 2 4000000 600 0\n");
            Control<TextBox>("FpsBox").Text = "20";
            Invoke("Save_Click");
            if (File.ReadAllText(path).Trim() != "KIWI/1 SETTINGS 3 2 4000000 600 0") throw new Exception("External changes were overwritten");
            Console.WriteLine("PASS: create, edit, version and external change protection");
        }
        finally { Directory.Delete(root, true); }
    }
}
