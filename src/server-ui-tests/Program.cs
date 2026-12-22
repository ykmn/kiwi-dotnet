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
            var storagePanel = (UserControl)Activator.CreateInstance(storageType, new object[] { root, Control<TextBox>("ServerRecordings"), Control<StackPanel>("ServerFields") });
            Control<ContentControl>("StorageHost").Content = storagePanel;
            var tabs = Control<TabControl>("MainTabs");
            var computerTabs = Control<TabControl>("ComputerTabs");
            if (tabs.Items.Count != 3 || ((TabItem)tabs.Items[2]).Header.ToString() != "Сервер" || computerTabs.Items.Count != 2 || ((TabItem)computerTabs.Items[0]).Header.ToString() != "Запись" || ((TabItem)computerTabs.Items[1]).Header.ToString() != "Статус" || Control<TextBox>("DeployTarget").Text != @"C:\ProgramData\KiwiClient") throw new Exception("Server/computer tabs or default installation path are incorrect");
            if (!Control<StackPanel>("DeploymentPanel").IsEnabled) throw new Exception("Selected computer cannot be managed");
            if (args.Contains("--deployment-only"))
            {
                var busy = typeof(MainWindow).GetField("deploymentBusy", BindingFlags.Instance | BindingFlags.NonPublic);
                busy.SetValue(window, true);
                computerTabs.SelectedIndex = 1;
                double Luminance(Color color)
                {
                    static double Linear(byte value) { double s = value / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
                    return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
                }
                var modeProperty = typeof(Window).GetProperty("ThemeMode");
                Color? lightBackground = null;
                Color? darkBackground = null;
                foreach (string mode in new[] { "Light", "Dark" })
                {
                    modeProperty.SetValue(window, modeProperty.PropertyType.GetProperty(mode).GetValue(null));
                    window.Resources["ApplicationBackgroundBrush"] = new SolidColorBrush(mode == "Light" ? Color.FromRgb(0xf9, 0xf9, 0xf9) : Color.FromRgb(0x20, 0x20, 0x20));
                    var visual = (UIElement)window.Content;
                    visual.Measure(new Size(1080, 700));
                    visual.Arrange(new Rect(0, 0, 1080, 700));
                    visual.UpdateLayout();
                    if (window.Background is SolidColorBrush themeBackground)
                    {
                        if (mode == "Light") lightBackground = themeBackground.Color; else darkBackground = themeBackground.Color;
                    }
                    foreach (TabItem tab in tabs.Items.Cast<TabItem>().Concat(computerTabs.Items.Cast<TabItem>()))
                    {
                        if (tab.Background is not SolidColorBrush background || tab.Foreground is not SolidColorBrush foreground) throw new Exception("Tab colours unavailable in " + mode);
                        if (window.Background is not SolidColorBrush windowBackground) throw new Exception("Window colour unavailable in " + mode);
                        static byte Brighter(byte c) => (byte)Math.Min(255, Math.Round(c * 1.2, MidpointRounding.AwayFromZero));
                        Color expected = tab.IsSelected ? Color.FromRgb(0x28, 0x71, 0x3e) : Color.FromRgb(Brighter(windowBackground.Color.R), Brighter(windowBackground.Color.G), Brighter(windowBackground.Color.B));
                        if (background.Color != expected) throw new Exception($"Incorrect tab background in {mode}: {background.Color}, expected {expected}");
                        if (tab.Template.FindName("TabBorder", tab) is not Border border || border.Background is not SolidColorBrush rendered || rendered.Color != expected) throw new Exception("Tab template did not render the requested background");
                        double a = Luminance(background.Color), b = Luminance(foreground.Color);
                        if ((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) < 4.5) throw new Exception("Tab text contrast too low in " + mode);
                    }
                }
                if (!lightBackground.HasValue || !darkBackground.HasValue || lightBackground == darkBackground) throw new Exception("Window background did not follow theme changes");
                window.Resources.Remove("ApplicationBackgroundBrush");
                var apply = typeof(MainWindow).GetMethod("ApplyDeploymentStatus", BindingFlags.Instance | BindingFlags.NonPublic);
                apply.Invoke(window, new object[] { "Запущен" });
                if (!Control<TextBlock>("InstallationStatus").Text.Contains("установлен") || !Control<TextBlock>("ProcessStatus").Text.Contains("запущен")) throw new Exception("Running status is not shown");
                apply.Invoke(window, new object[] { "Установлен, остановлен" });
                if (!Control<TextBlock>("ProcessStatus").Text.Contains("остановлен")) throw new Exception("Stopped status is not shown");
                apply.Invoke(window, new object[] { "Не установлен" });
                if (!Control<TextBlock>("InstallationStatus").Text.Contains("не установлен")) throw new Exception("Missing status is not shown");
                Control<TextBox>("DeployTarget").Text = @"D:\KiwiClient";
                if (!Control<TextBlock>("InstallationStatus").Text.Contains("не проверена")) throw new Exception("Changing the installation path retained a stale status");
                var contentForStatus = (UIElement)window.Content;
                contentForStatus.Measure(new Size(window.Width - 16, window.Height - 40));
                contentForStatus.Arrange(new Rect(0, 0, window.Width - 16, window.Height - 40));
                contentForStatus.UpdateLayout();
                var statusScroll = (ScrollViewer)((TabItem)computerTabs.Items[1]).Content;
                if (statusScroll.ViewportHeight <= 0 || statusScroll.ViewportWidth <= 0) throw new Exception("Status tab is not visible in the initial window");
                string scriptName = "progress-test-" + Guid.NewGuid().ToString("N") + ".ps1";
                string scriptPath = Path.Combine(AppContext.BaseDirectory, "deployment", scriptName);
                Directory.CreateDirectory(Path.GetDirectoryName(scriptPath));
                try
                {
                    File.WriteAllText(scriptPath, "[Console]::Out.WriteLine('KIWI-PROGRESS|45|copying')\nStart-Sleep -Seconds 2\nWrite-Output 'done'\n");
                    using var received = new ManualResetEventSlim();
                    int progress = 0;
                    var run = typeof(MainWindow).GetMethod("RunDeployment", BindingFlags.Instance | BindingFlags.NonPublic);
                    var work = Task.Run(async () => await (Task<string>)run.Invoke(window, new object[] { scriptName, (Action<int, string>)((value, message) => { if (message == "copying") { progress = value; received.Set(); } }), Array.Empty<string>() }));
                    if (!received.Wait(TimeSpan.FromSeconds(10)) || progress != 45 || work.IsCompleted) throw new Exception("Progress was not delivered while the operation was running");
                    if (!work.Wait(TimeSpan.FromSeconds(10)) || work.Result.Trim() != "done") throw new Exception("Deployment result was not received");
                }
                finally { File.Delete(scriptPath); }
                string serverExe = Environment.GetEnvironmentVariable("KIWI_TEST_SERVER") ?? Path.GetFullPath(Path.Combine("src", "server", "bin", "Debug", "net10.0", "Kiwi.Server.exe"));
                if (!File.Exists(serverExe)) throw new Exception("Build the server before running deployment tests");
                var serverType = typeof(MainWindow).Assembly.GetType("Kiwi.Server.UI.ServerController");
                int testPort = 0;
                for (int attempt = 0; attempt < 100 && testPort == 0; attempt++)
                {
                    int candidate = Random.Shared.Next(49152, 65000);
                    var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, candidate);
                    try { listener.Start(); testPort = candidate; } catch (System.Net.Sockets.SocketException) { }
                    finally { listener.Stop(); }
                }
                if (testPort == 0) throw new Exception("No test port available");
                string serverSettings = Path.Combine(root, "managed-settings");
                string serverRecordings = Path.Combine(root, "managed-recordings");
                var deploymentStoragePath = (TextBox)storageType.GetField("path", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(storagePanel);
                deploymentStoragePath.Text = serverRecordings;
                if (Control<TextBox>("ServerRecordings").Text != serverRecordings) throw new Exception("Storage selection did not reach server settings");
                System.Diagnostics.Process managed = null;
                try
                {
                    var startServer = serverType.GetMethod("Start");
                    var startWork = Task.Run(async () => await (Task)startServer.Invoke(null, new object[] { serverExe, "127.0.0.1", testPort.ToString(), serverSettings, serverRecordings }));
                    if (!startWork.Wait(TimeSpan.FromSeconds(15))) throw new Exception("Server did not start");
                    if (!File.Exists(Path.Combine(serverRecordings, ".kiwi-storage.lock")) || (string)serverType.GetMethod("LoadStoragePath").Invoke(null, new object[] { serverSettings }) != serverRecordings) throw new Exception("Server did not use the selected storage directory");
                    managed = (System.Diagnostics.Process)serverType.GetMethod("Find").Invoke(null, new object[] { serverSettings });
                    if (managed == null) throw new Exception("Started server was not found from its saved state");
                    using var pendingClient = new System.Net.Sockets.TcpClient("127.0.0.1", testPort);
                    byte[] partial = System.Text.Encoding.ASCII.GetBytes("KIWI/1 ");
                    pendingClient.GetStream().Write(partial, 0, partial.Length);
                    Thread.Sleep(500);
                    var stopServer = serverType.GetMethod("Stop");
                    var stopWork = Task.Run(async () => await (Task)stopServer.Invoke(null, new object[] { serverSettings }));
                    Thread.Sleep(500);
                    if (stopWork.IsCompleted) throw new Exception("Server stopped before the active connection completed");
                    pendingClient.Close();
                    if (!stopWork.Wait(TimeSpan.FromSeconds(15)) || !managed.HasExited) throw new Exception("Server did not stop after the active connection completed");
                    if (serverType.GetMethod("Find").Invoke(null, new object[] { serverSettings }) != null) throw new Exception("Stopped server still appears active");
                    if (serverType.GetMethod("SavedConfiguration").Invoke(null, new object[] { serverSettings }) == null) throw new Exception("Server settings were not retained after stopping");
                }
                finally
                {
                    if (managed != null) { if (!managed.HasExited) { managed.Kill(true); managed.WaitForExit(); } managed.Dispose(); }
                }
                File.WriteAllText(Path.Combine(root, "OTHER-PC.txt"), "KIWI/1 SETTINGS 1 1 2000000 600 0\n");
                Invoke("Refresh_Click");
                if (Control<StackPanel>("DeploymentPanel").IsEnabled) throw new Exception("Management enabled without selection");
                Control<ListBox>("ComputerList").SelectedIndex = 0;
                apply.Invoke(window, new object[] { "Запущен" });
                Control<ListBox>("ComputerList").SelectedIndex = 1;
                if (!Control<TextBlock>("InstallationStatus").Text.Contains("не проверена")) throw new Exception("Status from another computer was retained");
                Control<ComboBox>("FpsBox").Text = "10";
                Invoke("RecordingStart_Click");
                if (File.ReadAllText(path).Trim() != "KIWI/1 SETTINGS 2 1.5 2000000 600 1" || Control<ComboBox>("FpsBox").Text != "10") throw new Exception("Recording start did not preserve saved settings or unsaved editor contents");
                Invoke("RecordingStop_Click");
                if (File.ReadAllText(path).Trim() != "KIWI/1 SETTINGS 3 1.5 2000000 600 0") throw new Exception("Recording stop was not saved");
                Console.WriteLine("PASS: tabs, contrast, live progress, server start and graceful stop, selection isolation");
                return 0;
            }
            tabs.SelectedIndex = 1;
            if (Control<ContentControl>("StorageHost").Content != storagePanel) throw new Exception("Storage is not hosted in the main window");
            var automatic = (CheckBox)storageType.GetField("automatic", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(storagePanel);
            if (automatic.IsChecked != true) throw new Exception("Saved retention policy was not loaded");
            savePolicy.Invoke(null, new object[] { root, 0 });
            if ((int)readPolicy.Invoke(null, new object[] { root }) != 0) throw new Exception("Automatic cleanup was not disabled");
            var storagePath = (TextBox)storageType.GetField("path", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(storagePanel);
            storagePath.Text = root;
            if (Control<TextBox>("ServerRecordings").Text != root) throw new Exception("Storage path did not update the server setting");
            Control<StackPanel>("ServerFields").IsEnabled = false;
            if (storagePath.IsEnabled) throw new Exception("Storage path can be changed while server settings are locked");
            Control<StackPanel>("ServerFields").IsEnabled = true;
            storageType.GetMethod("SaveStoragePath", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(storagePanel, null);
            var controllerType = typeof(MainWindow).Assembly.GetType("Kiwi.Server.UI.ServerController");
            if ((string)controllerType.GetMethod("LoadStoragePath").Invoke(null, new object[] { root }) != root) throw new Exception("Storage path was not saved");
            if (!Control<TextBox>("ServerRecordings").IsReadOnly) throw new Exception("Server tab allows editing a second storage path");
            Control<TextBox>("ServerRecordings").Text = Path.Combine(root, "another-path");
            typeof(MainWindow).GetField("serverLoadedDirectory", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(window, null);
            typeof(MainWindow).GetMethod("RefreshServerStatus", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
            if (Control<TextBox>("ServerRecordings").Text != root || storagePath.Text != root) throw new Exception("Saved storage path was not restored consistently");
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
            if (Status("ConnectionText") != "Агент на связи" || Status("RecordingText") != "Запись идёт") throw new Exception("Fresh status was not displayed");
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
            Control<ComboBox>("BitrateBox").SelectedIndex = 8;
            Control<TextBox>("MinutesBox").Text = "5";
            Invoke("Save_Click");
            if (File.ReadAllText(copy).Trim() != "KIWI/1 SETTINGS 2 60 17000000 300 0") throw new Exception("Clone, preset or minutes were not saved correctly");
            Control<TextBox>("MinutesBox").Text = "7";
            Invoke("Save_Click");
            if (File.ReadAllText(copy).Trim() != "KIWI/1 SETTINGS 2 60 17000000 300 0") throw new Exception("Invalid duration was accepted");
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
