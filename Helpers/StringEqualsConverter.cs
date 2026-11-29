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
            bool equal = string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);
            // 绑定到 Visibility 属性时返回枚举（否则bool转Visibility绑定会静默失败导致元素不隐藏）
            if (targetType == typeof(System.Windows.Visibility))
                return equal ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            return equal;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b && b) return parameter?.ToString();
            return Binding.DoNothing;
        }
    }
}
