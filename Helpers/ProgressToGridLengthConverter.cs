using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace CraftGate.Helpers
{
    /// <summary>
    /// 把 0-100 的百分比转成星号宽度 GridLength(progress, Star)，用于进度条 Grid 列宽。
    /// 【2026-12-06】替代 ScaleTransform 方案：缩放会把圆角一起压扁(进度低时圆角变直角、涨上去才慢慢变圆)，
    /// 用列宽控制填充宽度则圆角始终固定，不会变形。
    /// </summary>
    public class ProgressToGridLengthConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double p = 0;
            if (value is double d) p = d;
            else if (value is int i) p = i;
            else double.TryParse(value?.ToString(), out p);
            p = Math.Max(0, Math.Min(100, p));
            // 剩余比例给第二列(100-p)，这样两列加起来正好 100*
            return new GridLength(p, GridUnitType.Star);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>剩余进度 100-p 转星号宽度，配合 ProgressToGridLengthConverter 用</summary>
    public class ProgressRemainGridLengthConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double p = 0;
            if (value is double d) p = d;
            else if (value is int i) p = i;
            else double.TryParse(value?.ToString(), out p);
            p = Math.Max(0, Math.Min(100, p));
            return new GridLength(100 - p, GridUnitType.Star);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
