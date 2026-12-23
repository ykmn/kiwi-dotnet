using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace Kiwi.Server.UI;

internal sealed class TabColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        Color source = value is SolidColorBrush brush ? brush.Color : System.Windows.SystemColors.WindowColor;
        static byte Brighter(byte component) => (byte)Math.Min(255, Math.Round(component * 1.2, MidpointRounding.AwayFromZero));
        static byte Darker(byte c) => (byte)Math.Round(c * 0.8, MidpointRounding.AwayFromZero);
        bool light = 0.2126 * source.R + 0.7152 * source.G + 0.0722 * source.B >= 128;
        Color color = parameter as string == "contrast" ? source : light ? Color.FromRgb(Darker(source.R), Darker(source.G), Darker(source.B)) : Color.FromRgb(Brighter(source.R), Brighter(source.G), Brighter(source.B));
        if (parameter == null) return new SolidColorBrush(color);
        static double Linear(byte component)
        {
            double channel = component / 255.0;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }
        double luminance = 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        return luminance > 0.179 ? Brushes.Black : Brushes.White;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
}
