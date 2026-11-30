using System;
using System.IO;
using System.Linq;

namespace CraftGate.Services
{
    /// <summary>
    /// 按可选间隔清理/刷新本地缓存：游戏版本列表、加载器分析、模组/光影等Modrinth缓存。
    /// 间隔档位：off / startup / daily / weekly / monthly / custom(自定义天数)。
    /// </summary>
    public static class ConfigUpdateService
    {
        /// <summary>判断当前是否该执行（启动游戏时调用）</summary>
        public static bool ShouldRunNow()
        {
            var s = ConfigManager.Settings;
            string mode = string.IsNullOrEmpty(s.ConfigUpdateInterval) ? "off" : s.ConfigUpdateInterval;
            if (mode == "off") return false;
            if (mode == "startup") return true;

            if (string.IsNullOrEmpty(s.ConfigUpdateLastRun)) return true;
            if (!DateTime.TryParse(s.ConfigUpdateLastRun, out DateTime last)) return true;

            TimeSpan interval;
            switch (mode)
            {
                case "daily": interval = TimeSpan.FromDays(1); break;
                case "weekly": interval = TimeSpan.FromDays(7); break;
                case "monthly": interval = TimeSpan.FromDays(30); break;
                case "custom":
                    int days = s.ConfigUpdateCustomDays > 0 ? s.ConfigUpdateCustomDays : 7;
                    interval = TimeSpan.FromDays(days);
                    break;
                default: return false;
            }
            return DateTime.Now - last >= interval;
        }

        /// <summary>清理本地缓存，返回日志文本</summary>
        public static string ClearCaches(Action<string> log)
        {
            var lines = new System.Collections.Generic.List<string>();
            Action<string> both = msg => { lines.Add(msg); log?.Invoke(msg); };
            both("[缓存更新] 开始清理本地缓存...");

            string cacheDir = PathManager.CacheDir;
            // 要清的缓存子目录：版本列表 + Modrinth搜索/API(加载器分析、模组光影) + HttpCache
            string[] targets =
            {
                Path.Combine(cacheDir, "version_manifest.json"),  // 游戏版本列表
                Path.Combine(cacheDir, "ModrinthSearch"),          // 模组/光影/资源搜索缓存
                Path.Combine(cacheDir, "ModrinthApi"),             // 项目详情/版本分析缓存
                Path.Combine(cacheDir, "HttpCache"),               // HTTP响应缓存
            };

            int cleared = 0;
            try
            {
                foreach (string target in targets)
                {
                    if (File.Exists(target))
                    {
                        File.Delete(target);
                        cleared++;
                        both("[缓存更新] 已删除 " + Path.GetFileName(target));
                    }
                    else if (Directory.Exists(target))
                    {
                        int n = Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length;
                        Directory.Delete(target, true);
                        cleared++;
                        both($"[缓存更新] 已清空 {Path.GetFileName(target)}（{n} 个文件）");
                    }
                }
            }
            catch (Exception ex) { both("[缓存更新] 清理部分失败: " + ex.Message); }

            ConfigManager.Settings.ConfigUpdateLastRun = DateTime.Now.ToString("o");
            ConfigManager.Save();
            both(cleared > 0 ? $"[缓存更新] 完成，清理了 {cleared} 项" : "[缓存更新] 无需清理（缓存为空）");
            return string.Join("\n", lines);
        }

        /// <summary>间隔档位的可读描述</summary>
        public static string DescribeInterval()
        {
            var s = ConfigManager.Settings;
            switch (s.ConfigUpdateInterval)
            {
                case "off": return "已关闭";
                case "startup": return "每次启动游戏";
                case "daily": return "每天";
                case "weekly": return "每周";
                case "monthly": return "每月";
                case "custom": return $"每 {s.ConfigUpdateCustomDays} 天";
                default: return "已关闭";
            }
        }
    }
}
