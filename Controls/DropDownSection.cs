using System.Windows;
using System.Windows.Controls;

namespace CraftGate.Controls
{
    /// <summary>
    /// 【2026-12-17】通用下拉菜单分区 —— 照搬"模组下载-版本选择"的下拉，参数可传。
    /// 用法：
    ///   &lt;ctrl:DropDownSection HeaderText="1.21.1" GreenNote="Fabric" GrayNote="12 个版本"
    ///                           ItemsSource="{Binding Versions}" ItemTemplate="{StaticResource VerItem}"
    ///                           IsExpanded="{Binding IsExpanded, Mode=TwoWay}"/&gt;
    /// 参数：
    ///   HeaderText —— 组头白色大字（必填）
    ///   GreenNote  —— 组头右侧绿色备注（选填，如当前选中值/loader 名）
    ///   GrayNote   —— 组头下方灰色备注（选填，如版本数量）
    ///   ItemsSource / ItemTemplate —— 展开后的子项列表与模板（子项自动往下排）
    ///   ContentMaxHeight —— 展开区最大高度（默认 320）
    /// 外观：圆角8半透明组头、平滑展开、箭头翻转(下→上且变绿)、子项 Stagger 动画。
    /// </summary>
    public class DropDownSection : Expander
    {
        static DropDownSection()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(DropDownSection),
                new FrameworkPropertyMetadata(typeof(DropDownSection)));
        }

        public static readonly DependencyProperty HeaderTextProperty = DependencyProperty.Register(
            nameof(HeaderText), typeof(string), typeof(DropDownSection), new PropertyMetadata(""));
        public string HeaderText
        {
            get => (string)GetValue(HeaderTextProperty);
            set => SetValue(HeaderTextProperty, value);
        }

        public static readonly DependencyProperty GreenNoteProperty = DependencyProperty.Register(
            nameof(GreenNote), typeof(string), typeof(DropDownSection), new PropertyMetadata(""));
        public string GreenNote
        {
            get => (string)GetValue(GreenNoteProperty);
            set => SetValue(GreenNoteProperty, value);
        }

        public static readonly DependencyProperty GrayNoteProperty = DependencyProperty.Register(
            nameof(GrayNote), typeof(string), typeof(DropDownSection), new PropertyMetadata(""));
        public string GrayNote
        {
            get => (string)GetValue(GrayNoteProperty);
            set => SetValue(GrayNoteProperty, value);
        }

        public static readonly DependencyProperty ContentMaxHeightProperty = DependencyProperty.Register(
            nameof(ContentMaxHeight), typeof(double), typeof(DropDownSection), new PropertyMetadata(320.0));
        public double ContentMaxHeight
        {
            get => (double)GetValue(ContentMaxHeightProperty);
            set => SetValue(ContentMaxHeightProperty, value);
        }

        public static readonly DependencyProperty EnableScrollProperty = DependencyProperty.Register(
            nameof(EnableScroll), typeof(bool), typeof(DropDownSection), new PropertyMetadata(false));
        /// <summary>是否限制展开区高度并显示滚动条。默认 false=一铺到底（跟原来的版本列表一样，无内层滚动条）。true 才限高滚动。</summary>
        public bool EnableScroll
        {
            get => (bool)GetValue(EnableScrollProperty);
            set => SetValue(EnableScrollProperty, value);
        }

        public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
            nameof(ItemsSource), typeof(System.Collections.IEnumerable), typeof(DropDownSection), new PropertyMetadata(null));
        public System.Collections.IEnumerable ItemsSource
        {
            get => (System.Collections.IEnumerable)GetValue(ItemsSourceProperty);
            set => SetValue(ItemsSourceProperty, value);
        }

        public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
            nameof(ItemTemplate), typeof(DataTemplate), typeof(DropDownSection), new PropertyMetadata(null));
        public DataTemplate ItemTemplate
        {
            get => (DataTemplate)GetValue(ItemTemplateProperty);
            set => SetValue(ItemTemplateProperty, value);
        }

        public static readonly DependencyProperty ShowItemCheckBoxProperty = DependencyProperty.Register(
            nameof(ShowItemCheckBox), typeof(bool), typeof(DropDownSection), new PropertyMetadata(true));
        /// <summary>子项右侧勾选框是否显示（子项模板可绑此属性控制 Visibility）</summary>
        public bool ShowItemCheckBox
        {
            get => (bool)GetValue(ShowItemCheckBoxProperty);
            set => SetValue(ShowItemCheckBoxProperty, value);
        }
    }
}
