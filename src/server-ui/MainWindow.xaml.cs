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
    private bool deploymentBusy;
    private bool remoteStatusChecking;
    private bool serverBusy;
    private int serverDisplayedId;
    private string serverLoadedDirectory;
    private int deploymentVersion;
    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public MainWindow()
    {
        InitializeComponent();
        Title = "Kiwi Server " + (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "—");
        DeployServer.Text = Environment.MachineName;
        DeployPackage.Text = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "client"));
        var args = Environment.GetCommandLineArgs();
        string localSettings = Path.Combine(AppContext.BaseDirectory, "settings");
        string portableServer = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "server"));
        ServerExecutable.Text = Path.Combine(portableServer, "Kiwi.Server.exe");
        ServerRecordings.Text = Path.Combine(portableServer, "recordings");
        string defaultSettings = !Directory.Exists(localSettings) && File.Exists(Path.Combine(portableServer, "Kiwi.Server.exe"))
            ? Path.Combine(portableServer, "settings") : localSettings;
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
            computer.SetStatus(status.Connected, status.Recording);
        }
        if (selected != null) UpdateDetails(selected);
    }

    private void UpdateDetails(ComputerViewModel computer)
    {
        string requested = Settings.TryParse(computer.Wire, out var settings) ? (settings.Recording ? "вкл." : "выкл.") + $" (версия {settings.Generation})" : "неизвестно";
        DetailsText.Text = "Настройки сервера: " + requested + "\n" + SettingsRepository.ReadDetails(loadedDirectory, computer.Name, DateTime.UtcNow);
        LiveStatus.Text = computer.ConnectionText + " · " + computer.RecordingText;
    }

    private void RefreshList(string select = null)
    {
        try
        {
            string directory = Path.GetFullPath(DirectoryBox.Text.Trim());
            var computers = new List<ComputerViewModel>();
            foreach (var entry in SettingsRepository.Load(directory))
                computers.Add(new ComputerViewModel(entry.Name, entry.Wire));
            loadedDirectory = directory;
            if (StorageHost.Content is not StoragePanel storage || !String.Equals(storage.SettingsDirectory, directory, StringComparison.OrdinalIgnoreCase))
                StorageHost.Content = new StoragePanel(directory, ServerRecordings, ServerFields);
            ComputerList.ItemsSource = computers;
            RefreshIndicators();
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
        if (LiveStatus != null) LiveStatus.Text = "Выберите компьютер";
        creating = false;
        Editor.IsEnabled = false;
        CloneButton.IsEnabled = false;
        DeleteButton.IsEnabled = false;
        EditorTitle.Text = "Выберите компьютер";
        DetailsText.Text = "Выберите компьютер";
        NameBox.Text = FpsBox.Text = BitrateBox.Text = MinutesBox.Text = "";
        RecordingBox.IsChecked = false;
    }

    private void ComputerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ComputerList.SelectedItem is not ComputerViewModel computer) { ClearEditor(); return; }
        selected = computer;
        deploymentVersion++;
        ResetDeploymentStatus();
        ClearDeploymentProgress();
        DeploymentPanel.IsEnabled = true;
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
            CloneButton.IsEnabled = true;
            RecordingBox.IsChecked = settings.Recording;
            StatusText.Text = $"Версия настроек: {settings.Generation}.";
        }
        else
        {
            FpsBox.Text = BitrateBox.Text = MinutesBox.Text = "";
            CloneButton.IsEnabled = false;
            RecordingBox.IsChecked = false;
            StatusText.Text = "Файл настроек повреждён или имеет неизвестный формат. Исправление через интерфейс отключено.";
            Editor.IsEnabled = false;
        }
        if (ComputerTabs.SelectedIndex == 1 && !deploymentBusy) _ = CheckRemoteStatus();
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
        FpsBox.Text = "1";
        BitrateBox.Text = "2";
        MinutesBox.Text = "10";
        RecordingBox.IsChecked = false;
        NameBox.Focus();
        StatusText.Text = "Укажите точное имя компьютера Windows.";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (loadedDirectory == null || !String.Equals(Path.GetFullPath(DirectoryBox.Text.Trim()), loadedDirectory, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Папка изменилась. Нажмите «Обновить».");
            string name = NameBox.Text.Trim();
            long generation = SettingsRepository.Save(loadedDirectory, name, creating, selected?.Wire,
                FpsBox.Text, BitrateBox.Text, MinutesBox.Text, RecordingBox.IsChecked == true);
            RefreshList(name);
            StatusText.Text = $"Настройки для {name} сохранены. Версия {generation}.";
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
        RecordingBox.IsChecked = settings.Recording;
        Save_Click(sender, e);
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
            if (!String.Equals(Path.GetFullPath(DirectoryBox.Text.Trim()), loadedDirectory, StringComparison.OrdinalIgnoreCase)) throw new IOException("Папка изменилась. Обновите список.");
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

    private void RefreshServerStatus()
    {
        if (serverBusy || ServerStatus == null || String.IsNullOrWhiteSpace(DirectoryBox.Text)) return;
        try
        {
            string directory = Path.GetFullPath(DirectoryBox.Text.Trim());
            if (!String.Equals(serverLoadedDirectory, directory, StringComparison.OrdinalIgnoreCase))
            {
                var saved = ServerController.SavedConfiguration(directory);
                if (saved.HasValue)
                {
                    ServerExecutable.Text = saved.Value.Executable;
                    ServerAddress.Text = saved.Value.Address;
                    ServerPort.Text = saved.Value.Port.ToString(CultureInfo.InvariantCulture);
                    ServerRecordings.Text = saved.Value.Recordings;
                }
                if (!ServerController.Details(directory).HasValue)
                    ServerRecordings.Text = ServerController.LoadStoragePath(directory) ?? ServerRecordings.Text;
                serverLoadedDirectory = directory;
                serverDisplayedId = 0;
            }
            var details = ServerController.Details(DirectoryBox.Text.Trim());
            bool running = details.HasValue;
            if (running && serverDisplayedId != details.Value.Id)
            {
                var server = details.Value;
                ServerExecutable.Text = server.Executable;
                ServerAddress.Text = server.Address;
                ServerPort.Text = server.Port.ToString(CultureInfo.InvariantCulture);
                ServerRecordings.Text = server.Recordings;
                serverDisplayedId = server.Id;
            }
            if (!running) serverDisplayedId = 0;
            bool occupied = !running && Int32.TryParse(ServerPort.Text, out int port) && port > 0 && port <= 65535 && ServerController.PortInUse(port);
            bool listening = running && ServerController.PortInUse(details.Value.Port);
            ServerStatus.Text = running ? listening ? $"Сервер запущен · PID {details.Value.Id}" : "Процесс работает, порт не прослушивается; возможно, сервер завершает передачи" : occupied ? "Порт занят; процесс не управляется из этого интерфейса" : "Сервер остановлен";
            ServerIndicator.Fill = listening ? Brushes.ForestGreen : running || occupied ? Brushes.DarkOrange : SystemColors.GrayTextBrush;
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
            if (loadedDirectory == null || !String.Equals(Path.GetFullPath(DirectoryBox.Text.Trim()), loadedDirectory, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Папка настроек изменилась. Обновите список компьютеров перед запуском.");
            await ServerController.Start(ServerExecutable.Text.Trim(), ServerAddress.Text.Trim(), ServerPort.Text.Trim(), loadedDirectory, ServerRecordings.Text.Trim());
            DeployPort.Text = ServerPort.Text.Trim();
            ServerMessage.Text = "Сервер запущен. Для подключения клиентов проверьте доступность порта с их компьютеров.";
        }
        catch (Exception ex) { ServerMessage.Text = "Не удалось запустить сервер: " + ex.Message; }
        finally { serverBusy = false; RefreshServerStatus(); }
    }

    private async void ServerStop_Click(object sender, RoutedEventArgs e)
    {
        if (serverBusy) return;
        serverBusy = true;
        ServerStartButton.IsEnabled = ServerStopButton.IsEnabled = false;
        ServerStatus.Text = "Остановка сервера…";
        ServerMessage.Text = "Ожидаем завершения активных подключений и передачи записей.";
        try { await ServerController.Stop(DirectoryBox.Text.Trim()); ServerMessage.Text = "Сервер остановлен."; }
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
        InstallationStatus.Text = "Установка: не проверена";
        ProcessStatus.Text = "Клиент: состояние неизвестно";
        InstallationIndicator.Fill = ProcessIndicator.Fill = SystemColors.GrayTextBrush;
        DeployStatus.Text = "Нажмите «Проверить статус».";
    }

    private void ApplyDeploymentStatus(string status)
    {
        ResetDeploymentStatus();
        switch (status.Trim())
        {
            case "Запущен":
                InstallationStatus.Text = "Установка: клиент установлен";
                ProcessStatus.Text = "Клиент: запущен";
                InstallationIndicator.Fill = ProcessIndicator.Fill = Brushes.ForestGreen;
                break;
            case "Установлен, остановлен":
                InstallationStatus.Text = "Установка: клиент установлен";
                ProcessStatus.Text = "Клиент: остановлен";
                InstallationIndicator.Fill = Brushes.ForestGreen;
                break;
            case "Не установлен":
                InstallationStatus.Text = "Установка: клиент не установлен";
                ProcessStatus.Text = "Клиент: не запущен";
                break;
            default:
                InstallationStatus.Text = "Установка: ошибка проверки";
                InstallationIndicator.Fill = Brushes.Firebrick;
                break;
        }
    }

    private void DeployTarget_TextChanged(object sender, TextChangedEventArgs e)
    {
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
        if (e.Source == ComputerTabs && ComputerTabs.SelectedIndex == 1 && selected != null && !deploymentBusy)
            _ = CheckRemoteStatus();
    }

    private async Task CheckRemoteStatus()
    {
        if (selected == null || deploymentBusy || remoteStatusChecking || String.IsNullOrWhiteSpace(DeployTarget.Text)) return;
        var target = selected;
        int version = deploymentVersion;
        string directory = DeployTarget.Text.Trim();
        remoteStatusChecking = true;
        InstallationStatus.Text = "Установка: проверка через WinRM…";
        try
        {
            string status = await RunDeployment("manage-remote.ps1", null, "-ComputerName", target.Name, "-TargetDirectory", directory, "-Action", "status");
            if (ReferenceEquals(selected, target) && version == deploymentVersion && !deploymentBusy) { ApplyDeploymentStatus(status); DeployStatus.Text = status; }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(selected, target) && version == deploymentVersion && !deploymentBusy) { ApplyDeploymentStatus("Ошибка"); DeployStatus.Text = "Ошибка проверки: " + ex.Message; }
        }
        finally
        {
            remoteStatusChecking = false;
            if (selected != null && !ReferenceEquals(selected, target) && ComputerTabs.SelectedIndex == 1 && !deploymentBusy) _ = CheckRemoteStatus();
        }
    }

    private async Task Deploy(string action)
    {
        if (selected == null || deploymentBusy) return;
        var targetComputer = selected;
        string computer = targetComputer.Name;
        string target = DeployTarget.Text.Trim();
        if (String.IsNullOrWhiteSpace(target)) { DeployStatus.Text = "Укажите папку клиента."; return; }
        if (action == "uninstall" && MessageBox.Show(this, $"Удалить остановленный клиент с компьютера {computer}? Пользовательские данные сохранятся.", "Удаление клиента", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        int version = ++deploymentVersion;
        deploymentBusy = true;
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
                    "-ClientDirectory", DeployPackage.Text.Trim(),
                    "-ServerHost", DeployServer.Text.Trim(), "-ServerPort", DeployPort.Text.Trim());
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
                DeployStatus.Text = result;
                DeployProgress.IsIndeterminate = false;
                DeployProgress.Value = 100;
                DeployLog.AppendText(result + "\n");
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
            deploymentBusy = false;
            DeployButtons.IsEnabled = true;
            if (selected != null && !ReferenceEquals(selected, targetComputer) && ComputerTabs.SelectedIndex == 1) _ = CheckRemoteStatus();
        }
    }

    private async void DeployStatus_Click(object sender, RoutedEventArgs e) => await Deploy("status");
    private async void DeployInstall_Click(object sender, RoutedEventArgs e) => await Deploy("install");
    private async void DeployStart_Click(object sender, RoutedEventArgs e) => await Deploy("start");
    private async void DeployStop_Click(object sender, RoutedEventArgs e) => await Deploy("stop");
    private async void DeployUninstall_Click(object sender, RoutedEventArgs e) => await Deploy("uninstall");

    private void SetRecording(bool enabled)
    {
        if (selected == null || loadedDirectory == null) return;
        try
        {
            if (!String.Equals(Path.GetFullPath(DirectoryBox.Text.Trim()), loadedDirectory, StringComparison.OrdinalIgnoreCase)) throw new IOException("Папка настроек изменилась. Обновите список компьютеров.");
            if (!Settings.TryParse(selected.Wire, out var settings)) throw new IOException("Настройки компьютера повреждены. Обновите список.");
            long generation = SettingsRepository.Save(loadedDirectory, selected.Name, false, selected.Wire,
                settings.Fps.ToString("G29", CultureInfo.InvariantCulture),
                (settings.Bitrate / 1000000m).ToString("G29", CultureInfo.InvariantCulture),
                (settings.FragmentSeconds / 60m).ToString("G29", CultureInfo.InvariantCulture), enabled);
            selected.UpdateWire(File.ReadAllText(Path.Combine(loadedDirectory, selected.Name + ".txt")).TrimEnd('\r', '\n'));
            deploymentVersion++;
            RecordingBox.IsChecked = enabled;
            UpdateDetails(selected);
            DeployStatus.Text = (enabled ? "Запуск" : "Остановка") + $" записи запрошены, версия настроек {generation}. Клиент обычно получит её в течение 2 секунд при доступном сервере.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { DeployStatus.Text = "Не удалось изменить запись: " + ex.Message; }
    }

    private void RecordingStart_Click(object sender, RoutedEventArgs e) => SetRecording(true);
    private void RecordingStop_Click(object sender, RoutedEventArgs e) => SetRecording(false);

}
