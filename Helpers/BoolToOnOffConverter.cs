using System;
using System.Globalization;
using System.Windows.Data;

namespace CraftGate.Helpers
{
    /// <summary>布尔值转"开"/"关"（原版创建世界界面用）</summary>
    public class BoolToOnOffConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b && b ? "开" : "关";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
