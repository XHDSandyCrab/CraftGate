using System.Windows;
using System.Windows.Controls;

namespace CraftGate.Controls
{
    /// <summary>
    /// 【2026-12-17】下划线输入框 —— 重造输入框，统一 UI。
    /// 外观：无边框无封闭框，只有底部一条横线；未聚焦灰色，聚焦时绿色从中间向两侧扩张。
    /// 用法：
    ///   &lt;ctrl:CraftTextBox Text="{Binding EditName, UpdateSourceTrigger=PropertyChanged}"
    ///                       Placeholder="请输入名称" Width="240" Height="38"/&gt;
    /// 参数：
    ///   Placeholder —— 占位提示文字（文本为空时灰色显示，输入后消失）
    ///   Width —— 长度（继承 TextBox）
    ///   Text / MaxLength / IsReadOnly 等绑定照旧。
    /// </summary>
    public class CraftTextBox : TextBox
    {
        static CraftTextBox()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(CraftTextBox),
                new FrameworkPropertyMetadata(typeof(CraftTextBox)));
        }

        public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
            nameof(Placeholder), typeof(string), typeof(CraftTextBox), new PropertyMetadata(""));
        /// <summary>占位提示文字（无输入时显示）</summary>
        public string Placeholder
        {
            get => (string)GetValue(PlaceholderProperty);
            set => SetValue(PlaceholderProperty, value);
        }
    }
}
