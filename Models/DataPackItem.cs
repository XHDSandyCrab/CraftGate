using System;
using System.ComponentModel;

namespace CraftGate.Models
{
    /// <summary>数据包选择项（原版创建世界“选择数据包”页用）</summary>
    public class DataPackItem : INotifyPropertyChanged
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string IconKey { get; set; } = "数据包";
        public string Path { get; set; } = "";
        // 图标来源：数据包自带的 pack.png（从zip提取或目录里）的本地路径；为空则用素材默认图标
        public string IconPath { get; set; } = "";

        private bool _isChecked;
        /// <summary>是否被选中（更多页数据包卡片勾选框）</summary>
        public bool IsChecked
        {
            get => _isChecked;
            set { if (_isChecked != value) { _isChecked = value; OnPropertyChanged(nameof(IsChecked)); } }
        }

        public override string ToString() => Name;

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
