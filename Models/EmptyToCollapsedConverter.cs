using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PinToDesk.Models
{
    /// <summary>空字符串 / null → Collapsed，非空 → Visible。用于可选信息行的显隐。</summary>
    public class EmptyToCollapsedConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return DependencyProperty.UnsetValue;
        }
    }
}
