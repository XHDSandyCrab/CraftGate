using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using CraftGate.Core.Game;
using CraftGate.Models;

namespace CraftGate.Services
{
    /// <summary>
    /// 按可选间隔更新游戏配置文件。
    /// 间隔档位：off / startup / daily / weekly / monthly / custom(自定义天数)。
    /// 每次执行：①重新注入皮肤资源包配置(options.txt) ②若配置了URL则从网络同步配置文件。
    /// </summary>
    public static class ConfigUpdateService
    {
        private static readonly HttpClient _client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        /// <summary>判断当前是否该执行更新（启动游戏时调用）</summary>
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

        /// <summary>执行配置更新：返回日志文本</summary>
        public static async Task<string> RunAsync(string gameDir, string version, Action<string> log)
        {
            var lines = new System.Collections.Generic.List<string>();
            Action<string> both = msg => { lines.Add(msg); log?.Invoke(msg); };

            both("[配置更新] 开始更新游戏配置文件...");

            // ① 重新注入皮肤资源包配置（options.txt 的 resourcePacks）
            try
            {
                var acc = AccountService.CurrentAccount;
                bool hasSkin = acc != null && !string.IsNullOrEmpty(acc.SkinPath) && File.Exists(acc.SkinPath);
                // 有皮肤且该版本用资源包方案(纯原版1.19.3+)时重新Ensure；
                // 否则至少确保选项存在（幂等，已禁用时不会误启用）
                bool hasLoader = version.Contains("fabric") || version.Contains("forge") || version.Contains("neoforge");
                if (hasSkin && !hasLoader && SkinResourcePackService.UseResourcePack(version))
                {
                    SkinResourcePackService.EnsurePack(gameDir, version, acc.SkinPath, acc.CapePath, both);
                    both("[配置更新] 皮肤资源包配置已重新注入");
                }
                else
                {
                    both("[配置更新] 皮肤配置由换肤引擎管理，跳过资源包注入");
                }
            }
            catch (Exception ex) { both("[配置更新] 皮肤配置更新失败: " + ex.Message); }

            // ② 从网络同步配置文件（配置了URL才做）
            string url = ConfigManager.Settings.ConfigUpdateUrl;
            if (!string.IsNullOrWhiteSpace(url))
            {
                try
                {
                    both("[配置更新] 从网络同步配置文件: " + url);
                    string content = await _client.GetStringAsync(url).ConfigureAwait(false);
                    // URL 最后一段作文件名，写到 config/ 下
                    string fileName = Path.GetFileName(new Uri(url).LocalPath);
                    if (string.IsNullOrEmpty(fileName)) fileName = "remote-config.json";
                    string configDir = Path.Combine(gameDir, "config");
                    Directory.CreateDirectory(configDir);
                    string target = Path.Combine(configDir, fileName);
                    File.WriteAllText(target, content);
                    both("[配置更新] 已同步到 config/" + fileName);
                }
                catch (Exception ex) { both("[配置更新] 网络同步失败: " + ex.Message); }
            }

            // 记录本次时间
            ConfigManager.Settings.ConfigUpdateLastRun = DateTime.Now.ToString("o");
            ConfigManager.Save();
            both("[配置更新] 完成");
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
