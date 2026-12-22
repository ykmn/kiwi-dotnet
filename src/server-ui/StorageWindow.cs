using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Kiwi.Server.UI;

internal sealed class StorageWindow : Window
{
    private readonly string settingsDirectory;
    private readonly TextBox path = new();
    private readonly TextBox days = new() { Text = "30", Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock result = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button clean = new() { Content = "Очистить сейчас", Margin = new Thickness(8, 0, 0, 0) };

    public StorageWindow(string settingsDirectory)
    {
        this.settingsDirectory = settingsDirectory;
        Title = "Хранилище записей"; Width = 600; Height = 410; MinWidth = 500; MinHeight = 350;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = panel;
        panel.Children.Add(new TextBlock { Text = "Папка записей сервера", FontWeight = FontWeights.SemiBold });
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 12) };
        var browse = new Button { Content = "Обзор…", Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse); row.Children.Add(path); panel.Children.Add(row);
        browse.Click += (_, _) => { var dialog = new OpenFolderDialog { Title = "Выберите папку записей сервера" }; if (dialog.ShowDialog(this) == true) path.Text = dialog.FolderName; };
        panel.Children.Add(new TextBlock { Text = "Срок хранения, дней (включая сегодня)" });
        panel.Children.Add(days);
        panel.Children.Add(new TextBlock { Text = "Очистка запускается вручную; автоматическое расписание ещё не настроено.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12) });
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var estimate = new Button { Content = "Оценить" }; actions.Children.Add(estimate); actions.Children.Add(clean); panel.Children.Add(actions);
        panel.Children.Add(result);
        estimate.Click += (_, _) => Estimate();
        clean.Click += async (_, _) => await Clean();
    }

    private int Days()
    {
        if (!int.TryParse(days.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < 1 || value > 36500)
            throw new ArgumentException("Укажите срок от 1 до 36500 дней.");
        return value;
    }

    private string StoragePath()
    {
        if (String.IsNullOrWhiteSpace(path.Text)) throw new ArgumentException("Выберите папку записей, указанную при запуске сервера.");
        string full = Path.GetFullPath(path.Text.Trim());
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException("Папка записей не найдена.");
        return full;
    }

    private void Estimate()
    {
        try
        {
            int retention = Days();
            string storage = StoragePath();
            decimal bytes = 0, fragments = 0;
            int count = 0;
            foreach (var entry in SettingsRepository.Load(settingsDirectory))
            {
                if (!Settings.TryParse(entry.Wire, out var s)) continue;
                count++;
                bytes += (decimal)s.Bitrate * 86400 * retention / 8;
                fragments += (decimal)(86400 / s.FragmentSeconds) * retention;
            }
            var drive = new DriveInfo(Path.GetPathRoot(storage));
            result.Text = $"Компьютеров: {count}. Оценка при непрерывной записи: {bytes / 1073741824m:N1} ГиБ, {fragments:N0} фрагментов.\nСвободно на диске: {drive.AvailableFreeSpace / 1073741824m:N1} ГиБ. Накладные расходы и резерв не учтены.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { result.Text = "Не удалось оценить хранилище: " + ex.Message; }
    }

    private async Task Clean()
    {
        try
        {
            int retention = Days();
            string storage = StoragePath();
            if (MessageBox.Show(this, $"Удалить старые записи из папки «{storage}», сохранив последние {retention} дней?", "Очистка записей", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            clean.IsEnabled = false;
            result.Text = "Очистка выполняется…";
            await Task.Run(() => StorageCleanup.Run(storage, retention));
            result.Text = "Очистка завершена. Активные и нераспознанные каталоги сохраняются.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { result.Text = "Не удалось очистить хранилище: " + ex.Message; }
        finally { clean.IsEnabled = true; }
    }
}
