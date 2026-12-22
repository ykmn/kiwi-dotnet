using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Kiwi.Server.UI;

public partial class MainWindow : Window
{
    private sealed class Computer(string name, string wire)
    {
        public string Name { get; } = name;
        public string Wire { get; } = wire;
    }

    private Computer selected;
    private bool creating;
    private string loadedDirectory;

    public MainWindow()
    {
        InitializeComponent();
        var args = Environment.GetCommandLineArgs();
        DirectoryBox.Text = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "settings");
        RefreshList();
    }

    private void RefreshList(string select = null)
    {
        try
        {
            string directory = Path.GetFullPath(DirectoryBox.Text.Trim());
            var computers = new List<Computer>();
            if (Directory.Exists(directory))
                foreach (string path in Directory.EnumerateFiles(directory, "*.txt").OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    string name = Path.GetFileNameWithoutExtension(path);
                    string wire = new FileInfo(path).Length <= 202 ? File.ReadAllText(path).TrimEnd('\r', '\n') : null;
                    computers.Add(new Computer(name, wire));
                }
            loadedDirectory = directory;
            ComputerList.ItemsSource = computers;
            ComputerList.SelectedItem = computers.FirstOrDefault(c => String.Equals(c.Name, select, StringComparison.OrdinalIgnoreCase));
            if (ComputerList.SelectedItem == null) ClearEditor();
            StatusText.Text = computers.Count == 0 ? "Нет настроенных компьютеров. Добавьте компьютер по его имени Windows." :
                $"Компьютеров: {computers.Count}. Состояние подключения пока недоступно.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            loadedDirectory = null;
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
        EditorTitle.Text = "Выберите компьютер";
        NameBox.Text = FpsBox.Text = BitrateBox.Text = SecondsBox.Text = "";
        RecordingBox.IsChecked = false;
    }

    private void ComputerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ComputerList.SelectedItem is not Computer computer) { ClearEditor(); return; }
        selected = computer;
        creating = false;
        Editor.IsEnabled = true;
        EditorTitle.Text = computer.Name;
        NameBox.Text = computer.Name;
        NameBox.IsReadOnly = true;
        if (Settings.TryParse(computer.Wire, out var settings))
        {
            FpsBox.Text = settings.Fps.ToString("G29", CultureInfo.InvariantCulture);
            BitrateBox.Text = settings.Bitrate.ToString(CultureInfo.InvariantCulture);
            SecondsBox.Text = settings.FragmentSeconds.ToString(CultureInfo.InvariantCulture);
            RecordingBox.IsChecked = settings.Recording;
            StatusText.Text = $"Версия настроек: {settings.Generation}. Состояние подключения пока недоступно.";
        }
        else
        {
            FpsBox.Text = BitrateBox.Text = SecondsBox.Text = "";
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
        BitrateBox.Text = "2000000";
        SecondsBox.Text = "600";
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
            if (name.Length is < 1 or > 63 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
                throw new IOException("Имя должно содержать от 1 до 63 латинских букв, цифр, дефисов или подчёркиваний.");
            string path = Path.Combine(loadedDirectory, name + ".txt");
            long generation = 1;
            if (creating)
            {
                if (File.Exists(path)) throw new IOException("Компьютер с таким именем уже существует.");
            }
            else
            {
                if (selected == null || !File.Exists(path)) throw new IOException("Файл настроек больше не существует. Обновите список.");
                string current = File.ReadAllText(path).TrimEnd('\r', '\n');
                if (current != selected.Wire) throw new IOException("Настройки изменились извне. Обновите список перед сохранением.");
                if (!Settings.TryParse(current, out var old) || old.Generation == Int64.MaxValue) throw new IOException("Невозможно увеличить версию настроек.");
                generation = old.Generation + 1;
            }
            string wire = $"KIWI/1 SETTINGS {generation} {FpsBox.Text.Trim().Replace(',', '.')} {BitrateBox.Text.Trim()} {SecondsBox.Text.Trim()} {(RecordingBox.IsChecked == true ? 1 : 0)}";
            if (!Settings.TryParse(wire, out var parsed))
                throw new IOException("Проверьте значения: FPS 0,2–20; битрейт 1–1 000 000 000; длительность от 1 до 86 400 секунд должна делить сутки без остатка.");
            Directory.CreateDirectory(loadedDirectory);
            string temp = Path.Combine(loadedDirectory, "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] data = Encoding.ASCII.GetBytes(parsed.Wire + "\n");
                    file.Write(data);
                    file.Flush(true);
                }
                File.Move(temp, path, !creating);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            RefreshList(name);
            StatusText.Text = $"Настройки для {name} сохранены. Версия {generation}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            StatusText.Text = "Не удалось сохранить: " + ex.Message;
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshList();

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Выберите папку настроек сервера", Multiselect = false };
        if (dialog.ShowDialog(this) == true) { DirectoryBox.Text = dialog.FolderName; RefreshList(); }
    }
}
