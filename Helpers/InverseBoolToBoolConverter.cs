using System;
using System.Globalization;
using System.Windows.Data;

namespace CraftGate.Helpers
{
    /// <summary>布尔取反：true→false, false→true。用于 CraftButton.Selected 的反向绑定（如"离线"选项卡）。</summary>
    public class InverseBoolToBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => !(value is bool b && b);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => !(value is bool b && b);
    }
}
