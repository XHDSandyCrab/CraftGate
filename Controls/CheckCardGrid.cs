using System.Windows;
using System.Windows.Controls;

namespace CraftGate.Controls
{
    /// <summary>
    /// 【2026-12-17】勾选卡片网格 —— 传一个列表生成一整片卡片，自动换行往下排。
    /// 用法：
    ///   &lt;ctrl:CheckCardGrid ItemsSource="{Binding Loaders}" CardWidth="160" CardHeight="160"/&gt;
    /// ItemsSource 里每项为 CheckCardItem（图片 IconPath / 文字 Name / 副标题 Subtitle / 状态 State / 可选 EditCommand）。
    /// 卡片样式以"创建实例-模组加载器"页为标准：圆角12、悬浮绿描边、左上勾选框、居中图标+文字。
    /// 三态：
    ///   RequiredLocked —— 必选锁定（始终勾选、不可点）
    ///   Optional       —— 可选
    ///   Disabled       —— 置灰不可勾
    /// </summary>
    public class CheckCardGrid : ItemsControl
    {
        public CheckCardGrid()
        {
            // 【关键修复】不通过 DefaultStyleKey + Generic.xaml 默认样式来设 ItemsPanel——
            // 自定义控件一旦关联主题样式，就必须提供完整 ControlTemplate(含 ItemsPresenter)，
            // 否则 ItemsControl 不渲染任何内容(卡片全空)。
            // 直接在构造函数里设 WrapPanel，复用 ItemsControl 自带的完整模板，零副作用。
            var factory = new FrameworkElementFactory(typeof(WrapPanel));
            factory.SetValue(WrapPanel.OrientationProperty, Orientation.Horizontal);
            ItemsPanel = new ItemsPanelTemplate(factory);
        }

        public static readonly DependencyProperty CardWidthProperty = DependencyProperty.Register(
            nameof(CardWidth), typeof(double), typeof(CheckCardGrid), new PropertyMetadata(160.0));
        /// <summary>单张卡片宽度</summary>
        public double CardWidth
        {
            get => (double)GetValue(CardWidthProperty);
            set => SetValue(CardWidthProperty, value);
        }

        public static readonly DependencyProperty CardHeightProperty = DependencyProperty.Register(
            nameof(CardHeight), typeof(double), typeof(CheckCardGrid), new PropertyMetadata(160.0));
        /// <summary>单张卡片高度</summary>
        public double CardHeight
        {
            get => (double)GetValue(CardHeightProperty);
            set => SetValue(CardHeightProperty, value);
        }

        public static readonly DependencyProperty IsMultiSelectProperty = DependencyProperty.Register(
            nameof(IsMultiSelect), typeof(bool), typeof(CheckCardGrid), new PropertyMetadata(true));
        /// <summary>
        /// 是否多选。默认 true（加载器卡片，可勾多个）。
        /// false = 单选：选中态由 SelectedValue 与每项 Value 比较决定，点一项互斥选中并回写。
        /// </summary>
        public bool IsMultiSelect
        {
            get => (bool)GetValue(IsMultiSelectProperty);
            set => SetValue(IsMultiSelectProperty, value);
        }

        public static readonly DependencyProperty SelectedValueProperty = DependencyProperty.Register(
            nameof(SelectedValue), typeof(string), typeof(CheckCardGrid), new PropertyMetadata(""));
        /// <summary>单选组当前选中的值（绑到 VM 属性，如 NewWorldGameMode）。</summary>
        public string SelectedValue
        {
            get => (string)GetValue(SelectedValueProperty);
            set => SetValue(SelectedValueProperty, value);
        }
    }
}
