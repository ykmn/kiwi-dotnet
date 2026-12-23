using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Kiwi.Server.UI;

internal sealed class HourlySizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (!SettingsRepository.TryParseBitrate(value as string, out decimal rate)) return "";
        decimal megabytes = rate * 450m;
        return megabytes < 1000m
            ? $"Ориентир до {megabytes.ToString("0.##", culture)} МБ за час"
            : $"Ориентир до {(megabytes / 1000m).ToString("0.##", culture)} ГБ за час";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => DependencyProperty.UnsetValue;
}
