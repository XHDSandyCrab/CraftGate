using System;
using System.Globalization;
using System.Windows.Data;

namespace CraftGate.Helpers
{
    /// <summary>
    /// CraftButton 显示文字：
    /// MultiBinding [0]Text, [1]DisabledText, [2]IsEnabled
    /// 禁用且 DisabledText 非空 → 显示 DisabledText，否则显示 Text。
    /// </summary>
    public class CraftButtonTextConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            string text = values.Length > 0 ? values[0]?.ToString() : "";
            string disabled = values.Length > 1 ? values[1]?.ToString() : "";
            bool isEnabled = !(values.Length > 2 && values[2] is bool en && !en);
            return (!isEnabled && !string.IsNullOrEmpty(disabled)) ? disabled : text;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => new object[] { Binding.DoNothing, Binding.DoNothing, Binding.DoNothing };
    }
}
