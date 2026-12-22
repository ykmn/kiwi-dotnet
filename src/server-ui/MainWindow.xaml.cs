using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Kiwi.Server.UI;

public partial class MainWindow : Window
{
    private ComputerViewModel selected;
    private bool creating;
    private string loadedDirectory;
    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    public MainWindow()
    {
        InitializeComponent();
        var args = Environment.GetCommandLineArgs();
        DirectoryBox.Text = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "settings");
        RefreshList();
        statusTimer.Tick += (_, _) => RefreshIndicators();
        statusTimer.Start();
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
                StorageHost.Content = new StoragePanel(directory);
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
    }

    private void ClearEditor()
    {
        selected = null;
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
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (loadedDirectory == null) { StatusText.Text = "Сначала выберите доступную папку настроек."; return; }
        ComputerList.SelectedItem = null;
        selected = null;
        creating = true;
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

}
