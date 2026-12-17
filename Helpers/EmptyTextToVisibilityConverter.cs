using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace CraftGate.Helpers
{
    /// <summary>空字符串 → Visible（显示占位提示），非空 → Collapsed。用于 CraftTextBox 的 Placeholder。</summary>
    public class EmptyTextToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => string.IsNullOrEmpty(value?.ToString()) ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
