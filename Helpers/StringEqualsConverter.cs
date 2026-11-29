using System;
using System.Globalization;
using System.Windows.Data;

namespace CraftGate.Helpers
{
    /// <summary>绑定值 == ConverterParameter 时返回 true（用于二选一 RadioButton）。</summary>
    public class StringEqualsConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b && b) return parameter?.ToString();
            return Binding.DoNothing;
        }
    }
}
