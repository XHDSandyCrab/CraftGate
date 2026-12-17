using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using CraftGate.Models;

namespace CraftGate.Helpers
{
    /// <summary>
    /// CheckCardState → 勾选框 IsEnabled。
    /// Optional=true, RequiredLocked=false(锁定不可点), Disabled=false。
    /// </summary>
    public class CardStateToCheckEnabledConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is CheckCardState s && s == CheckCardState.Optional;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// CheckCardState → 置灰透明度。Disabled=0.4，其余=1。
    /// </summary>
    public class CardStateToOpacityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is CheckCardState s && s == CheckCardState.Disabled ? 0.4 : 1.0;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// CheckCardState + ShowCheckBox → 勾选框是否显示。
    /// 多值：[0]State, [1]ShowCheckBox。Disabled/Optional/RequiredLocked 且 ShowCheckBox=true 显示。
    /// 隐藏场景：原版(Minecraft)默认下载传 ShowCheckBox=false。
    /// </summary>
    public class CardStateToCheckVisibilityConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            bool show = values.Length > 1 && values[1] is bool sb && sb;
            // 禁用项仍显示勾选框(灰色未勾)，让用户知道它被禁用；只是不可点
            return show ? Visibility.Visible : Visibility.Collapsed;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => new object[] { Binding.DoNothing, Binding.DoNothing };
    }

    /// <summary>字符串非空 → Visible，空 → Collapsed。用于副标题/编辑笔按需显示。</summary>
    public class NonEmptyStringToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => string.IsNullOrEmpty(value?.ToString()) ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>ICommand 非空 → Visible，空 → Collapsed。用于编辑笔按需显示。</summary>
    public class CommandToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value != null ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
