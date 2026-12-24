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
        bool WireMatches(string wire, string values)
        {
            string[] parts = wire.Trim().Split(' ');
            return parts.Length >= 7 && parts[0] == "KIWI/1" && parts[1] == "SETTINGS" && Guid.TryParseExact(parts[2], "D", out _) && String.Join(" ", parts.Skip(3)) == values;
        }
        string root = Path.Combine(Path.GetTempPath(), "kiwi-ui-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            if (args.Contains("--fail-intentionally")) throw new InvalidOperationException("Intentional test failure");
            var resolvePath = typeof(MainWindow).Assembly.GetType("Kiwi.Server.UI.AppPaths").GetMethod("Resolve");
            string originalDirectory = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = root;
                string resolved = (string)resolvePath.Invoke(null, new object[] { @".\settings" });
                if (!String.Equals(resolved, Path.Combine(AppContext.BaseDirectory, "settings"), StringComparison.OrdinalIgnoreCase)) throw new Exception("Relative paths depend on the working directory");
            }
            finally { Environment.CurrentDirectory = originalDirectory; }
            string layoutRoot = Path.Combine(root, "layout");
            Directory.CreateDirectory(Path.Combine(layoutRoot, "server"));
            File.WriteAllText(Path.Combine(layoutRoot, "server", "Kiwi.Server.exe"), "test");
            var packageRootMethod = typeof(MainWindow).GetMethod("PackageRoot", BindingFlags.Static | BindingFlags.NonPublic);
            if (!String.Equals((string)packageRootMethod.Invoke(null, new object[] { layoutRoot }), layoutRoot, StringComparison.OrdinalIgnoreCase)) throw new Exception("New package paths not resolved from the UI directory");
            if (!String.Equals((string)packageRootMethod.Invoke(null, new object[] { Path.Combine(layoutRoot, "server-ui") }), layoutRoot, StringComparison.OrdinalIgnoreCase)) throw new Exception("Old package layout no longer resolves");
            var application = new App();
            application.InitializeComponent();
            var stopAll = typeof(MainWindow).Assembly.GetType("Kiwi.Server.UI.ClientShutdown").GetMethod("StopAll");
            var clientCalls = new List<string>();
            var clientProgress = new List<string>();
            Task<string> Remote(string name, string action)
            {
                clientCalls.Add(name + ":" + action);
                if (name == "B" && action == "stop") throw new IOException("нет связи");
                return Task.FromResult(action == "stop" ? "Клиент остановлен." : name == "C" ? "Не установлен" : name == "C" ? "Не установлен" : name == "D" ? "Установлен, остановлен\nВерсия: 1.02.003" : "Запущен");
            }
            var stoppedClients = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase) { ["E"] = DateTime.UtcNow };
            var shutdownTask = (Task)stopAll.Invoke(null, new object[] { new[] { "A", "B", "C", "D", "E" }, (Func<string, string, Task<string>>)Remote, (Action<string, string, int, int>)((name, action, _, _) => clientProgress.Add(name + ":" + action)), stoppedClients });
            try { shutdownTask.GetAwaiter().GetResult(); throw new Exception("Client shutdown failure was ignored"); }
            catch (IOException ex) { if (!ex.Message.Contains("B") || !ex.Message.Contains("Сервер оставлен работающим")) throw; }
            if (!clientCalls.SequenceEqual(new[] { "A:status", "A:stop", "B:status", "B:stop", "C:status", "D:status" })) throw new Exception("Client shutdown did not check each computer");
            if (!clientProgress.SequenceEqual(clientCalls)) throw new Exception("Client shutdown progress does not match actual actions");
            if (!stoppedClients.ContainsKey("A") || !stoppedClients.ContainsKey("D") || stoppedClients.ContainsKey("B")) throw new Exception("Client shutdown cache is incorrect");
            var window = new MainWindow();
            var storageSource = (TextBox)typeof(MainWindow).GetField("storagePathSource", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            T Control<T>(string name) where T : class => (T)window.FindName(name);
            void Invoke(string name) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(window, new object[] { window, new RoutedEventArgs() });
            Control<TextBox>("DirectoryBox").Text = root;
            Invoke("Refresh_Click");
            Invoke("Add_Click");
            if (Control<ComboBox>("FpsBox").Text != "5" || Control<ComboBox>("BitrateBox").Text != "2" || Control<ComboBox>("ScaleBox").Text != "75%") throw new Exception("New computer recording defaults are incorrect");
            Control<TextBox>("NameBox").Text = "TEST-PC";
            Control<ComboBox>("ScaleBox").Text = "100%";
            Control<ComboBox>("FpsBox").Text = "1,5";
            if (!Control<TextBlock>("HourlySize").Text.Contains("900 МБ")) throw new Exception("Default hourly bitrate estimate is incorrect");
            Control<ComboBox>("BitrateBox").SelectedIndex = 0;
            if (!Control<TextBlock>("HourlySize").Text.Contains("115")) throw new Exception("Preset hourly estimate is incorrect");
            Control<ComboBox>("BitrateBox").Text = "4";
            if (!Control<TextBlock>("HourlySize").Text.Contains("ГБ")) throw new Exception("Typed hourly estimate is incorrect");
            Control<ComboBox>("BitrateBox").Text = "ошибка";
            if (Control<TextBlock>("HourlySize").Text != "") throw new Exception("Invalid bitrate has an estimate");
            Control<ComboBox>("BitrateBox").Text = "2";
            Invoke("Save_Click");
            string path = Path.Combine(root, "TEST-PC.txt");
            Invoke("StartAll_Click");
            if (!File.ReadAllText(path).Trim().EndsWith(" 1")) throw new Exception("Start all did not enable recording");
            Invoke("StopAll_Click");
            if (!File.ReadAllText(path).Trim().EndsWith(" 0")) throw new Exception("Stop all did not disable recording");
            File.WriteAllText(path, "KIWI/1 SETTINGS 1 1.5 2000000 600 0\n");
            Invoke("Refresh_Click");
            Control<ListBox>("ComputerList").SelectedIndex = 0;
            if (!WireMatches(File.ReadAllText(path), "1.5 2000000 600 0")) throw new Exception("Initial settings were not migrated correctly");
            string migrated = File.ReadAllText(path);
            Invoke("Refresh_Click");
            Control<ListBox>("ComputerList").SelectedIndex = 0;
            Invoke("Save_Click");
            if (File.ReadAllText(path) != migrated) throw new Exception("Unchanged settings or repeated migration changed the revision");
            var storageType = typeof(MainWindow).Assembly.GetType("Kiwi.Server.UI.StoragePanel");
            var policyType = typeof(MainWindow).Assembly.GetType("RetentionPolicy");
            var readPolicy = policyType.GetMethod("Read");
            var savePolicy = policyType.GetMethod("Save");
            if ((int)readPolicy.Invoke(null, new object[] { root }) != 0) throw new Exception("Automatic cleanup must be disabled by default");
            savePolicy.Invoke(null, new object[] { root, 30 });
            var storagePanel = (UserControl)Activator.CreateInstance(storageType, new object[] { root, storageSource, Control<StackPanel>("ServerFields") });
            Control<ContentControl>("StorageHost").Content = storagePanel;
            var tabs = Control<TabControl>("MainTabs");
            var computerTabs = Control<TabControl>("ComputerTabs");
            if (tabs.Items.Count != 3 || ((TabItem)tabs.Items[0]).Header.ToString() != "Сервер" || ((TabItem)tabs.Items[1]).Header.ToString() != "Компьютеры" || ((TabItem)tabs.Items[2]).Header.ToString() != "Хранилище" || tabs.SelectedIndex != 0 || computerTabs.Items.Count != 2 || ((TabItem)computerTabs.Items[0]).Header.ToString() != "Запись" || ((TabItem)computerTabs.Items[1]).Header.ToString() != "Статус клиента" || Control<TextBox>("DeployTarget").Text != @"C:\ProgramData\KiwiClient") throw new Exception("Server/computer tabs or default installation path are incorrect");
            var applicationMark = Control<Image>("ApplicationMark");
            if (applicationMark.Source == null || applicationMark.HorizontalAlignment != HorizontalAlignment.Right || applicationMark.IsHitTestVisible) throw new Exception($"Application icon is missing or positioned incorrectly: source={applicationMark.Source}, alignment={applicationMark.HorizontalAlignment}, hit={applicationMark.IsHitTestVisible}");
            tabs.SelectedIndex = 1;
            if (!Control<StackPanel>("DeploymentPanel").IsEnabled) throw new Exception("Selected computer cannot be managed");
            if (args.Contains("--deployment-only"))
            {
                var busy = (HashSet<string>)typeof(MainWindow).GetField("deployments", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                busy.Add("TEST-PC");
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
                    visual.Measure(new Size(window.Width - 16, window.Height - 40));
                    visual.Arrange(new Rect(0, 0, window.Width - 16, window.Height - 40));
                    visual.UpdateLayout();
                    var deploymentScroll = Control<ScrollViewer>("DeploymentScroll");
                    if (deploymentScroll.ViewportHeight <= 0 || deploymentScroll.ScrollableHeight > 1) throw new Exception($"Status tab does not fit in {mode}: overflow {deploymentScroll.ScrollableHeight}");
                    visual.Measure(new Size(1080, 700));
                    visual.Arrange(new Rect(0, 0, 1080, 700));
                    visual.UpdateLayout();
                    if (window.Background is SolidColorBrush themeBackground)
                    {
                        if (mode == "Light") lightBackground = themeBackground.Color; else darkBackground = themeBackground.Color;
                    }
                    foreach (TabItem tab in tabs.Items.Cast<TabItem>().Concat(computerTabs.Items.Cast<TabItem>()))
                    {
                        if (tab.Background is not SolidColorBrush background || tab.Template.FindName("TabHeader", tab) is not ContentPresenter header || header.GetValue(System.Windows.Documents.TextElement.ForegroundProperty) is not SolidColorBrush foreground) throw new Exception("Tab colours unavailable in " + mode);
                        if (window.Background is not SolidColorBrush windowBackground) throw new Exception("Window colour unavailable in " + mode);
                        static byte Brighter(byte c) => (byte)Math.Min(255, Math.Round(c * 1.2, MidpointRounding.AwayFromZero));
                        static byte Darker(byte c) => (byte)Math.Round(c * 0.8, MidpointRounding.AwayFromZero);
                        Color expected = tab.IsSelected ? Color.FromRgb(0x28, 0x71, 0x3e) : (mode == "Light" ? Color.FromRgb(Darker(windowBackground.Color.R), Darker(windowBackground.Color.G), Darker(windowBackground.Color.B)) : Color.FromRgb(Brighter(windowBackground.Color.R), Brighter(windowBackground.Color.G), Brighter(windowBackground.Color.B)));
                        if (background.Color != expected) throw new Exception($"Incorrect tab background in {mode}: {background.Color}, expected {expected}");
                        if (tab.Template.FindName("TabBorder", tab) is not Border border || border.Background is not SolidColorBrush rendered || rendered.Color != expected) throw new Exception("Tab template did not render the requested background");
                        double a = Luminance(background.Color), b = Luminance(foreground.Color);
                        if ((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) < 4.5) throw new Exception("Tab text contrast too low in " + mode);
                    }
                    if (mode == "Light")
                    {
                        void CheckLabel(TextBlock label)
                        {
                            if (label.Foreground is not SolidColorBrush textBrush) throw new Exception("Label colour unavailable");
                            double a = Luminance(((SolidColorBrush)window.Background).Color), b = Luminance(textBrush.Color);
                            if ((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) < 4.5) throw new Exception("Light theme label contrast too low: " + label.Name + " " + textBrush.Color);
                        }
                        CheckLabel(Control<TextBlock>("EditorTitle"));
                        CheckLabel(Control<TextBlock>("StatusText"));
                        if (Control<TextBox>("DeployTarget").Foreground is not SolidColorBrush inputBrush || Luminance(inputBrush.Color) > 0.18) throw new Exception("Light theme input text is too light");
                        tabs.SelectedIndex = 2;
                        visual.UpdateLayout();
                        var storageLabel = (TextBlock)storageType.GetField("result", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(storagePanel);
                        CheckLabel(storageLabel);
                        tabs.SelectedIndex = 0;
                        visual.UpdateLayout();
                        CheckLabel(Control<TextBlock>("ServerStatus"));
                        tabs.SelectedIndex = 1;
                        visual.UpdateLayout();
                    }
                }
                if (!lightBackground.HasValue || !darkBackground.HasValue || lightBackground == darkBackground) throw new Exception("Window background did not follow theme changes");
                window.Resources.Remove("ApplicationBackgroundBrush");
                var apply = typeof(MainWindow).GetMethod("ApplyDeploymentStatus", BindingFlags.Instance | BindingFlags.NonPublic);
                apply.Invoke(window, new object[] { "Запущен\nВерсия: 1.02.003" });
                if (Control<TextBlock>("InstallationStatus").Text != "1.02.003") throw new Exception("Client version was not displayed");
                if (Control<TextBlock>("InstallationStatus").Text != "1.02.003" || Control<TextBlock>("ProcessStatus").Text != "Запущен") throw new Exception("Running status is not shown");
                if (!Control<Button>("ClientToggleButton").IsEnabled || (string)Control<Button>("ClientToggleButton").Content != "Остановить клиент") throw new Exception("Running client toggle is incorrect");
                apply.Invoke(window, new object[] { "Установлен, остановлен" });
                if (!Control<TextBlock>("ProcessStatus").Text.Contains("Остановлен")) throw new Exception("Stopped status is not shown");
                if (!Control<Button>("ClientToggleButton").IsEnabled || (string)Control<Button>("ClientToggleButton").Content != "Запустить клиент" || !Equals(Control<Border>("ProcessIndicator").Background, Brushes.Firebrick)) throw new Exception("Stopped client toggle or colour is incorrect");
                apply.Invoke(window, new object[] { "Не установлен" });
                if (!Control<TextBlock>("InstallationStatus").Text.Contains("Не установлен")) throw new Exception("Missing status is not shown");
                if (Control<Button>("ClientToggleButton").IsEnabled) throw new Exception("Missing client can be started");
                Control<TextBox>("DeployTarget").Text = @"D:\KiwiClient";
                if (!Control<TextBlock>("InstallationStatus").Text.Contains("Не проверена")) throw new Exception("Changing the installation path retained a stale status");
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
                Directory.CreateDirectory(serverSettings);
                File.WriteAllText(Path.Combine(serverSettings, "TECH-CONTROL.txt"), "KIWI/1 SETTINGS 10 1 1024000 600 1 50\n");
                var deploymentStoragePath = (TextBox)storageType.GetField("path", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(storagePanel);
                deploymentStoragePath.Text = serverRecordings;
                if (storageSource.Text != serverRecordings) throw new Exception("Storage selection did not reach server settings");
                System.Diagnostics.Process managed = null;
                try
                {
                    var startServer = serverType.GetMethod("Start");
                    var startWork = Task.Run(async () => await (Task)startServer.Invoke(null, new object[] { serverExe, "127.0.0.1", testPort.ToString(), serverSettings, serverRecordings }));
                    if (!startWork.Wait(TimeSpan.FromSeconds(15))) throw new Exception("Server did not start");
                    if (!File.Exists(Path.Combine(serverRecordings, ".kiwi-storage.lock")) || (string)serverType.GetMethod("LoadStoragePath").Invoke(null, new object[] { serverSettings }) != serverRecordings) throw new Exception("Server did not use the selected storage directory");
                    using (var settingsClient = new System.Net.Sockets.TcpClient("127.0.0.1", testPort))
                    using (var stream = settingsClient.GetStream())
                    {
                        byte[] request = System.Text.Encoding.ASCII.GetBytes("KIWI/1 GET TECH-CONTROL\n");
                        stream.Write(request);
                        using var reader = new StreamReader(stream, System.Text.Encoding.ASCII);
                        if (!WireMatches(reader.ReadLine(), "1 1024000 600 1 50")) throw new Exception("Server did not migrate and return selected computer settings with scaling");
                    }
                    managed = (System.Diagnostics.Process)serverType.GetMethod("Find").Invoke(null, new object[] { serverSettings });
                    if (managed == null) throw new Exception("Started server was not found from its saved state");
                    Control<TextBox>("DirectoryBox").Text = serverSettings;
                    typeof(MainWindow).GetMethod("RefreshServerStatus", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                    var serverIndicator = Control<System.Windows.Shapes.Ellipse>("ServerIndicator");
                    if (!Equals(serverIndicator.Fill, Brushes.ForestGreen) || !Equals(serverIndicator.Tag, SystemParameters.ClientAreaAnimation)) throw new Exception("Server running indicator does not pulse correctly");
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
                    typeof(MainWindow).GetMethod("RefreshServerStatus", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                    if (!Equals(serverIndicator.Tag, false)) throw new Exception("Stopped server indicator is still pulsing");
                    Control<TextBox>("DirectoryBox").Text = root;
                    if (serverType.GetMethod("SavedConfiguration").Invoke(null, new object[] { serverSettings }) == null) throw new Exception("Server settings were not retained after stopping");
                }
                finally
                {
                    if (managed != null) { if (!managed.HasExited) { managed.Kill(true); managed.WaitForExit(); } managed.Dispose(); }
                }
                busy.Clear();
                File.WriteAllText(Path.Combine(root, "OTHER-PC.txt"), "KIWI/1 SETTINGS 1 1 2000000 600 0\n");
                Invoke("Refresh_Click");
                if (Control<StackPanel>("DeploymentPanel").IsEnabled) throw new Exception("Management enabled without selection");
                Control<ListBox>("ComputerList").SelectedIndex = 0;
                apply.Invoke(window, new object[] { "Запущен" });
                Control<ListBox>("ComputerList").SelectedIndex = 1;
                if (Control<TextBlock>("InstallationStatus").Text.Contains("Установлен")) throw new Exception("Status from another computer was retained");
                Control<ComboBox>("FpsBox").Text = "10";
                string statusDirForToggle = Path.Combine(root, ".status");
                Directory.CreateDirectory(statusDirForToggle);
                string toggleStatusPath = Path.Combine(statusDirForToggle, "TEST-PC.txt");
                File.WriteAllText(toggleStatusPath, "0\n");
                typeof(MainWindow).GetMethod("RefreshIndicators", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                if (!Control<Button>("RecordingToggleButton").IsEnabled || (string)Control<Button>("RecordingToggleButton").Content != "Старт записи") throw new Exception("Stopped recording toggle incorrect");
                Invoke("RecordingToggle_Click");
                if (!WireMatches(File.ReadAllText(path), "1.5 2000000 600 1") || Control<ComboBox>("FpsBox").Text != "10") throw new Exception("Recording start did not preserve saved settings or unsaved editor contents");
                if (Control<Button>("RecordingToggleButton").IsEnabled) throw new Exception("Pending recording command can be repeated");
                File.WriteAllText(toggleStatusPath, "1\n");
                typeof(MainWindow).GetMethod("RefreshIndicators", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                if (!Control<Button>("RecordingToggleButton").IsEnabled || (string)Control<Button>("RecordingToggleButton").Content != "Стоп записи") throw new Exception("Active recording toggle incorrect");
                Invoke("RecordingToggle_Click");
                if (!WireMatches(File.ReadAllText(path), "1.5 2000000 600 0")) throw new Exception("Recording stop was not saved");
                Console.WriteLine("PASS: tabs, contrast, live progress, server start and graceful stop, selection isolation");
                return 0;
            }
            tabs.SelectedIndex = 2;
            if (Control<ContentControl>("StorageHost").Content != storagePanel) throw new Exception("Storage is not hosted in the main window");
            var automatic = (CheckBox)storageType.GetField("automatic", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(storagePanel);
            if (automatic.IsChecked != true) throw new Exception("Saved retention policy was not loaded");
            savePolicy.Invoke(null, new object[] { root, 0 });
            if ((int)readPolicy.Invoke(null, new object[] { root }) != 0) throw new Exception("Automatic cleanup was not disabled");
            var storagePath = (TextBox)storageType.GetField("path", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(storagePanel);
            storagePath.Text = root;
            if (storageSource.Text != root) throw new Exception("Storage path did not update the server setting");
            Control<StackPanel>("ServerFields").IsEnabled = false;
            if (storagePath.IsEnabled) throw new Exception("Storage path can be changed while server settings are locked");
            Control<StackPanel>("ServerFields").IsEnabled = true;
            storageType.GetMethod("SaveStoragePath", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(storagePanel, null);
            var controllerType = typeof(MainWindow).Assembly.GetType("Kiwi.Server.UI.ServerController");
            if ((string)controllerType.GetMethod("LoadStoragePath").Invoke(null, new object[] { root }) != root) throw new Exception("Storage path was not saved");
            if (window.FindName("ServerRecordings") != null || window.FindName("ServerSettings") != null) throw new Exception("Server tab contains duplicate paths");
            storageSource.Text = Path.Combine(root, "another-path");
            typeof(MainWindow).GetField("serverLoadedDirectory", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(window, null);
            typeof(MainWindow).GetMethod("RefreshServerStatus", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
            if (storageSource.Text != root || storagePath.Text != root) throw new Exception("Saved storage path was not restored consistently");
            var storageResult = (TextBlock)storageType.GetField("estimateSummary", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(storagePanel);
            storagePath.Text = root;
            if (!storageResult.Text.Contains("Компьютеров: 1") || !storageResult.Text.Contains("свободно на диске:", StringComparison.OrdinalIgnoreCase)) throw new Exception("Automatic storage estimate failed");
            string newStorage = Path.Combine(root, "new-storage", "recordings");
            storagePath.Text = newStorage;
            if (Directory.Exists(newStorage)) throw new Exception("Estimating storage created a directory");
            storagePath.Text = path;
            if (!storageResult.Text.Contains("Не удалось определить свободное место")) throw new Exception("Invalid storage path was not reported");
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
            tabs.SelectedIndex = 1;
            string statusDir = Path.Combine(root, ".status");
            Directory.CreateDirectory(statusDir);
            string statusPath = Path.Combine(statusDir, "TEST-PC.txt");
            File.WriteAllText(statusPath, "1\n");
            File.WriteAllText(Path.Combine(statusDir, "TEST-PC.detail"), "screen_size: 1920x1080\ngeneration: 2\nrecording_requested: 1\nrecording_active: 1\nqueue_files: 3\nqueue_bytes: 4096\noldest_fragment_seconds: 10\nlast_error: none\ndropped_fragments: 0\n");
            void RefreshIndicators() => typeof(MainWindow).GetMethod("RefreshIndicators", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
            string Status(string property) => (string)Control<ListBox>("ComputerList").SelectedItem.GetType().GetProperty(property).GetValue(Control<ListBox>("ComputerList").SelectedItem);
            RefreshIndicators();
            if (Control<TextBlock>("ScreenSizeText").Text != "1920 × 1080 пикс.") throw new Exception("Screen size was not displayed");
            var readScreenSize = typeof(MainWindow).Assembly.GetType("Kiwi.Server.UI.SettingsRepository").GetMethod("ReadScreenSize");
            string ScreenSize() => (string)readScreenSize.Invoke(null, new object[] { root, "TEST-PC", DateTime.UtcNow });
            string detailPath = Path.Combine(statusDir, "TEST-PC.detail");
            string savedDetail = File.ReadAllText(detailPath);
            File.WriteAllText(detailPath, "generation: 2\n");
            if (ScreenSize() != "Недоступен") throw new Exception("Legacy client has a screen size");
            File.WriteAllText(detailPath, "screen_size: -1x1080\n");
            if (ScreenSize() != "Недоступен") throw new Exception("Invalid screen size was accepted");
            File.WriteAllText(detailPath, savedDetail);
            if (!Control<TextBlock>("DetailsText").Text.Contains("4096 байт") || !Control<TextBlock>("DetailsText").Text.Contains("ID настроек: 2")) throw new Exception("Detailed agent status was not displayed");
            if (Status("ConnectionText") != "Агент на связи" || Status("RecordingText") != "Запись идёт") throw new Exception("Fresh status was not displayed");
            var applyDeploymentStatus = typeof(MainWindow).GetMethod("ApplyDeploymentStatus", BindingFlags.Instance | BindingFlags.NonPublic);
            applyDeploymentStatus.Invoke(window, new object[] { "Установлен, остановлен" });
            if (Status("RecordingText") != "Состояние записи неизвестно") throw new Exception("Stopped client retained its old recording status");
            File.SetLastWriteTimeUtc(statusPath, DateTime.UtcNow.AddSeconds(1));
            RefreshIndicators();
            if (Status("RecordingText") != "Запись идёт") throw new Exception("New heartbeat after stopping was ignored");
            object selected = Control<ListBox>("ComputerList").SelectedItem;
            if (!Equals(selected.GetType().GetProperty("ConnectionBrush").GetValue(selected), Brushes.DeepSkyBlue) ||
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
            if (Control<TextBlock>("ScreenSizeText").Text != "1920 × 1080 пикс.") throw new Exception("Stopped recording hid screen size");
            if ((bool)selected.GetType().GetProperty("PulseEnabled").GetValue(selected) ||
                !Equals(selected.GetType().GetProperty("RecordingBrush").GetValue(selected), Brushes.Firebrick) ||
                !Equals(Control<Border>("ConnectionIndicator").Background, Brushes.DeepSkyBlue) || !Equals(Control<Border>("RecordingIndicator").Background, Brushes.Firebrick))
                throw new Exception("Inactive recording still appears active");
            File.SetLastWriteTimeUtc(statusPath, DateTime.UtcNow.AddMinutes(-1));
            RefreshIndicators();
            if (Status("RecordingText") != "Состояние записи неизвестно") throw new Exception("Stale status was shown as current");
            if (!Equals(selected.GetType().GetProperty("RecordingBrush").GetValue(selected), SystemColors.GrayTextBrush) || Control<Button>("RecordingToggleButton").IsEnabled) throw new Exception("Unknown recording status did not disable toggle or show gray");
            if (Control<TextBlock>("ScreenSizeText").Text != "Недоступен") throw new Exception("Stale screen size was displayed");
            if (!Control<TextBlock>("DetailsText").Text.Contains("недоступны")) throw new Exception("Stale details were shown as current");
            Control<ComboBox>("BitrateBox").Text = "3";
            Control<CheckBox>("RecordingBox").IsChecked = true;
            Invoke("Save_Click");
            if (!WireMatches(File.ReadAllText(path), "1.5 3000000 600 1")) throw new Exception("Updated settings were not saved correctly");
            if (File.ReadAllText(path).Split(' ')[2] == migrated.Split(' ')[2]) throw new Exception("Changed settings reused the previous revision");
            File.WriteAllText(path, "KIWI/1 SETTINGS 3 2 4000000 600 0\n");
            Control<ComboBox>("FpsBox").Text = "20";
            Invoke("Save_Click");
            if (File.ReadAllText(path).Trim() != "KIWI/1 SETTINGS 3 2 4000000 600 0") throw new Exception("External changes were overwritten");
            Invoke("Refresh_Click");
            Control<ListBox>("ComputerList").SelectedIndex = 0;
            Invoke("Clone_Click");
            if (Control<TextBox>("NameBox").Text != "TEST-PC-Copy") throw new Exception("Clone name was not filled in");
            string copy = Path.Combine(root, "TEST-PC-Copy.txt");
            if (Control<TextBox>("NameBox").IsReadOnly || File.Exists(copy)) throw new Exception("Clone name cannot be edited or was saved prematurely");
            Control<TextBox>("NameBox").Text = "TEST-PC-New";
            if (Control<TextBox>("NameBox").Text != "TEST-PC-New") throw new Exception("Clone name did not change");
            Control<TextBox>("NameBox").Text = "TEST-PC-Copy";
            Invoke("Save_Click");
            if (!WireMatches(File.ReadAllText(copy), "2 4000000 600 0")) throw new Exception("Clone was not saved correctly");
            Invoke("Refresh_Click");
            Control<ListBox>("ComputerList").SelectedIndex = 1;
            Invoke("Clone_Click");
            Invoke("Save_Click");
            if (!Control<TextBlock>("StatusText").Text.Contains("уже существует") || !WireMatches(File.ReadAllText(copy), "2 4000000 600 0"))
                throw new Exception("Existing clone was overwritten or not reported");
            Invoke("Refresh_Click");
            Control<ListBox>("ComputerList").SelectedIndex = 0;
            Control<ComboBox>("FpsBox").Text = "60";
            Control<ComboBox>("BitrateBox").SelectedIndex = 8;
            Control<TextBox>("MinutesBox").Text = "5";
            Invoke("Save_Click");
            if (!WireMatches(File.ReadAllText(copy), "60 17000000 300 0")) throw new Exception("Clone, preset or minutes were not saved correctly");
            Control<TextBox>("MinutesBox").Text = "7";
            Invoke("Save_Click");
            if (!WireMatches(File.ReadAllText(copy), "60 17000000 300 0")) throw new Exception("Invalid duration was accepted");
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
            var scaleBox = Control<ComboBox>("ScaleBox");
            string[] scalePresets = { "10%", "20%", "25%", "30%", "40%", "50%", "60%", "70%", "75%", "100%" };
            if (!scaleBox.IsEditable || !scaleBox.Items.Cast<ComboBoxItem>().Select(item => item.Content.ToString()).SequenceEqual(scalePresets)) throw new Exception("Scale presets are incorrect");
            scaleBox.SelectedIndex = 5;
            Invoke("Save_Click");
            if (!File.ReadAllText(copy).Trim().EndsWith(" 50")) throw new Exception("Scale was not saved");
            scaleBox.Text = "0";
            Invoke("Save_Click");
            if (!Control<TextBlock>("StatusText").Text.Contains("Масштаб") || !File.ReadAllText(copy).Trim().EndsWith(" 50")) throw new Exception("Invalid scale was accepted");
            scaleBox.Text = "37%";
            Invoke("Save_Click");
            if (!File.ReadAllText(copy).Trim().EndsWith(" 37")) throw new Exception("Custom scale was not saved");
            string copyStatus = Path.Combine(statusDir, "TEST-PC-Copy.txt");
            File.WriteAllText(copyStatus, "0\n");
            RefreshIndicators();
            Invoke("RecordingToggle_Click");
            if (!File.ReadAllText(copy).Trim().EndsWith(" 1 37")) throw new Exception("Recording action lost saved scale");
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
