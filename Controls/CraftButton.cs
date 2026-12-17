using System.Windows;
using System.Windows.Controls;

namespace CraftGate.Controls
{
    /// <summary>
    /// 【2026-12-17】统一按钮控件 —— 像"函数"一样调用，参数即外观。
    /// 用法（XAML）：
    ///   &lt;local:CraftButton Text="确认并下载" Icon="&#xE896;" Tone="Primary" Width="120" Height="36" Command="{Binding Xxx}"/&gt;
    ///   &lt;local:CraftButton Text="取消" Icon="&#xE711;" Tone="Secondary" Width="120" Height="36" Command="{Binding Xxx}"/&gt;
    /// 参数：
    ///   Text —— 按钮文字
    ///   Icon —— Segoe Fluent Icons 字形（如 &#xE896; 下载），留空则不显示图标
    ///   Tone —— Primary(主题绿底/深绿字) 或 Secondary(半透明灰底/白字)，默认 Primary
    ///   Width/Height —— 尺寸，继承 Button，默认 120x36（见 Generic.xaml）
    /// 外观标准以"资源下载确认弹窗"的按钮为准：圆角8、悬浮时文字模糊+图标居中淡入、按下透明度0.8。
    /// </summary>
    public class CraftButton : Button
    {
        static CraftButton()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(CraftButton),
                new System.Windows.FrameworkPropertyMetadata(typeof(CraftButton)));
        }

        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(CraftButton), new PropertyMetadata(""));
        /// <summary>按钮文字</summary>
        public string Text
        {
            get => (string)GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }

        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
            nameof(Icon), typeof(string), typeof(CraftButton), new PropertyMetadata(""));
        /// <summary>Segoe Fluent Icons 字形，如 "\uE896"。留空不显示图标</summary>
        public string Icon
        {
            get => (string)GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }

        public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
            nameof(Tone), typeof(CraftButtonTone), typeof(CraftButton), new PropertyMetadata(CraftButtonTone.Primary));
        /// <summary>配色：主题色 / 灰色</summary>
        public CraftButtonTone Tone
        {
            get => (CraftButtonTone)GetValue(ToneProperty);
            set => SetValue(ToneProperty, value);
        }

        public static readonly DependencyProperty IconFontSizeProperty = DependencyProperty.Register(
            nameof(IconFontSize), typeof(double), typeof(CraftButton), new PropertyMetadata(16.0));
        /// <summary>悬浮时中央图标字号</summary>
        public double IconFontSize
        {
            get => (double)GetValue(IconFontSizeProperty);
            set => SetValue(IconFontSizeProperty, value);
        }

        public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(
            nameof(Selected), typeof(bool), typeof(CraftButton), new PropertyMetadata(false));
        /// <summary>选中态（用于选项卡按钮，选中时保持主题绿底高亮）</summary>
        public bool Selected
        {
            get => (bool)GetValue(SelectedProperty);
            set => SetValue(SelectedProperty, value);
        }

        public static readonly DependencyProperty DisabledTextProperty = DependencyProperty.Register(
            nameof(DisabledText), typeof(string), typeof(CraftButton), new PropertyMetadata(""));
        /// <summary>禁用时显示的文字（如"创建中..."），留空则沿用 Text</summary>
        public string DisabledText
        {
            get => (string)GetValue(DisabledTextProperty);
            set => SetValue(DisabledTextProperty, value);
        }
    }

    /// <summary>CraftButton 配色</summary>
    public enum CraftButtonTone
    {
        /// <summary>主题绿底 + 深绿字（主操作）</summary>
        Primary,
        /// <summary>半透明灰底 + 白字（次要操作）</summary>
        Secondary
    }
}
