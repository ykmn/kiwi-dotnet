using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Kiwi.Server.UI;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string root = Path.Combine(Path.GetTempPath(), "kiwi-ui-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            if (args.Contains("--fail-intentionally")) throw new InvalidOperationException("Intentional test failure");
            var application = new App();
            application.InitializeComponent();
            var window = new MainWindow();
            T Control<T>(string name) where T : class => (T)window.FindName(name);
            void Invoke(string name) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(window, new object[] { window, new RoutedEventArgs() });
            Control<TextBox>("DirectoryBox").Text = root;
            Invoke("Refresh_Click");
            Invoke("Add_Click");
            Control<TextBox>("NameBox").Text = "TEST-PC";
            Control<ComboBox>("FpsBox").Text = "1,5";
            Invoke("Save_Click");
            string path = Path.Combine(root, "TEST-PC.txt");
            if (File.ReadAllText(path).Trim() != "KIWI/1 SETTINGS 1 1.5 2000000 600 0") throw new Exception("Initial settings were not saved correctly");
            var storageType = typeof(MainWindow).Assembly.GetType("Kiwi.Server.UI.StoragePanel");
            var policyType = typeof(MainWindow).Assembly.GetType("RetentionPolicy");
            var readPolicy = policyType.GetMethod("Read");
            var savePolicy = policyType.GetMethod("Save");
            if ((int)readPolicy.Invoke(null, new object[] { root }) != 0) throw new Exception("Automatic cleanup must be disabled by default");
            savePolicy.Invoke(null, new object[] { root, 30 });
            var storagePanel = (UserControl)Activator.CreateInstance(storageType, new object[] { root });
            Control<ContentControl>("StorageHost").Content = storagePanel;
            var tabs = Control<TabControl>("MainTabs");
            if (tabs.Items.Count != 2) throw new Exception("Expected computers and storage tabs");
            tabs.SelectedIndex = 1;
            if (Control<ContentControl>("StorageHost").Content != storagePanel) throw new Exception("Storage is not hosted in the main window");
            var automatic = (CheckBox)storageType.GetField("automatic", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(storagePanel);
            if (automatic.IsChecked != true) throw new Exception("Saved retention policy was not loaded");
            savePolicy.Invoke(null, new object[] { root, 0 });
            if ((int)readPolicy.Invoke(null, new object[] { root }) != 0) throw new Exception("Automatic cleanup was not disabled");
            var storagePath = (TextBox)storageType.GetField("path", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(storagePanel);
            storagePath.Text = root;
            storageType.GetMethod("Estimate", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(storagePanel, null);
            var storageResult = (TextBlock)storageType.GetField("result", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(storagePanel);
            if (!storageResult.Text.Contains("Компьютеров: 1") || !storageResult.Text.Contains("Свободно на диске:")) throw new Exception("Storage estimate failed");
            string newStorage = Path.Combine(root, "new-storage", "recordings");
            storagePath.Text = newStorage;
            storageType.GetMethod("Estimate", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(storagePanel, null);
            if (!Directory.Exists(newStorage) || Directory.GetFiles(newStorage).Length != 0) throw new Exception("Storage directory was not created or access probe was left behind");
            storagePath.Text = path;
            storageType.GetMethod("Estimate", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(storagePanel, null);
            if (!storageResult.Text.Contains("Не удалось оценить")) throw new Exception("Invalid storage path was not reported");
            var tabContent = (UIElement)window.Content;
            tabContent.Measure(new Size(window.Width - 16, window.Height - 40));
            tabContent.Arrange(new Rect(0, 0, window.Width - 16, window.Height - 40));
            tabContent.UpdateLayout();
            var storageScroll = (ScrollViewer)storagePanel.Content;
            if (storageScroll.ViewportHeight <= 0 || storageScroll.ScrollableHeight > 1 || storageScroll.ScrollableWidth > 1)
                throw new Exception("Storage tab does not fit the initial window");
            var tabThemeProperty = typeof(Window).GetProperty("ThemeMode");
            foreach (string mode in new[] { "Light", "Dark" })
            {
                tabThemeProperty.SetValue(window, tabThemeProperty.PropertyType.GetProperty(mode).GetValue(null));
                tabContent.Measure(new Size(window.Width - 16, window.Height - 40));
                tabContent.Arrange(new Rect(0, 0, window.Width - 16, window.Height - 40));
                tabContent.UpdateLayout();
                if (storageScroll.ViewportHeight <= 0 || storageScroll.ScrollableHeight > 1 || storageScroll.ScrollableWidth > 1)
                    throw new Exception($"Storage tab does not fit in {mode} theme");
            }
            tabs.SelectedIndex = 0;
            string statusDir = Path.Combine(root, ".status");
            Directory.CreateDirectory(statusDir);
            string statusPath = Path.Combine(statusDir, "TEST-PC.txt");
            File.WriteAllText(statusPath, "1\n");
            File.WriteAllText(Path.Combine(statusDir, "TEST-PC.detail"), "generation: 2\nrecording_requested: 1\nrecording_active: 1\nqueue_files: 3\nqueue_bytes: 4096\noldest_fragment_seconds: 10\nlast_error: none\ndropped_fragments: 0\n");
            void RefreshIndicators() => typeof(MainWindow).GetMethod("RefreshIndicators", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
            string Status(string property) => (string)Control<ListBox>("ComputerList").SelectedItem.GetType().GetProperty(property).GetValue(Control<ListBox>("ComputerList").SelectedItem);
            RefreshIndicators();
            if (!Control<TextBlock>("DetailsText").Text.Contains("4096 байт") || !Control<TextBlock>("DetailsText").Text.Contains("Версия настроек: 2")) throw new Exception("Detailed agent status was not displayed");
            if (Status("ConnectionText") != "Агент на связи" || Status("RecordingText") != "Запись выполняется") throw new Exception("Fresh status was not displayed");
            object selected = Control<ListBox>("ComputerList").SelectedItem;
            if (!Equals(selected.GetType().GetProperty("ConnectionBrush").GetValue(selected), Brushes.Goldenrod) ||
                !Equals(selected.GetType().GetProperty("RecordingBrush").GetValue(selected), Brushes.ForestGreen) ||
                (bool)selected.GetType().GetProperty("PulseEnabled").GetValue(selected) != SystemParameters.ClientAreaAnimation)
                throw new Exception("Status colors or animation preference are incorrect");
            var content = (UIElement)window.Content;
            content.Measure(new Size(window.Width - 16, window.Height - 40));
            content.Arrange(new Rect(0, 0, window.Width - 16, window.Height - 40));
            content.UpdateLayout();
            var scroll = Control<ScrollViewer>("EditorScroll");
            if (scroll.ViewportHeight <= 0 || scroll.ScrollableHeight > 1 || scroll.ScrollableWidth > 1) throw new Exception($"Initial window does not fit the recording settings: viewport={scroll.ViewportHeight}, vertical overflow={scroll.ScrollableHeight}, horizontal overflow={scroll.ScrollableWidth}");
            var themeProperty = typeof(Window).GetProperty("ThemeMode");
            foreach (string mode in new[] { "Light", "Dark" })
            {
                object theme = themeProperty.PropertyType.GetProperty(mode).GetValue(null);
                themeProperty.SetValue(window, theme);
                content.Measure(new Size(window.Width - 16, window.Height - 40));
                content.Arrange(new Rect(0, 0, window.Width - 16, window.Height - 40));
                content.UpdateLayout();
                if (scroll.ViewportHeight <= 0 || scroll.ScrollableHeight > 1 || scroll.ScrollableWidth > 1) throw new Exception($"{mode} theme does not fit the initial window");
            }
            File.WriteAllText(statusPath, "0\n");
            RefreshIndicators();
            if ((bool)selected.GetType().GetProperty("PulseEnabled").GetValue(selected) ||
                !Equals(selected.GetType().GetProperty("RecordingBrush").GetValue(selected), SystemColors.GrayTextBrush))
                throw new Exception("Inactive recording still appears active");
            File.SetLastWriteTimeUtc(statusPath, DateTime.UtcNow.AddMinutes(-1));
            RefreshIndicators();
            if (Status("RecordingText") != "Состояние записи неизвестно") throw new Exception("Stale status was shown as current");
            if (!Control<TextBlock>("DetailsText").Text.Contains("недоступны")) throw new Exception("Stale details were shown as current");
            Control<ComboBox>("BitrateBox").Text = "3";
            Control<CheckBox>("RecordingBox").IsChecked = true;
            Invoke("Save_Click");
            if (File.ReadAllText(path).Trim() != "KIWI/1 SETTINGS 2 1.5 3000000 600 1") throw new Exception("Updated settings were not saved correctly");
            File.WriteAllText(path, "KIWI/1 SETTINGS 3 2 4000000 600 0\n");
            Control<ComboBox>("FpsBox").Text = "20";
            Invoke("Save_Click");
            if (File.ReadAllText(path).Trim() != "KIWI/1 SETTINGS 3 2 4000000 600 0") throw new Exception("External changes were overwritten");
            Invoke("Refresh_Click");
            Control<ListBox>("ComputerList").SelectedIndex = 0;
            Invoke("Clone_Click");
            if (Control<TextBox>("NameBox").Text != "TEST-PC-Copy") throw new Exception("Clone name was not filled in");
            string copy = Path.Combine(root, "TEST-PC-Copy.txt");
            if (File.ReadAllText(copy).Trim() != "KIWI/1 SETTINGS 1 2 4000000 600 0") throw new Exception("Clone was not created immediately");
            Invoke("Refresh_Click");
            Control<ListBox>("ComputerList").SelectedIndex = 1;
            Invoke("Clone_Click");
            if (!Control<TextBlock>("StatusText").Text.Contains("уже существует") || File.ReadAllText(copy).Trim() != "KIWI/1 SETTINGS 1 2 4000000 600 0")
                throw new Exception("Existing clone was overwritten or not reported");
            Invoke("Refresh_Click");
            Control<ListBox>("ComputerList").SelectedIndex = 0;
            Control<ComboBox>("FpsBox").Text = "60";
            Control<ComboBox>("BitrateBox").SelectedIndex = 10;
            Control<TextBox>("MinutesBox").Text = "5";
            Invoke("Save_Click");
            if (File.ReadAllText(copy).Trim() != "KIWI/1 SETTINGS 2 60 34000000 300 0") throw new Exception("Clone, preset or minutes were not saved correctly");
            Control<TextBox>("MinutesBox").Text = "7";
            Invoke("Save_Click");
            if (File.ReadAllText(copy).Trim() != "KIWI/1 SETTINGS 2 60 34000000 300 0") throw new Exception("Invalid duration was accepted");
            Control<TextBox>("MinutesBox").Text = "4";
            Invoke("MinutesUp_Click");
            if (Control<TextBox>("MinutesBox").Text != "5") throw new Exception("Minute increment failed");
            Control<TextBox>("MinutesBox").Text = "7";
            Invoke("MinutesDown_Click");
            if (Control<TextBox>("MinutesBox").Text != "6") throw new Exception("Previous divisor not selected");
            Control<TextBox>("MinutesBox").Text = "7";
            Invoke("MinutesUp_Click");
            if (Control<TextBox>("MinutesBox").Text != "10") throw new Exception("Next divisor not selected");
            Control<TextBox>("MinutesBox").Text = "60";
            Invoke("MinutesUp_Click");
            if (Control<TextBox>("MinutesBox").Text != "60") throw new Exception("Maximum divisor exceeded");
            Control<TextBox>("MinutesBox").Text = "1";
            Invoke("MinutesDown_Click");
            if (Control<TextBox>("MinutesBox").Text != "1") throw new Exception("Minimum divisor exceeded");
            Control<TextBox>("MinutesBox").Text = "5";
            int[] expectedRates = { 256000, 512000, 1024000, 2000000, 4000000 };
            for (int i = 0; i < expectedRates.Length; i++)
            {
                Control<ComboBox>("BitrateBox").SelectedIndex = i;
                Invoke("Save_Click");
                string[] fields = File.ReadAllText(copy).Trim().Split(' ');
                if (fields[4] != expectedRates[i].ToString()) throw new Exception("Universal bitrate preset was not saved correctly");
            }
            string recordings = Path.Combine(root, "recordings");
            Directory.CreateDirectory(recordings);
            string recording = Path.Combine(recordings, "keep.mkv");
            File.WriteAllText(recording, "recording");
            typeof(MainWindow).GetMethod("DeleteSelected", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
            if (File.Exists(copy) || !File.Exists(recording)) throw new Exception("Deleting a computer removed the wrong data");
            Console.WriteLine("PASS: create, edit, clone, presets, validation and external change protection");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex);
            return 1;
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); }
            catch (Exception ex) { Console.Error.WriteLine("Cleanup: " + ex.Message); }
        }
    }
}
