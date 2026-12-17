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
        static CheckCardGrid()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(CheckCardGrid),
                new FrameworkPropertyMetadata(typeof(CheckCardGrid)));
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

        public static readonly DependencyProperty UseDefaultTemplateProperty = DependencyProperty.Register(
            nameof(UseDefaultTemplate), typeof(bool), typeof(CheckCardGrid), new PropertyMetadata(true));
        /// <summary>
        /// 是否使用内置的 CheckCardItem 卡片模板。默认 true。
        /// 设为 false 并自行指定 ItemTemplate 时，本控件只提供 WrapPanel 自动换行布局，
        /// 可无缝替换现有 ItemsControl（业务数据模型不用改）。
        /// </summary>
        public bool UseDefaultTemplate
        {
            get => (bool)GetValue(UseDefaultTemplateProperty);
            set => SetValue(UseDefaultTemplateProperty, value);
        }
    }
}
