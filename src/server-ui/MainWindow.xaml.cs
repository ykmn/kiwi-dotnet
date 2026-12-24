using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Kiwi.Server.UI;

public partial class MainWindow : Window
{
    private ComputerViewModel selected;
    private bool creating;
    private string loadedDirectory;
    private readonly HashSet<string> deployments = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> statusChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> confirmedStoppedClients = new(StringComparer.OrdinalIgnoreCase);
    private bool DeploymentBusy => selected != null && deployments.Contains(selected.Name);
    private bool serverBusy;
    private int serverDisplayedId;
    private string serverLoadedDirectory;
    private int deploymentVersion;
    private bool? remoteClientRunning;
    private bool? pendingRecording;
    private DateTime pendingRecordingUntil;
    private readonly TextBox storagePathSource = new();
    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    internal static string PackageRoot(string baseDirectory)
    {
        return File.Exists(Path.Combine(baseDirectory, "server", "Kiwi.Server.exe"))
            ? Path.GetFullPath(baseDirectory) : Path.GetFullPath(Path.Combine(baseDirectory, ".."));
    }

    public MainWindow()
    {
        InitializeComponent();
        Title = "Kiwi Server " + (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "—");
        DeployServer.Text = Environment.MachineName;
        string packageRoot = PackageRoot(AppContext.BaseDirectory);
        bool newLayout = String.Equals(Path.TrimEndingDirectorySeparator(packageRoot), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);
        DeployPackage.Text = newLayout ? @".\client" : Path.Combine(packageRoot, "client");
        var args = Environment.GetCommandLineArgs();
        string localSettings = Path.Combine(AppContext.BaseDirectory, "settings");
        string portableServer = Path.Combine(packageRoot, "server");
        ServerExecutable.Text = newLayout ? @".\server\Kiwi.Server.exe" : Path.Combine(portableServer, "Kiwi.Server.exe");
        storagePathSource.Text = newLayout ? @".\server\recordings" : Path.Combine(portableServer, "recordings");
        string defaultSettings = !newLayout && !Directory.Exists(localSettings) && File.Exists(Path.Combine(portableServer, "Kiwi.Server.exe"))
            ? Path.Combine(portableServer, "settings") : @".\settings";
        DirectoryBox.Text = args.Length > 1 ? args[1] : defaultSettings;
        RefreshList();
        statusTimer.Tick += (_, _) => { RefreshIndicators(); RefreshServerStatus(); };
        statusTimer.Start();
        RefreshServerStatus();
        Closed += (_, _) => statusTimer.Stop();
    }

    private void RefreshIndicators()
    {
        if (loadedDirectory == null || ComputerList.ItemsSource is not IEnumerable<ComputerViewModel> computers) return;
        foreach (var computer in computers)
        {
            var status = SettingsRepository.ReadStatus(loadedDirectory, computer.Name, DateTime.UtcNow);
            if (status.Connected && confirmedStoppedClients.TryGetValue(computer.Name, out var stoppedAt) &&
                File.GetLastWriteTimeUtc(Path.Combine(loadedDirectory, ".status", computer.Name + ".txt")) > stoppedAt)
                confirmedStoppedClients.Remove(computer.Name);
            if (confirmedStoppedClients.ContainsKey(computer.Name)) computer.SetStatus(false, false);
            else computer.SetStatus(status.Connected, status.Recording);
        }
        if (selected != null) UpdateDetails(selected);
    }

    private void UpdateDetails(ComputerViewModel computer)
    {
        string requested = Settings.TryParse(computer.Wire, out var settings) ? (settings.Recording ? "вкл." : "выкл.") + $" (ID {settings.Revision})" : "неизвестно";
        DetailsText.Text = "Настройки сервера: " + requested + "\n" + SettingsRepository.ReadDetails(loadedDirectory, computer.Name, DateTime.UtcNow);
        ScreenSizeText.Text = SettingsRepository.ReadScreenSize(loadedDirectory, computer.Name, DateTime.UtcNow);
        ConnectionStatus.Text = computer.IsOnline ? "На связи" : "Нет данных";
        RecordingStatus.Text = !computer.IsOnline ? "Неизвестно" : computer.IsRecording ? "Идёт" : "Не идёт";
        ConnectionIndicator.Background = computer.IsOnline ? Brushes.DeepSkyBlue : Brushes.DimGray;
        ConnectionStatus.Foreground = computer.IsOnline ? Brushes.Black : Brushes.White;
        RecordingIndicator.Background = !computer.IsOnline ? Brushes.DimGray : computer.IsRecording ? Brushes.DarkGreen : Brushes.Firebrick;
        if (pendingRecording.HasValue && computer.IsOnline && (pendingRecording.Value == computer.IsRecording || DateTime.UtcNow >= pendingRecordingUntil)) pendingRecording = null;
        if (RecordingToggleButton != null)
        {
            RecordingToggleButton.Content = computer.IsRecording ? "Стоп записи" : "Старт записи";
            RecordingToggleButton.IsEnabled = computer.IsOnline && !pendingRecording.HasValue;
            RecordingToggleButton.ToolTip = !computer.IsOnline ? "Нет свежих данных о записи." : pendingRecording.HasValue ? "Ожидается применение предыдущей команды." : null;
        }
    }

    private void RefreshList(string select = null)
    {
        try
        {
            string directory = AppPaths.Resolve(DirectoryBox.Text);
            var computers = new List<ComputerViewModel>();
            foreach (var entry in SettingsRepository.Load(directory))
                computers.Add(new ComputerViewModel(entry.Name, entry.Wire));
            loadedDirectory = directory;
            if (StorageHost.Content is not StoragePanel storage || !String.Equals(storage.SettingsDirectory, directory, StringComparison.OrdinalIgnoreCase))
                StorageHost.Content = new StoragePanel(directory, storagePathSource, ServerFields);
            ComputerList.ItemsSource = computers;
            RefreshIndicators();
            if (StorageHost.Content is StoragePanel panel) panel.RefreshEstimate();
            ComputerList.SelectedItem = computers.FirstOrDefault(c => String.Equals(c.Name, select, StringComparison.OrdinalIgnoreCase));
            if (ComputerList.SelectedItem == null) ClearEditor();
            StatusText.Text = computers.Count == 0 ? "Нет настроенных компьютеров. Добавьте компьютер по его имени Windows." :
                $"Компьютеров: {computers.Count}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            loadedDirectory = null;
            StorageHost.Content = new TextBlock { Text = "Не удалось загрузить папку настроек. Укажите доступную папку на вкладке «Компьютеры» и нажмите «Обновить».", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24) };
            ComputerList.ItemsSource = null;
            ClearEditor();
            StatusText.Text = "Не удалось прочитать папку настроек: " + ex.Message;
        }
        RefreshServerStatus();
    }

    private void ClearEditor()
    {
        selected = null;
        deploymentVersion++;
        if (DeploymentPanel != null) DeploymentPanel.IsEnabled = false;
        ResetDeploymentStatus();
        ClearDeploymentProgress();
        pendingRecording = null;
        if (ScreenSizeText != null) ScreenSizeText.Text = "Недоступен";
        if (ConnectionStatus != null) ConnectionStatus.Text = "Нет данных";
        if (RecordingStatus != null) RecordingStatus.Text = "Неизвестно";
        if (ConnectionIndicator != null) ConnectionIndicator.Background = RecordingIndicator.Background = Brushes.DimGray;
        if (ConnectionStatus != null) ConnectionStatus.Foreground = Brushes.White;
        if (RecordingToggleButton != null) RecordingToggleButton.IsEnabled = false;
        creating = false;
        Editor.IsEnabled = false;
        CloneButton.IsEnabled = false;
        DeleteButton.IsEnabled = false;
        EditorTitle.Text = "Выберите компьютер";
        DetailsText.Text = "Выберите компьютер";
        NameBox.Text = FpsBox.Text = BitrateBox.Text = MinutesBox.Text = ScaleBox.Text = "";
        RecordingBox.IsChecked = false;
    }

    private void ComputerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ComputerList.SelectedItem is not ComputerViewModel computer) { ClearEditor(); return; }
        selected = computer;
        pendingRecording = null;
        deploymentVersion++;
        ResetDeploymentStatus();
        ClearDeploymentProgress();
        DeploymentPanel.IsEnabled = true;
        DeployButtons.IsEnabled = !DeploymentBusy;
        if (DeploymentBusy) DeployStatus.Text = "Операция на этом компьютере выполняется…";
        UpdateDetails(computer);
        creating = false;
        Editor.IsEnabled = true;
        EditorTitle.Text = computer.Name;
        DeleteButton.IsEnabled = true;
        NameBox.Text = computer.Name;
        NameBox.IsReadOnly = true;
        if (Settings.TryParse(computer.Wire, out var settings))
        {
            FpsBox.Text = settings.Fps.ToString("G29", CultureInfo.InvariantCulture);
            BitrateBox.Text = (settings.Bitrate / 1000000m).ToString("G29", CultureInfo.InvariantCulture);
            MinutesBox.Text = (settings.FragmentSeconds / 60m).ToString("G29", CultureInfo.InvariantCulture);
            ScaleBox.Text = settings.ScalePercent.ToString(CultureInfo.InvariantCulture) + "%";
            CloneButton.IsEnabled = true;
            RecordingBox.IsChecked = settings.Recording;
            StatusText.Text = $"ID настроек: {settings.Revision}.";
        }
        else
        {
            FpsBox.Text = BitrateBox.Text = MinutesBox.Text = ScaleBox.Text = "";
            CloneButton.IsEnabled = false;
            RecordingBox.IsChecked = false;
            StatusText.Text = "Файл настроек повреждён или имеет неизвестный формат. Исправление через интерфейс отключено.";
            Editor.IsEnabled = false;
        }
        if (ComputerTabs.SelectedIndex == 1 && !DeploymentBusy) _ = CheckRemoteStatus();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (loadedDirectory == null) { StatusText.Text = "Сначала выберите доступную папку настроек."; return; }
        ComputerList.SelectedItem = null;
        selected = null;
        creating = true;
        ComputerTabs.SelectedIndex = 0;
        Editor.IsEnabled = true;
        EditorTitle.Text = "Новый компьютер";
        NameBox.IsReadOnly = false;
        NameBox.Text = "";
        FpsBox.Text = "5";
        BitrateBox.Text = "2";
        MinutesBox.Text = "10";
        ScaleBox.Text = "75%";
        RecordingBox.IsChecked = false;
        NameBox.Focus();
        StatusText.Text = "Укажите точное имя компьютера Windows.";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (loadedDirectory == null || !String.Equals(AppPaths.Resolve(DirectoryBox.Text), loadedDirectory, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Папка изменилась. Нажмите «Обновить».");
            string name = NameBox.Text.Trim();
            string revision = SettingsRepository.Save(loadedDirectory, name, creating, selected?.Wire,
                FpsBox.Text, BitrateBox.Text, MinutesBox.Text, RecordingBox.IsChecked == true, ScaleBox.Text);
            RefreshList(name);
            StatusText.Text = $"Настройки для {name} сохранены. ID {revision}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            StatusText.Text = "Не удалось сохранить: " + ex.Message;
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshList();

    private void Clone_Click(object sender, RoutedEventArgs e)
    {
        if (selected == null || !Settings.TryParse(selected.Wire, out var settings)) return;
        string copyName = selected.Name + "-Copy";
        Add_Click(sender, e);
        EditorTitle.Text = "Копия настроек";
        NameBox.Text = copyName;
        FpsBox.Text = settings.Fps.ToString("G29", CultureInfo.InvariantCulture);
        BitrateBox.Text = (settings.Bitrate / 1000000m).ToString("G29", CultureInfo.InvariantCulture);
        MinutesBox.Text = (settings.FragmentSeconds / 60m).ToString("G29", CultureInfo.InvariantCulture);
        ScaleBox.Text = settings.ScalePercent.ToString(CultureInfo.InvariantCulture) + "%";
        RecordingBox.IsChecked = settings.Recording;
        NameBox.Focus();
        NameBox.SelectAll();
        StatusText.Text = "Укажите имя нового компьютера и сохраните настройки.";
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (selected == null || loadedDirectory == null) return;
        var target = selected;
        if (MessageBox.Show(this, $"Удалить настройки компьютера «{target.Name}»? Записи сохранятся. Клиент может продолжить работу с последними сохранёнными настройками.", "Удаление компьютера", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        DeleteSelected();
    }

    private void DeleteSelected()
    {
        var target = selected;
        if (target == null || loadedDirectory == null) return;
        try
        {
            if (!String.Equals(AppPaths.Resolve(DirectoryBox.Text), loadedDirectory, StringComparison.OrdinalIgnoreCase)) throw new IOException("Папка изменилась. Обновите список.");
            SettingsRepository.Delete(loadedDirectory, target.Name, target.Wire);
            RefreshList();
            StatusText.Text = $"Настройки компьютера {target.Name} удалены. Записи сохранены.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            StatusText.Text = "Не удалось удалить настройки: " + ex.Message;
        }
    }

    private void ChangeMinutes(int delta)
    {
        if (decimal.TryParse(MinutesBox.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var current))
        {
            int[] divisors = { 1, 2, 3, 4, 5, 6, 10, 12, 15, 20, 30, 60 };
            int? next = delta > 0
                ? divisors.Where(value => value > current).Select(value => (int?)value).FirstOrDefault()
                : divisors.Where(value => value < current).Select(value => (int?)value).LastOrDefault();
            if (next.HasValue) MinutesBox.Text = next.Value.ToString(CultureInfo.InvariantCulture);
        }
    }

    private void MinutesDown_Click(object sender, RoutedEventArgs e) => ChangeMinutes(-1);
    private void MinutesUp_Click(object sender, RoutedEventArgs e) => ChangeMinutes(1);

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Выберите папку настроек сервера", Multiselect = false };
        if (dialog.ShowDialog(this) == true) { DirectoryBox.Text = dialog.FolderName; RefreshList(); }
    }

    private void BrowseServerExecutable_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Выберите файл сервера Kiwi", Filter = "Приложения (*.exe)|*.exe|Все файлы (*.*)|*.*", CheckFileExists = true };
        try { string current = AppPaths.Resolve(ServerExecutable.Text); if (File.Exists(current)) dialog.FileName = current; }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { }
        if (dialog.ShowDialog(this) == true) ServerExecutable.Text = dialog.FileName;
    }

    private void BrowseClientPackage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Выберите папку пакета клиента", Multiselect = false };
        if (dialog.ShowDialog(this) == true) DeployPackage.Text = dialog.FolderName;
    }

    private void RefreshServerStatus()
    {
        if (serverBusy || ServerStatus == null || String.IsNullOrWhiteSpace(DirectoryBox.Text)) return;
        try
        {
            string directory = AppPaths.Resolve(DirectoryBox.Text);
            if (!String.Equals(serverLoadedDirectory, directory, StringComparison.OrdinalIgnoreCase))
            {
                var saved = ServerController.SavedConfiguration(directory);
                if (saved.HasValue)
                {
                    ServerExecutable.Text = saved.Value.Executable;
                    ServerAddress.Text = saved.Value.Address;
                    ServerPort.Text = saved.Value.Port.ToString(CultureInfo.InvariantCulture);
                    storagePathSource.Text = saved.Value.Recordings;
                }
                if (!ServerController.Details(directory).HasValue)
                    storagePathSource.Text = ServerController.LoadStoragePath(directory) ?? storagePathSource.Text;
                serverLoadedDirectory = directory;
                serverDisplayedId = 0;
            }
            var details = ServerController.Details(directory);
            bool running = details.HasValue;
            if (running && serverDisplayedId != details.Value.Id)
            {
                var server = details.Value;
                ServerExecutable.Text = server.Executable;
                ServerAddress.Text = server.Address;
                ServerPort.Text = server.Port.ToString(CultureInfo.InvariantCulture);
                storagePathSource.Text = server.Recordings;
                serverDisplayedId = server.Id;
            }
            if (!running) serverDisplayedId = 0;
            bool occupied = !running && Int32.TryParse(ServerPort.Text, out int port) && port > 0 && port <= 65535 && ServerController.PortInUse(port);
            bool listening = running && ServerController.PortInUse(details.Value.Port);
            ServerStatus.Text = running ? listening ? $"Сервер запущен · PID {details.Value.Id}" : "Процесс работает, порт не прослушивается; возможно, сервер завершает передачи" : occupied ? "Порт занят; процесс не управляется из этого интерфейса" : "Сервер остановлен";
            ServerIndicator.Fill = listening ? Brushes.ForestGreen : running || occupied ? Brushes.DarkOrange : SystemColors.GrayTextBrush;
            ServerIndicator.Tag = listening && SystemParameters.ClientAreaAnimation;
            ServerStartButton.IsEnabled = !running && !occupied;
            ServerStopButton.IsEnabled = running;
            ServerFields.IsEnabled = !running;
            DirectoryBox.IsReadOnly = running;
            BrowseSettingsButton.IsEnabled = !running;
        }
        catch (Exception ex)
        {
            ServerStatus.Text = "Не удалось определить состояние сервера: " + ex.Message;
            ServerIndicator.Fill = Brushes.Firebrick;
            ServerIndicator.Tag = false;
            ServerStartButton.IsEnabled = ServerStopButton.IsEnabled = false;
        }
    }

    private async void ServerStart_Click(object sender, RoutedEventArgs e)
    {
        if (serverBusy) return;
        serverBusy = true;
        ServerStartButton.IsEnabled = ServerStopButton.IsEnabled = false;
        ServerFields.IsEnabled = false;
        DirectoryBox.IsReadOnly = true;
        BrowseSettingsButton.IsEnabled = false;
        ServerStatus.Text = "Запуск сервера…";
        ServerMessage.Text = "Проверяем настройки и ожидаем открытия порта.";
        try
        {
            if (loadedDirectory == null || !String.Equals(AppPaths.Resolve(DirectoryBox.Text), loadedDirectory, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Папка настроек изменилась. Обновите список компьютеров перед запуском.");
            await ServerController.Start(ServerExecutable.Text.Trim(), ServerAddress.Text.Trim(), ServerPort.Text.Trim(), loadedDirectory, storagePathSource.Text);
            DeployPort.Text = ServerPort.Text.Trim();
            ServerMessage.Text = "Сервер запущен. Для подключения клиентов проверьте доступность порта с их компьютеров.";
        }
        catch (Exception ex) { ServerMessage.Text = "Не удалось запустить сервер: " + ex.Message; }
        finally { serverBusy = false; RefreshServerStatus(); }
    }

    private async void ServerStop_Click(object sender, RoutedEventArgs e)
    {
        if (serverBusy) return;
        var choice = MessageBox.Show(this,
            "Остановить клиентов на всех компьютерах из списка перед остановкой сервера?\n\n«Да» — остановить клиентов и сервер.\n«Нет» — остановить только сервер.\n«Отмена» — ничего не останавливать.\n\nДля клиентов используется WinRM и указанная на вкладке «Статус» папка установки: " + DeployTarget.Text.Trim(),
            "Остановка сервера", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (choice == MessageBoxResult.Cancel) return;
        serverBusy = true;
        ServerStartButton.IsEnabled = ServerStopButton.IsEnabled = false;
        ServerStatus.Text = "Остановка сервера…";
        ServerMessage.Text = "Ожидаем завершения активных подключений и передачи записей.";
        try
        {
            if (choice == MessageBoxResult.Yes)
            {
                if (loadedDirectory == null || !String.Equals(AppPaths.Resolve(DirectoryBox.Text), loadedDirectory, StringComparison.OrdinalIgnoreCase)) throw new IOException("Папка настроек изменилась. Обновите список компьютеров.");
                string target = DeployTarget.Text.Trim();
                if (String.IsNullOrWhiteSpace(target)) throw new IOException("Укажите папку установки клиента на вкладке «Статус».");
                string[] computers = SettingsRepository.Load(loadedDirectory).Select(entry => entry.Name).ToArray();
                await ClientShutdown.StopAll(computers,
                    (computer, action) => RunDeployment("manage-remote.ps1", null, "-ComputerName", computer, "-TargetDirectory", target, "-Action", action),
                    (computer, action, index, total) => ServerMessage.Text = action == "status"
                        ? $"Проверяем состояние клиента на {computer} ({index} из {total})…"
                        : $"Останавливаем клиент на {computer} ({index} из {total})…", confirmedStoppedClients);
            }
            ServerMessage.Text = "Ожидаем завершения активных подключений и передачи записей.";
            await ServerController.Stop(DirectoryBox.Text.Trim());
            ServerMessage.Text = "Сервер остановлен.";
        }
        catch (Exception ex) { ServerMessage.Text = "Не удалось остановить сервер: " + ex.Message; }
        finally { serverBusy = false; RefreshServerStatus(); }
    }

    private void ServerRefresh_Click(object sender, RoutedEventArgs e) => RefreshServerStatus();

    private async Task<string> RunDeployment(string script, Action<int, string> progress, params string[] arguments)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "deployment", script);
        if (!File.Exists(path)) throw new IOException("Не найден скрипт управления: " + path);
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string value in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", path }) start.ArgumentList.Add(value);
        foreach (string value in arguments) start.ArgumentList.Add(value);
        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить PowerShell.");
        var error = process.StandardError.ReadToEndAsync();
        var output = new StringBuilder();
        string line;
        while ((line = await process.StandardOutput.ReadLineAsync()) != null)
        {
            var parts = line.Split('|', 3);
            if (parts.Length == 3 && parts[0] == "KIWI-PROGRESS" && Int32.TryParse(parts[1], out int percent))
                progress?.Invoke(Math.Clamp(percent, 0, 100), parts[2]);
            else output.AppendLine(line);
        }
        await process.WaitForExitAsync();
        string message = output.ToString().Trim();
        string errors = (await error).Trim();
        if (process.ExitCode != 0) throw new IOException(String.IsNullOrEmpty(errors) ? "Операция завершилась с ошибкой." : errors);
        return message;
    }

    private void ResetDeploymentStatus()
    {
        if (InstallationStatus == null || ProcessStatus == null || DeployStatus == null) return;
        remoteClientRunning = null;
        if (ClientToggleButton != null) { ClientToggleButton.Content = "Запустить клиент"; ClientToggleButton.IsEnabled = false; ClientToggleButton.ToolTip = "Сначала проверьте состояние клиента."; }
        InstallationStatus.Text = "Не проверена";
        ProcessStatus.Text = "Неизвестно";
        InstallationIndicator.Background = ProcessIndicator.Background = Brushes.DimGray;
        DeployStatus.Text = "Нажмите «Проверить статус».";
    }

    private void ApplyDeploymentStatus(string status)
    {
        ResetDeploymentStatus();
        string[] lines = status.Trim().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (selected != null)
        {
            if (lines.FirstOrDefault() is "Установлен, остановлен" or "Не установлен") confirmedStoppedClients[selected.Name] = DateTime.UtcNow;
            else confirmedStoppedClients.Remove(selected.Name);
            RefreshIndicators();
        }
        string versionLine = lines.FirstOrDefault(line => line.StartsWith("Версия: ", StringComparison.Ordinal));
        string version = versionLine != null ? versionLine.Substring("Версия: ".Length) : "Установлен";
        switch (lines.FirstOrDefault() ?? "")
        {
            case "Запущен":
                InstallationStatus.Text = version;
                ProcessStatus.Text = "Запущен";
                InstallationIndicator.Background = ProcessIndicator.Background = Brushes.DarkGreen;
                remoteClientRunning = true;
                break;
            case "Установлен, остановлен":
                InstallationStatus.Text = version;
                ProcessStatus.Text = "Остановлен";
                InstallationIndicator.Background = Brushes.DarkGreen;
                ProcessIndicator.Background = Brushes.Firebrick;
                remoteClientRunning = false;
                break;
            case "Не установлен":
                InstallationStatus.Text = "Не установлен";
                ProcessStatus.Text = "Не запущен";
                InstallationIndicator.Background = ProcessIndicator.Background = Brushes.Firebrick;
                break;
            default:
                InstallationStatus.Text = "Ошибка проверки";
                InstallationIndicator.Background = Brushes.Firebrick;
                break;
        }
        if (ClientToggleButton != null)
        {
            ClientToggleButton.IsEnabled = remoteClientRunning.HasValue;
            ClientToggleButton.Content = remoteClientRunning == true ? "Остановить клиент" : "Запустить клиент";
            ClientToggleButton.ToolTip = remoteClientRunning.HasValue ? null : "Проверьте установку и состояние клиента.";
        }
    }

    private static string DeploymentMessage(string text)
    {
        return String.Join("\n", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith("Версия: ", StringComparison.Ordinal) &&
                line is not ("Запущен" or "Установлен, остановлен" or "Не установлен" or
                    "Статус: Запущен" or "Статус: Установлен, остановлен" or "Статус: Не установлен")));
    }

    private void DeployTarget_TextChanged(object sender, TextChangedEventArgs e)
    {
        confirmedStoppedClients.Clear();
        deploymentVersion++;
        ResetDeploymentStatus();
        ClearDeploymentProgress();
    }

    private void ClearDeploymentProgress()
    {
        if (DeployProgress == null || DeployLog == null) return;
        DeployProgress.Visibility = DeployLog.Visibility = Visibility.Collapsed;
        DeployLog.Clear();
    }

    private void ComputerTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == ComputerTabs && ComputerTabs.SelectedIndex == 1 && selected != null && !DeploymentBusy)
            _ = CheckRemoteStatus();
    }

    private async Task CheckRemoteStatus()
    {
        if (selected == null || DeploymentBusy || statusChecks.Contains(selected.Name) || String.IsNullOrWhiteSpace(DeployTarget.Text)) return;
        var target = selected;
        int version = deploymentVersion;
        string directory = DeployTarget.Text.Trim();
        statusChecks.Add(target.Name);
        ResetDeploymentStatus();
        InstallationStatus.Text = "Проверка…";
        try
        {
            string status = await RunDeployment("manage-remote.ps1", null, "-ComputerName", target.Name, "-TargetDirectory", directory, "-Action", "status");
            if (ReferenceEquals(selected, target) && version == deploymentVersion && !DeploymentBusy) { ApplyDeploymentStatus(status); DeployStatus.Text = DeploymentMessage(status); }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(selected, target) && version == deploymentVersion && !DeploymentBusy) { ApplyDeploymentStatus("Ошибка"); DeployStatus.Text = "Ошибка проверки: " + ex.Message; }
        }
        finally
        {
            statusChecks.Remove(target.Name);
            if (selected != null && (!ReferenceEquals(selected, target) || version != deploymentVersion) && ComputerTabs.SelectedIndex == 1 && !DeploymentBusy) _ = CheckRemoteStatus();
        }
    }

    private async Task Deploy(string action)
    {
        if (selected == null || DeploymentBusy) return;
        var targetComputer = selected;
        string computer = targetComputer.Name;
        if (action == "start") confirmedStoppedClients.Remove(computer);
        string target = DeployTarget.Text.Trim();
        if (String.IsNullOrWhiteSpace(target)) { DeployStatus.Text = "Укажите папку клиента."; return; }
        if (action == "uninstall" && MessageBox.Show(this, $"Удалить остановленный клиент с компьютера {computer}? Пользовательские данные сохранятся.", "Удаление клиента", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        int version = ++deploymentVersion;
        deployments.Add(computer);
        DeployButtons.IsEnabled = false;
        ResetDeploymentStatus();
        DeployProgress.Visibility = DeployLog.Visibility = Visibility.Visible;
        DeployProgress.Value = 0;
        DeployProgress.IsIndeterminate = action != "install";
        DeployLog.Clear();
        string initial = action switch { "install" => "Подготовка к установке.", "start" => "Запуск клиента на хосте.", "stop" => "Ожидание остановки клиента и FFmpeg.", "uninstall" => "Проверка и удаление клиента.", _ => "Проверка состояния клиента на хосте." };
        DeployLog.AppendText(initial + "\n");
        DeployStatus.Text = initial;
        bool IsCurrent() => ReferenceEquals(selected, targetComputer) && version == deploymentVersion;
        void Progress(int percent, string message)
        {
            if (!IsCurrent()) return;
            DeployProgress.IsIndeterminate = false;
            DeployProgress.Value = percent;
            DeployStatus.Text = message;
            DeployLog.AppendText(message + "\n");
            DeployLog.ScrollToEnd();
        }
        try
        {
            string result;
            if (action == "install")
                result = await RunDeployment("install-remote.ps1", Progress, "-ReportProgress", "-ComputerName", computer, "-TargetDirectory", target,
                    "-ClientDirectory", AppPaths.Resolve(DeployPackage.Text),
                    "-ServerHost", DeployServer.Text.Trim(), "-ServerPort", DeployPort.Text.Trim());
            else if (action == "status") result = await RunDeployment("manage-remote.ps1", null, "-ComputerName", computer, "-TargetDirectory", target, "-Action", action, "-Wake");
            else result = await RunDeployment("manage-remote.ps1", null, "-ComputerName", computer, "-TargetDirectory", target, "-Action", action);
            string status = result;
            if (action != "status")
            {
                if (IsCurrent()) { DeployProgress.IsIndeterminate = true; DeployLog.AppendText("Проверка итогового состояния клиента.\n"); }
                try { status = await RunDeployment("manage-remote.ps1", null, "-ComputerName", computer, "-TargetDirectory", target, "-Action", "status"); result += "\nСтатус: " + status; }
                catch (Exception ex) { status = "Ошибка"; result += "\nНе удалось проверить статус: " + ex.Message; }
            }
            if (ReferenceEquals(selected, targetComputer) && version == deploymentVersion)
            {
                ApplyDeploymentStatus(status);
                string message = DeploymentMessage(result);
                DeployStatus.Text = action == "status" && status.StartsWith("Запущен", StringComparison.Ordinal) ? (message.Length == 0 ? "" : message + "\n") + "Сигнал пробуждения отправлен; ожидайте обмена с сервером." : message;
                DeployProgress.IsIndeterminate = false;
                DeployProgress.Value = 100;
                if (message.Length > 0) DeployLog.AppendText(message + "\n");
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(selected, targetComputer) && version == deploymentVersion)
            {
                ApplyDeploymentStatus("Ошибка");
                DeployStatus.Text = "Ошибка: " + ex.Message;
                DeployProgress.IsIndeterminate = false;
                DeployLog.AppendText("Ошибка: " + ex.Message + "\n");
            }
        }
        finally
        {
            deployments.Remove(computer);
            DeployButtons.IsEnabled = !DeploymentBusy;
            if (selected != null && ComputerTabs.SelectedIndex == 1 && !DeploymentBusy) _ = CheckRemoteStatus();
        }
    }

    private async void DeployStatus_Click(object sender, RoutedEventArgs e) => await Deploy("status");
    private async void DeployInstall_Click(object sender, RoutedEventArgs e) => await Deploy("install");
    private async void ClientToggle_Click(object sender, RoutedEventArgs e)
    {
        if (remoteClientRunning.HasValue) await Deploy(remoteClientRunning.Value ? "stop" : "start");
    }
    private async void DeployUninstall_Click(object sender, RoutedEventArgs e) => await Deploy("uninstall");

    private void SetRecording(bool enabled)
    {
        if (selected == null || loadedDirectory == null) return;
        try
        {
            if (!String.Equals(AppPaths.Resolve(DirectoryBox.Text), loadedDirectory, StringComparison.OrdinalIgnoreCase)) throw new IOException("Папка настроек изменилась. Обновите список компьютеров.");
            if (!Settings.TryParse(selected.Wire, out var settings)) throw new IOException("Настройки компьютера повреждены. Обновите список.");
            string revision = SettingsRepository.Save(loadedDirectory, selected.Name, false, selected.Wire,
                settings.Fps.ToString("G29", CultureInfo.InvariantCulture),
                (settings.Bitrate / 1000000m).ToString("G29", CultureInfo.InvariantCulture),
                (settings.FragmentSeconds / 60m).ToString("G29", CultureInfo.InvariantCulture), enabled, settings.ScalePercent.ToString(CultureInfo.InvariantCulture));
            selected.UpdateWire(File.ReadAllText(Path.Combine(loadedDirectory, selected.Name + ".txt")).TrimEnd('\r', '\n'));
            deploymentVersion++;
            RecordingBox.IsChecked = enabled;
            pendingRecording = enabled;
            pendingRecordingUntil = DateTime.UtcNow.AddSeconds(45);
            UpdateDetails(selected);
            DeployStatus.Text = (enabled ? "Запуск" : "Остановка") + $" записи запрошены, ID настроек {revision}. Клиент обычно получит их в течение 2 секунд при доступном сервере.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { DeployStatus.Text = "Не удалось изменить запись: " + ex.Message; }
    }

    private void RecordingToggle_Click(object sender, RoutedEventArgs e)
    {
        if (selected != null && selected.IsOnline && !pendingRecording.HasValue) SetRecording(!selected.IsRecording);
    }

    private void StartAll_Click(object sender, RoutedEventArgs e) => SetRecordingAll(true);
    private void StopAll_Click(object sender, RoutedEventArgs e) => SetRecordingAll(false);
    private void SetRecordingAll(bool enabled)
    {
        try
        {
            if (loadedDirectory == null || !String.Equals(AppPaths.Resolve(DirectoryBox.Text), loadedDirectory, StringComparison.OrdinalIgnoreCase)) throw new IOException("Папка настроек изменилась. Обновите список компьютеров.");
            var errors = new List<string>();
            int changed = 0;
            foreach (var computer in (ComputerList.ItemsSource as IEnumerable<ComputerViewModel>) ?? Enumerable.Empty<ComputerViewModel>())
            {
                try
                {
                    if (!Settings.TryParse(computer.Wire, out var settings)) throw new IOException("Некорректные настройки");
                    if (settings.Recording == enabled) continue;
                    SettingsRepository.Save(loadedDirectory, computer.Name, false, computer.Wire, settings.Fps.ToString("G29", CultureInfo.InvariantCulture), (settings.Bitrate / 1000000m).ToString("G29", CultureInfo.InvariantCulture), (settings.FragmentSeconds / 60m).ToString("G29", CultureInfo.InvariantCulture), enabled, settings.ScalePercent.ToString(CultureInfo.InvariantCulture));
                    computer.UpdateWire(File.ReadAllText(Path.Combine(loadedDirectory, computer.Name + ".txt")).TrimEnd('\r', '\n'));
                    changed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { errors.Add(computer.Name + ": " + ex.Message); }
            }
            if (selected != null && Settings.TryParse(selected.Wire, out var current)) { RecordingBox.IsChecked = current.Recording; UpdateDetails(selected); }
            StatusText.Text = $"Запрос записи для всех: изменено {changed}." + (errors.Count == 0 ? " Клиенты применят настройки при связи с сервером." : " Ошибки: " + String.Join("; ", errors));
            if (StorageHost.Content is StoragePanel panel) panel.RefreshEstimate();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { StatusText.Text = "Не удалось изменить запись: " + ex.Message; }
    }

}
