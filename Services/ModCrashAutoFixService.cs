using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CraftGate.Services
{
    /// <summary>
    /// 游戏崩溃自动分析修复：
    /// 1) 读 crash-reports 最新报告 + logs/latest.log
    /// 2) 识别两类问题：mixin崩溃(移除问题mod) / 不兼容或缺失依赖(从Modrinth下载正确版本替换/新增)
    /// 3) 返回修复动作列表供UI展示，执行后重启游戏
    /// </summary>
    public static class ModCrashAutoFixService
    {
        private static readonly HttpClient _http = new HttpClient();
        private const string UserAgent = "CraftGate/1.0 (contact@craftgate.com)";

        public class FixAction
        {
            public string Kind { get; set; }      // remove / install / replace
            public string ModId { get; set; }     // modrinth项目id或mod id
            public string ModName { get; set; }   // 显示名
            public string Reason { get; set; }    // 原因说明
            public string TargetVersion { get; set; } // 目标版本(显示用)
            public string FilePath { get; set; }  // 本地jar路径
            public string DownloadUrl { get; set; }
            public string DownloadFileName { get; set; }
        }

        public class AnalyzeResult
        {
            public bool HasProblem { get; set; }
            public string Summary { get; set; }
            public List<FixAction> Actions { get; set; } = new List<FixAction>();
        }

        /// <summary>分析游戏目录里最新的崩溃</summary>
        public static async Task<AnalyzeResult> AnalyzeAsync(string gameDir, string mcVersion, string loader)
        {
            var result = new AnalyzeResult();
            try
            {
                string crashText = ReadLatestCrash(gameDir);
                string logText = ReadLatestLog(gameDir);
                string all = (crashText ?? "") + "\n" + (logText ?? "");
                if (string.IsNullOrWhiteSpace(all)) return result;

                string modsDir = Path.Combine(gameDir, "mods");
                // 建 mod id → jar 路径映射（读 fabric.mod.json / mods.toml 太重，先用文件名模糊匹配）
                var jars = Directory.Exists(modsDir) ? Directory.GetFiles(modsDir, "*.jar") : new string[0];

                // ===== 模式1：mixin 注入失败 → 移除问题 mod =====
                // "from mod customskinloader failed injection check"
                foreach (Match m in Regex.Matches(all, @"from\s+mod\s+([a-z0-9_\-]+)\s+failed\s+injection", RegexOptions.IgnoreCase))
                {
                    string id = m.Groups[1].Value.ToLowerInvariant();
                    var jar = FindJarById(jars, id);
                    if (jar == null) continue;
                    if (result.Actions.Any(a => a.ModId == id && a.Kind == "remove")) continue;
                    result.Actions.Add(new FixAction
                    {
                        Kind = "remove", ModId = id, ModName = id,
                        Reason = "Mixin 注入失败导致崩溃，该模组与当前游戏版本不兼容",
                        FilePath = jar
                    });
                }

                // ===== 模式2：不兼容版本 =====
                // 英文: "Mod 'X' (id) requires 'minecraft' of version >=1.21.11 but version 1.21.4 is installed"
                // 中文: "模组 'X' (id) 需要 'minecraft' 的 1.21.11 以上版本，但已经安装了的版本 1.21.4 不对"
                foreach (Match m in Regex.Matches(all, @"(?:Mod|模组)\s*'([^']+)'\s*\(([a-z0-9_\-]+)\)\s*\d[^']*(?:requires|需要)\s*'([^']+)'[^']*(?:version|版本)[^\d]*([\d\.]+)", RegexOptions.IgnoreCase))
                {
                    string name = m.Groups[1].Value, id = m.Groups[2].Value.ToLowerInvariant();
                    string required = m.Groups[4].Value;
                    var jar = FindJarById(jars, id);
                    if (jar == null) continue;
                    if (result.Actions.Any(a => a.ModId == id && a.Kind == "replace")) continue;
                    var fix = new FixAction
                    {
                        Kind = "replace", ModId = id, ModName = name,
                        Reason = $"版本不兼容：需要 {required} 以上版本",
                        TargetVersion = required, FilePath = jar
                    };
                    await FillDownloadAsync(fix, id, mcVersion, loader);
                    result.Actions.Add(fix);
                }

                // ===== 模式3：缺失依赖 =====
                // 英文: "Mod 'X' (id) requires 'glitchcore' of version >=1.0 but it is not installed"
                // 中文: "模组 'X' (id) 需要 glitchcore 的 1.0 及以上版本，但没有安装它"
                foreach (Match m in Regex.Matches(all, @"(?:Mod|模组)\s*'[^']+'\s*\([a-z0-9_\-]+\)[^'\(]*?(?:requires|需要)\s*'?([a-z0-9_\-]+)'?\s*的?\s*(?:version\s*)?([\d\.]+)?\s*(?:及以上版本|以上版本|or above|and above)?[，,]?\s*(?:但|but)?[^。\n]*?(?:没有安装|not installed|is missing)", RegexOptions.IgnoreCase))
                {
                    string depId = m.Groups[1].Value.ToLowerInvariant();
                    string depVer = m.Groups[2].Success ? m.Groups[2].Value : "";
                    if (result.Actions.Any(a => a.ModId == depId && a.Kind == "install")) continue;
                    var fix = new FixAction
                    {
                        Kind = "install", ModId = depId, ModName = depId,
                        Reason = $"缺失依赖：需要 {depId} {depVer}",
                        TargetVersion = depVer
                    };
                    await FillDownloadAsync(fix, depId, mcVersion, loader);
                    if (!string.IsNullOrEmpty(fix.DownloadUrl)) result.Actions.Add(fix);
                }

                result.HasProblem = result.Actions.Count > 0;
                result.Summary = result.HasProblem
                    ? $"检测到 {result.Actions.Count} 个可自动修复的问题"
                    : "未检测到可自动修复的问题";
            }
            catch (Exception ex)
            {
                result.Summary = "分析崩溃失败: " + ex.Message;
            }
            return result;
        }

        /// <summary>从 Modrinth 找匹配 mcVersion+loader 的发布版，填入下载信息</summary>
        private static async Task FillDownloadAsync(FixAction fix, string projectId, string mcVersion, string loader)
        {
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get,
                    $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(projectId)}/version");
                req.Headers.Add("User-Agent", UserAgent);
                var resp = await _http.SendAsync(req).ConfigureAwait(false);
                var arr = JArray.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                foreach (var v in arr)
                {
                    if (v["version_type"]?.ToString() != "release") continue;
                    var gv = v["game_versions"]?.ToObject<List<string>>();
                    var ld = v["loaders"]?.ToObject<List<string>>();
                    if (gv == null || ld == null) continue;
                    if (!gv.Contains(mcVersion)) continue;
                    string loaderKey = loader?.ToLowerInvariant() ?? "fabric";
                    if (!ld.Any(x => x.Equals(loaderKey, StringComparison.OrdinalIgnoreCase))) continue;
                    var file = (v["files"] as JArray)?.FirstOrDefault(f => f["primary"]?.ToObject<bool>() == true)
                               ?? (v["files"] as JArray)?.FirstOrDefault();
                    if (file == null) continue;
                    fix.DownloadUrl = file["url"]?.ToString();
                    fix.DownloadFileName = file["filename"]?.ToString();
                    fix.TargetVersion = v["version_number"]?.ToString() ?? fix.TargetVersion;
                    break;
                }
            }
            catch { }
        }

        /// <summary>执行修复动作</summary>
        public static async Task<string> ApplyAsync(List<FixAction> actions, string modsDir, Action<string> log)
        {
            var done = new List<string>();
            try
            {
                Directory.CreateDirectory(modsDir);
                foreach (var a in actions)
                {
                    if (a.Kind == "remove")
                    {
                        if (!string.IsNullOrEmpty(a.FilePath) && File.Exists(a.FilePath))
                        {
                            File.Delete(a.FilePath);
                            done.Add($"移除 {a.ModName}");
                            log?.Invoke($"[自动修复] 已移除不兼容模组: {a.ModName}");
                        }
                    }
                    else if ((a.Kind == "install" || a.Kind == "replace") && !string.IsNullOrEmpty(a.DownloadUrl))
                    {
                        // replace：先删旧jar
                        if (a.Kind == "replace" && !string.IsNullOrEmpty(a.FilePath) && File.Exists(a.FilePath))
                            File.Delete(a.FilePath);
                        var bytes = await _http.GetByteArrayAsync(a.DownloadUrl).ConfigureAwait(false);
                        string savePath = Path.Combine(modsDir, a.DownloadFileName ?? (a.ModId + ".jar"));
                        File.WriteAllBytes(savePath, bytes);
                        string verb = a.Kind == "replace" ? "替换" : "安装";
                        done.Add(verb + " " + a.ModName + " " + a.TargetVersion);
                        log?.Invoke("[自动修复] 已" + verb + ": " + a.ModName + " " + a.TargetVersion);
                    }
                }
            }
            catch (Exception ex)
            {
                log?.Invoke("[自动修复] 执行失败: " + ex.Message);
            }
            return string.Join("；", done);
        }

        private static string ReadLatestCrash(string gameDir)
        {
            try
            {
                string dir = Path.Combine(gameDir, "crash-reports");
                if (!Directory.Exists(dir)) return null;
                var f = Directory.GetFiles(dir, "*.txt").OrderByDescending(x => new FileInfo(x).LastWriteTime).FirstOrDefault();
                return f == null ? null : File.ReadAllText(f);
            }
            catch { return null; }
        }

        private static string ReadLatestLog(string gameDir)
        {
            try
            {
                string f = Path.Combine(gameDir, "logs", "latest.log");
                return File.Exists(f) ? File.ReadAllText(f) : null;
            }
            catch { return null; }
        }

        private static string FindJarById(string[] jars, string id)
        {
            foreach (var j in jars)
            {
                string name = Path.GetFileName(j).ToLowerInvariant();
                if (name.Contains(id.Replace("-", "")) || name.Contains(id.Replace("_", "-")) || name.Contains(id))
                    return j;
            }
            return null;
        }
    }
}
