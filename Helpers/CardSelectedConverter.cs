using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace CraftGate.Helpers
{
    /// <summary>
    /// 单选卡片选中判断：MultiBinding [0]item.Value, [1]grid.SelectedValue
    /// 相等 → true/Visible（用于勾选框和高亮边框）。
    /// </summary>
    public class CardSelectedConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            bool equal = values.Length >= 2 && string.Equals(values[0]?.ToString(), values[1]?.ToString(), StringComparison.Ordinal);
            if (targetType == typeof(Visibility)) return equal ? Visibility.Visible : Visibility.Collapsed;
            return equal;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => new object[] { Binding.DoNothing, Binding.DoNothing };
    }
}
