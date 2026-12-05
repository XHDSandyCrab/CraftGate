using System;

namespace CraftGate.Models
{
    /// <summary>数据包选择项（原版创建世界“选择数据包”页用）</summary>
    public class DataPackItem
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string IconKey { get; set; } = "数据包";
        public string Path { get; set; } = "";

        public override string ToString() => Name;
    }
}
