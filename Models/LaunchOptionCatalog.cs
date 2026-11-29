using System.Collections.Generic;

namespace CraftGate.Models
{
    /// <summary>
    /// 内置启动项目的统一定义源：设置页 management 和启动页显示都从这里读，
    /// 保证两边 Id/名称/说明一致。以后加自定义启动项也在这里扩展。
    /// </summary>
    public static class LaunchOptionCatalog
    {
        /// <summary>启动项定义：Id / 名称 / 按钮文字 / 说明 / 是否新建世界 / 是否允许删除(内置都false)</summary>
        public class Definition
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public string ButtonText { get; set; }
            public string Description { get; set; }
            public bool IsNewWorld { get; set; }
            // Segoe 图标码（设置页方块显示用）
            public string IconCode { get; set; }
            // normal 强制勾选+置灰；内置项垃圾桶都置灰(不可删)
            public bool ForceChecked { get; set; }
            // 自定义项=true(垃圾桶红色可删)，内置项=false
            public bool CanDelete { get; set; }
        }

        public static readonly List<Definition> All = new List<Definition>
        {
            new Definition { Id = "normal",  Name = "正常启动",    ButtonText = "启动游戏",       Description = "正常加载全部 Mod 与配置启动", IconCode = "\uE768", ForceChecked = true },
            new Definition { Id = "fast",    Name = "极速启动",    ButtonText = "极速启动 (1-3s)", Description = "跳过部分加载步骤，快速进入游戏（1-3秒）", IconCode = "\uE9A1" },
            new Definition { Id = "safe",    Name = "安全启动",    ButtonText = "安全启动 (无Mod)",Description = "不加载任何 Mod，纯净原版启动",          IconCode = "\uE7B8" },
            new Definition { Id = "backup",  Name = "备份启动",    ButtonText = "备份并启动",     Description = "启动前先备份当前游戏数据",              IconCode = "\uE7C3" },
            new Definition { Id = "create",  Name = "创建生存启动", ButtonText = "新建生存游戏",   Description = "创建并启动一个新的生存世界",            IconCode = "\uE809", IsNewWorld = true },
        };

        /// <summary>内置 + 用户自定义启动项（自定义项 CanDelete=true）。</summary>
        public static List<Definition> GetAllWithCustom()
        {
            var list = new List<Definition>(All);
            var customs = CraftGate.Services.ConfigManager.Settings.CustomLaunchOptions;
            if (customs != null)
            {
                foreach (var c in customs)
                {
                    list.Add(new Definition
                    {
                        Id = c.Id,
                        Name = c.Name,
                        // 统一按钮文字：世界模板和内置"创建生存启动"用同一说法
                        ButtonText = c.Mode == "world" ? "新建生存游戏" : "启动游戏",
                        Description = c.Mode == "world" ? "按自定义世界模板创建并启动" : "按自定义命令启动",
                        IconCode = "\uE9A1",
                        IsNewWorld = c.Mode == "world",
                        CanDelete = true
                    });
                }
            }
            return list;
        }

        public static Definition Get(string id)
        {
            foreach (var d in GetAllWithCustom()) if (d.Id == id) return d;
            return null;
        }

        /// <summary>某个启动项是否应在启动页显示（没记录默认显示，normal 永远显示）。</summary>
        public static bool IsVisible(string id)
        {
            if (id == "normal") return true; // 正常启动强制显示
            var states = CraftGate.Services.ConfigManager.Settings.LaunchOptionStates;
            if (states != null && states.TryGetValue(id, out bool v)) return v;
            return true; // 没记录→默认显示
        }
    }
}
