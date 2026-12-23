using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;

namespace Kiwi.Server.UI;

internal sealed class StoragePanel : UserControl
{
    private readonly string settingsDirectory;
    public string SettingsDirectory => settingsDirectory;
    private readonly TextBox path = new();
    private readonly TextBox days = new() { Text = "30", Width = 112, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock estimateSummary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock result = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button clean = new() { Content = "Очистить сейчас", Margin = new Thickness(8, 0, 0, 0) };
    private readonly CheckBox automatic = new() { Content = "Автоматическая очистка на сервере", Margin = new Thickness(0, 8, 0, 0) };

    public StoragePanel(string settingsDirectory, TextBox storagePathSource, FrameworkElement serverFields)
    {
        this.settingsDirectory = settingsDirectory;
        SetBinding(ForegroundProperty, new Binding(nameof(Window.Foreground)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Window), 1) });
        path.SetBinding(TextBox.TextProperty, new Binding(nameof(TextBox.Text)) { Source = storagePathSource, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        path.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = serverFields });
        var panel = new StackPanel { Margin = new Thickness(24) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        panel.Children.Add(new TextBlock { Text = "Хранилище", FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 16) });
        panel.Children.Add(new TextBlock { Text = "Папка записей сервера:", FontWeight = FontWeights.SemiBold });
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 12) };
        var browse = new Button { Content = "Обзор…", Margin = new Thickness(8, 0, 0, 0) };
        browse.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = serverFields });
        DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse); row.Children.Add(path); panel.Children.Add(row);
        browse.Click += (_, _) => { var dialog = new OpenFolderDialog { Title = "Выберите папку записей сервера" }; if (dialog.ShowDialog(Window.GetWindow(this)) == true) { path.Text = dialog.FolderName; SaveStoragePath(); } };
        path.LostKeyboardFocus += (_, _) =>
        {
            if (String.IsNullOrWhiteSpace(path.Text)) return;
            SaveStoragePath();
        };
        panel.Children.Add(new TextBlock { Text = "Эта папка используется сервером для записи, оценки и очистки. Чтобы изменить её, остановите сервер. Сервер, запущенный вне интерфейса, использует путь, указанный при его запуске.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) });
        panel.Children.Add(new TextBlock { Text = "Срок хранения, дней (включая сегодня):" });
        panel.Children.Add(days);
        panel.Children.Add(automatic);
        panel.Children.Add(estimateSummary);
        days.TextChanged += (_, _) => RefreshEstimate();
        Loaded += (_, _) => RefreshEstimate();
        IsVisibleChanged += (_, _) => { if (IsVisible) RefreshEstimate(); };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var estimate = new Button { Content = "Оценить" }; actions.Children.Add(estimate); actions.Children.Add(clean);
        var save = new Button { Content = "Сохранить расписание", Margin = new Thickness(8, 0, 0, 0) }; actions.Children.Add(save); panel.Children.Add(actions);
        panel.Children.Add(result);
        estimate.Click += (_, _) => Estimate();
        clean.Click += async (_, _) => await Clean();
        save.Click += (_, _) => SavePolicy();
        try
        {
            int configured = RetentionPolicy.Read(settingsDirectory);
            automatic.IsChecked = configured > 0;
            if (configured > 0) days.Text = configured.ToString(CultureInfo.InvariantCulture);
            string status = Path.Combine(settingsDirectory, ".cleanup-status");
            if (File.Exists(status) && new FileInfo(status).Length <= 2048) result.Text = "Последняя автоматическая очистка: " + File.ReadAllText(status).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { result.Text = "Не удалось прочитать расписание: " + ex.Message; }
    }

    private void SaveStoragePath()
    {
        try
        {
            string storage = StoragePath();
            ServerController.SaveStoragePath(settingsDirectory, storage);
            result.Text = "Папка хранилища сохранена: " + storage;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { result.Text = "Не удалось сохранить папку хранилища: " + ex.Message; }
    }

    private void SavePolicy()
    {
        try
        {
            int value = automatic.IsChecked == true ? Days() : 0;
            if (value > 0 && MessageBox.Show(Window.GetWindow(this), $"Включить автоматическое удаление записей старше {value} дней в папке записей запущенного сервера? Первая очистка может начаться сразу.", "Автоматическая очистка", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            RetentionPolicy.Save(settingsDirectory, value);
            result.Text = value == 0 ? "Автоматическая очистка выключена." : "Расписание сохранено. Работающий обновлённый сервер применит его в течение 15 секунд.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { result.Text = "Не удалось сохранить расписание: " + ex.Message; }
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
        string full = AppPaths.Resolve(path.Text);
        Directory.CreateDirectory(full);
        string probe = Path.Combine(full, ".kiwi-access-" + Guid.NewGuid().ToString("N") + ".tmp");
        using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        return full;
    }

    public void RefreshEstimate()
    {
        try
        {
            int retention = Days();
            decimal bitrate = 0;
            int count = 0, invalid = 0;
            foreach (var entry in SettingsRepository.Load(settingsDirectory))
            {
                if (!Settings.TryParse(entry.Wire, out var settings)) { invalid++; continue; }
                count++;
                bitrate += settings.Bitrate;
            }
            decimal perDay = bitrate * 86400 / 8 / 1073741824m;
            estimateSummary.Text = $"Оценка по ограничениям битрейта: \nКомпьютеров: {count}. Сумма ограничений: {bitrate / 1000000m:N2} Мбит/с. \nПри непрерывной записи ориентир — до {perDay:N1} ГиБ/сутки, за {retention} дн. — до {perDay * retention:N1} ГиБ. Фактический объём зависит от содержимого и накладных расходов." + (invalid > 0 ? $" Не учтены некорректные настройки: {invalid}." : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { estimateSummary.Text = "Не удалось рассчитать потребность: " + ex.Message; }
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
            result.Text = $"Сейчас: \nКомпьютеров: {count}. \nПри непрерывной записи ориентир по ограничениям битрейта — до {bytes / 1073741824m:N1} ГиБ, около {fragments:N0} файлов. Фактический объём зависит от содержимого и накладных расходов.\n\nСейчас свободно на диске: {drive.AvailableFreeSpace / 1073741824m:N1} ГиБ.";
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
            if (MessageBox.Show(Window.GetWindow(this), $"Удалить старые записи из папки «{storage}», сохранив последние {retention} дней?", "Очистка записей", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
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
