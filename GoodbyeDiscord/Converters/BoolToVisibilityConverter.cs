using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace GoodbyeDiscord.Converters
{
    public class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            bool boolValue = value is bool b && b;
            bool invert = string.Equals(parameter?.ToString(), "Inverse", StringComparison.OrdinalIgnoreCase);

            if (invert)
                boolValue = !boolValue;

            return boolValue ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return value is Visibility v && v == Visibility.Visible;
        }
    }
}
