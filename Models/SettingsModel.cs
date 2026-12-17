using System.Collections.Generic;

namespace CraftGate.Models
{
    /// <summary>
    /// 用户自定义启动项。Mode=command(直接填启动命令) 或 world(世界模板：群系/模式等)。
    /// 二选一：填了命令就用命令，否则用世界模板参数。
    /// </summary>
    public class CustomLaunchOption
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Mode { get; set; } = "command"; // command / world
        public string Command { get; set; } = "";      // 完整启动命令（可勾选基础模板生成）
        // ===== 世界模板参数（相当于创建游戏界面）=====
        public string WorldSeed { get; set; } = "";
        public string GameMode { get; set; } = "survival"; // survival/creative/adventure/spectator
        public string Difficulty { get; set; } = "normal"; // peaceful/easy/normal/hard
        public string Biome { get; set; } = "";             // 群系（minecraft:plains 等，空=默认）
        // 世界类型：noise(默认) / flat(超平坦) / large_biomes(巨型生物群系) / single(单一生物群系) / debug(调试模式)
        public string WorldType { get; set; } = "noise";
        public bool BonusChest { get; set; } = false;       // 奖励箱
        public bool Hardcore { get; set; } = false;
        public bool GenerateStructures { get; set; } = true;
        // 原版创建世界新增选项
        public bool AllowCommands { get; set; } = false;   // 允许命令
        public bool Experimental { get; set; } = false;    // 实验性内容
        public string DataPacks { get; set; } = "";        // 选中的数据包名（逗号分隔）
    }

    public class SettingsModel
    {
        public bool UseMirror { get; set; } = true;
        public int DownloadThreads { get; set; } = 8;
        public int MaxMemoryMB { get; set; } = 4096;
        public bool EnableVersionIsolation { get; set; } = true;
        // 关闭版本隔离时用户选中的版本（关闭后作为数据归属版本）
        public string IsolationExitVersion { get; set; } = "";
        public string JavaPath { get; set; } = "";
        public bool IsDarkMode { get; set; } = true;

        // 2026-12-17：主题色（green/blue/purple/red/cyan），配合 IsDarkMode 控制全程序配色
        public string AccentColor { get; set; } = "green";

        // 2026-12-05：图标强调色。关闭=图标白色/选中绿色；开启=图标主题绿/选中深绿
        public bool UseAccentColor { get; set; } = false;

        // 窗口背景材质：None / Mica / Acrylic / MicaAlt / Image
        public string BackgroundMaterial { get; set; } = "None";
        // 自定义图片背景的文件路径（仅 BackgroundMaterial=Image 时使用）
        public string BackgroundImagePath { get; set; } = "";

        // 游戏启动进度条旁显示的 GIF 动画路径（留空则不显示，后续填入自制 GIF）
        public string LaunchGifPath { get; set; } = "";

        // 微软正版登录的 Client ID。内置公共 ID 作为默认，用户可在设置里覆盖为自己的。
        // （此 ID 为社区常用公共客户端；若微软调整白名单导致失效，请在设置里换成自己申请并过 mce 白名单的 ID）
        public string MicrosoftClientId { get; set; } = "00000000402b5328";

        // ===== 更新相关 =====
        // GitHub 仓库 owner/repo（如 "owner/repo"），用于检查更新。留空则用内置默认。
        public string UpdateRepo { get; set; } = "";
        // 是否启动时自动检查更新（旧字段，保留兼容；新逻辑看 UpdateMode）
        public bool AutoUpdate { get; set; } = true;
        // 暂停更新：只暂停"自动检查"，不阻止手动点"检查更新"（旧字段，保留兼容）
        public bool PauseUpdate { get; set; } = false;
        // 更新模式：Auto=有新版本自动更新 / NotifyOnly=有新版本仅通知 /
        // ForceOnly=仅在要求强制更新时更新 / Paused=暂停更新
        public string UpdateMode { get; set; } = "Auto";

        // ===== 启动项管理 =====
        // 每个启动项是否在启动页显示（Id → 是否勾选显示）。没记录的项默认显示。
        public Dictionary<string, bool> LaunchOptionStates { get; set; } = new Dictionary<string, bool>();
        // 默认启动项 Id（启动游戏默认用哪个模式），空则用 "normal"
        // 同时用于记住上次关闭时选的启动项
        public string DefaultLaunchOptionId { get; set; } = "normal";
        // 上次关闭时选中的游戏版本（下次启动自动恢复）
        public string LastSelectedVersion { get; set; } = "";
        // 用户自定义启动项（设置页"新增启动项"创建，持久化）
        public List<CustomLaunchOption> CustomLaunchOptions { get; set; } = new List<CustomLaunchOption>();

        // ===== 游戏配置文件间隔更新 =====
        // 间隔档位：off=关闭 / startup=每次启动 / daily=每天 / weekly=每周 / monthly=每月 / custom=自定义天数
        public string ConfigUpdateInterval { get; set; } = "off";
        // 自定义间隔天数（ConfigUpdateInterval=custom 时生效）
        public int ConfigUpdateCustomDays { get; set; } = 7;
        // 从网络同步配置文件：源URL（可选，留空则只更新本地皮肤资源包配置）
        public string ConfigUpdateUrl { get; set; } = "";
        // 上次执行更新的时间（ISO字符串，空=从未）
        public string ConfigUpdateLastRun { get; set; } = "";
    }
}