using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace CraftGate.Helpers
{
    /// <summary>图标名（如"云母"）→ Application.Resources["Icon云母"] DrawingImage。
    /// 用于数据绑定的图标（材质选项等），XAML里不能直接把动态字符串当StaticResource key。</summary>
    public class IconKeyConverter : IValueConverter
    {
        /// <summary>为 true 时取选中版 IconXxxOn。</summary>
        public bool Selected { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            string key = value as string;
            if (string.IsNullOrEmpty(key)) return null;
            string full = "Icon" + key + (Selected ? "On" : "");
            return Application.Current?.Resources.Contains(full) == true
                ? Application.Current.Resources[full]
                : null;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
