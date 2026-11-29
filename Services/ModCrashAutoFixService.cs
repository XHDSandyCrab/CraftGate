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
            var result = new AnalyzeResult { Summary = "未检测到可自动修复的问题" };
            try
            {
                string crashText = ReadLatestCrash(gameDir);
                string logText = ReadLatestLog(gameDir);
                string all = (crashText ?? "") + "\n" + (logText ?? "");
                if (string.IsNullOrWhiteSpace(all)) return result;

                string modsDir = Path.Combine(gameDir, "mods");
                // 建 mod id → jar 路径映射（读 fabric.mod.json / mods.toml 太重，先用文件名模糊匹配）
                var jars = Directory.Exists(modsDir) ? Directory.GetFiles(modsDir, "*.jar") : new string[0];

                // ===== 知识库统一匹配（内置所有已知错误+修复方式）=====
                var kbMatches = CrashKnowledgeBase.Match(all);
                foreach (var hit in kbMatches)
                {
                    var rule = hit.Rule;
                    CslDiagFix($"知识库命中: {rule.Name} → {rule.FixKind} {hit.Target}");
                    if (rule.FixKind == "redownload" && !string.IsNullOrEmpty(hit.Target))
                    {
                        string corruptPath = hit.Target.Trim();
                        if (!File.Exists(corruptPath)) corruptPath = FindJarByFileName(jars, Path.GetFileName(corruptPath));
                        if (!string.IsNullOrEmpty(corruptPath) && File.Exists(corruptPath))
                        {
                            var fix = new FixAction
                            {
                                Kind = "redownload", ModId = Path.GetFileNameWithoutExtension(corruptPath),
                                ModName = Path.GetFileName(corruptPath), Reason = rule.Advice,
                                FilePath = corruptPath
                            };
                            await FillRedownloadAsync(fix, Path.GetFileName(corruptPath), mcVersion, loader);
                            if (!string.IsNullOrEmpty(fix.DownloadUrl))
                            {
                                result.Actions.Add(fix);
                                CslDiagFix($"损坏jar重下: {Path.GetFileName(corruptPath)} → {fix.DownloadFileName} {fix.TargetVersion}");
                            }
                        }
                    }
                    else if (rule.FixKind == "replace" && !string.IsNullOrEmpty(hit.Target))
                    {
                        var jar = FindJarById(jars, hit.Target);
                        if (jar != null && !result.Actions.Any(a => a.ModId == hit.Target))
                        {
                            var fix = new FixAction
                            {
                                Kind = "replace", ModId = hit.Target, ModName = hit.Target,
                                Reason = rule.Advice, FilePath = jar
                            };
                            // 【替换优先】从Modrinth找匹配MC版本+loader的新版；找不到才降级为remove
                            await FillDownloadByModIdAsync(fix, hit.Target, mcVersion, loader);
                            if (string.IsNullOrEmpty(fix.DownloadUrl)) fix.Kind = "remove";
                            result.Actions.Add(fix);
                            CslDiagFix($"知识库replace: {hit.Target} → {fix.Kind} {fix.TargetVersion} {(string.IsNullOrEmpty(fix.DownloadUrl) ? "(降级移除)" : fix.DownloadFileName)}");
                        }
                    }
                    else if (rule.FixKind == "remove" && !string.IsNullOrEmpty(hit.Target))
                    {
                        var jar = FindJarById(jars, hit.Target);
                        if (jar != null && !result.Actions.Any(a => a.ModId == hit.Target && a.Kind == "remove"))
                            result.Actions.Add(new FixAction
                            {
                                Kind = "remove", ModId = hit.Target, ModName = hit.Target,
                                Reason = rule.Advice, FilePath = jar
                            });
                    }
                    // library 类型（guava/log4j缺失）由GameLauncher的classpath自愈处理在下次启动补齐。
                    // 这里记录到Summary，让用户看到根因（而不是"未检测到"）。
                    else if (rule.FixKind == "library")
                    {
                        CslDiagFix($"  库修复: {rule.Advice}");
                        result.Summary = $"已识别：{rule.Name}。{rule.Advice}（下次启动会自动补齐）";
                    }
                }

                // ===== 模式0（最高优先级）：Fabric 官方 Fix 行 =====
                // "Fix: add [add:glitchcore 26.3.0.0.1 (...), add:terrablender 26.3.0.0.6 (...)], remove [...], replace [...]"
                // 这是Fabric自己算出的依赖修复方案，直接解析，比猜中文正则可靠得多。
                // 注意 add 块内有嵌套方括号(版本区间 [[26.3.0.0.1,∞)])，不能用 [^\]] 截断。
                // 最简单可靠：逐行找到 Fix: 行，然后在整行上扫描所有 "add:modid 版本号"。
                foreach (string line in all.Split('\n'))
                {
                    if (!line.Contains("Fix:")) continue;
                    // replace [[customskinloader 14.28] -> add:customskinloader 1 (...)] = 本地版本不兼容需替换
                    bool isReplace = line.IndexOf("replace [[", StringComparison.OrdinalIgnoreCase) >= 0
                                     && !line.Contains("replace []");
                    foreach (Match add in Regex.Matches(line, @"add:([a-z0-9_\-]+)\s+([\d\.]+)", RegexOptions.IgnoreCase))
                    {
                        string depId = add.Groups[1].Value.ToLowerInvariant();
                        string depVer = add.Groups[2].Value;
                        if (result.Actions.Any(a => a.ModId == depId)) continue;
                        var fix = new FixAction
                        {
                            // Fabric 占位版本"1"=任意版本，说明只要换个兼容版本，标记为replace
                            Kind = isReplace || depVer == "1" ? "replace" : "install",
                            ModId = depId, ModName = depId,
                            Reason = isReplace ? $"Fabric 检测到版本不兼容，需替换为匹配 {mcVersion} 的版本"
                                               : $"Fabric 检测到缺失依赖，需要 {depId} ≥ {depVer}",
                            TargetVersion = depVer,
                            FilePath = FindJarById(jars, depId)
                        };
                        await FillDownloadAsync(fix, depId, mcVersion, loader, depVer);
                        CslDiagFix($"Fix行解析: {fix.Kind} {depId} >= {depVer} → {(string.IsNullOrEmpty(fix.DownloadUrl) ? "未找到下载" : fix.DownloadFileName)}");
                        if (!string.IsNullOrEmpty(fix.DownloadUrl)) result.Actions.Add(fix);
                    }
                }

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
                foreach (Match m in Regex.Matches(all, @"(?:Mod|模组)\s*'[^']+'\s*\([a-z0-9_\-]+\)[^'\(]*?(?:requires|需要)\s*'?(?:of\s+)?([a-z0-9_\-]+)'?[^0-9\n]{0,30}?([\d\.]+)?[^。\n]{0,30}?(?:没有安装|not installed|is missing)", RegexOptions.IgnoreCase))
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

        /// <summary>
        /// 从 Modrinth 找匹配 mcVersion+loader 的版本，填入下载信息。
        /// 注意：依赖mod在 26.x 上常只有 beta 版（如glitchcore/terrablender），崩溃修复必须用最新可用版，
        /// 不能只认 release，否则修复永远失败。
        /// </summary>
        private static async Task FillDownloadAsync(FixAction fix, string projectId, string mcVersion, string loader, string minVersion = null)
        {
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get,
                    $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(projectId)}/version");
                req.Headers.Add("User-Agent", UserAgent);
                var resp = await _http.SendAsync(req).ConfigureAwait(false);
                var arr = JArray.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                string loaderKey = (loader ?? "fabric").ToLowerInvariant();
                // 收集所有匹配项，按版本号降序取最新（版本号如 26.3.0.0.5 / 3.0.1.11）
                var candidates = new List<JObject>();
                foreach (var v in arr.OfType<JObject>())
                {
                    var gv = v["game_versions"]?.ToObject<List<string>>();
                    var ld = v["loaders"]?.ToObject<List<string>>();
                    if (gv == null || ld == null) continue;
                    if (!gv.Contains(mcVersion)) continue;
                    if (!ld.Any(x => x.Equals(loaderKey, StringComparison.OrdinalIgnoreCase))) continue;
                    candidates.Add(v);
                }
                var best = candidates.OrderByDescending(v => ParseVersion(v["version_number"]?.ToString())).FirstOrDefault();
                if (best == null)
                {
                    CslDiagFix($"Modrinth无匹配: {projectId} mc={mcVersion} loader={loaderKey} (共{arr.Count}版)");
                    return;
                }
                var file = (best["files"] as JArray)?.FirstOrDefault(f => f["primary"]?.ToObject<bool>() == true)
                           ?? (best["files"] as JArray)?.FirstOrDefault();
                if (file == null) return;
                fix.DownloadUrl = file["url"]?.ToString();
                fix.DownloadFileName = file["filename"]?.ToString();
                fix.TargetVersion = best["version_number"]?.ToString() ?? fix.TargetVersion;
            }
            catch (Exception ex) { CslDiagFix($"下载信息获取失败 {projectId}: {ex.Message}"); }
        }

        /// <summary>损坏jar重新下载：从文件名推断modrinth项目id(如Axiom-6.1.5-for-MC1.21.4.jar→axiom)，下载匹配版本</summary>
        private static async Task FillRedownloadAsync(FixAction fix, string fileName, string mcVersion, string loader)
        {
            // 文件名去版本去MC后缀，取项目名：Axiom-6.1.5-for-MC1.21.4.jar → axiom
            string baseName = Regex.Replace(fileName, @"[\-_]?\d[\d\.]*.*$", "").Replace("+", "").Trim('-', '_');
            var ids = new List<string> { baseName.ToLowerInvariant(), baseName.Replace("fabric", "").ToLowerInvariant() };
            foreach (string pid in ids.Where(x => !string.IsNullOrEmpty(x)).Distinct())
            {
                try
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(pid)}/version");
                    req.Headers.Add("User-Agent", UserAgent);
                    var resp = await _http.SendAsync(req).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) continue;
                    var arr = JArray.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(false));
                    // 优先选文件名和损坏文件同名的版本（精确版本），否则选匹配MC+loader的最新版
                    JObject best = null;
                    foreach (var v in arr.OfType<JObject>())
                    {
                        var gv = v["game_versions"]?.ToObject<List<string>>();
                        var ld = v["loaders"]?.ToObject<List<string>>();
                        if (gv == null || !gv.Contains(mcVersion)) continue;
                        if (ld == null || !ld.Any(x => x.Equals((loader ?? "fabric"), StringComparison.OrdinalIgnoreCase))) continue;
                        var f = (v["files"] as JArray)?.FirstOrDefault();
                        if (f?["filename"]?.ToString() == fileName) { best = v; break; } // 精确同名
                        if (best == null) best = v;
                    }
                    if (best == null) continue;
                    var file = (best["files"] as JArray)?.FirstOrDefault(f => f["filename"]?.ToString() == fileName)
                               ?? (best["files"] as JArray)?.FirstOrDefault();
                    if (file == null) continue;
                    fix.DownloadUrl = file["url"]?.ToString();
                    fix.DownloadFileName = file["filename"]?.ToString();
                    fix.TargetVersion = best["version_number"]?.ToString();
                    return;
                }
                catch { }
            }
        }

        private static string FindJarByFileName(string[] jars, string fileName)
        {
            return jars.FirstOrDefault(j => string.Equals(Path.GetFileName(j), fileName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// 按 mod id 从 Modrinth 找匹配版本下载（替换用）。
        /// mod id 和 Modrinth project id 常不一致(mr_epicterrain → epicterrain)，尝试多个候选。
        /// </summary>
        private static async Task FillDownloadByModIdAsync(FixAction fix, string modId, string mcVersion, string loader)
        {
            var candidates = new List<string> { modId };
            // mr_xxx / mod_xxx 前缀去掉
            foreach (var p in new[] { "mr_", "mod_" })
                if (modId.StartsWith(p) && modId.Length > p.Length) candidates.Add(modId.Substring(p.Length));
            // jar 文件名去掉版本
            if (!string.IsNullOrEmpty(fix.FilePath))
            {
                string fn = Path.GetFileNameWithoutExtension(fix.FilePath);
                candidates.Add(Regex.Replace(fn, @"[-_][\d\.]+.*$", ""));
            }
            foreach (string pid in candidates.Distinct())
            {
                await FillDownloadAsync(fix, pid, mcVersion, loader, null).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(fix.DownloadUrl))
                {
                    CslDiagFix($"替换下载命中 project={pid}: {fix.DownloadFileName} {fix.TargetVersion}");
                    return;
                }
            }
        }

        /// <summary>点分版本号转可比较的long（每段补位到1000）</summary>
        private static long ParseVersion(string v)
        {
            long result = 0;
            if (string.IsNullOrEmpty(v)) return 0;
            foreach (var part in v.Split('.'))
            {
                int n;
                if (!int.TryParse(part, out n)) n = 0;
                result = result * 1000 + Math.Min(n, 999);
            }
            return result;
        }

        private static void CslDiagFix(string msg)
        {
            try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "CraftGate_autofix.log"),
                DateTime.Now.ToString("HH:mm:ss") + " " + msg + "\n"); } catch { }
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
                    else if ((a.Kind == "install" || a.Kind == "replace" || a.Kind == "redownload") && !string.IsNullOrEmpty(a.DownloadUrl))
                    {
                        // replace/redownload：先删旧jar
                        if ((a.Kind == "replace" || a.Kind == "redownload") && !string.IsNullOrEmpty(a.FilePath) && File.Exists(a.FilePath))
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
                // 【优先】启动器自维护的日志：Fabric早期崩溃(依赖解析失败)游戏不写latest.log，
                // 但输出流被GameLauncher捕获写到了launcher-latest.log，里面有关键Fix:行。
                string launcherLog = Path.Combine(gameDir, "logs", "launcher-latest.log");
                if (File.Exists(launcherLog))
                {
                    string text = File.ReadAllText(launcherLog);
                    string gameLog = Path.Combine(gameDir, "logs", "latest.log");
                    if (File.Exists(gameLog)) text += "\n" + File.ReadAllText(gameLog);
                    return text;
                }
                string f = Path.Combine(gameDir, "logs", "latest.log");
                return File.Exists(f) ? File.ReadAllText(f) : null;
            }
            catch { return null; }
        }

        private static string FindJarById(string[] jars, string id)
        {
            string target = (id ?? "").ToLowerInvariant().Replace("_", "").Replace("-", "");
            // 第一轮：读 jar 里的 fabric.mod.json / mods.toml 拿真实 mod id（最可靠，
            // 因为 mod id 和 jar 文件名常不一致，如 mr_epicterrain → epicterrain-0.1.4.jar）
            foreach (var j in jars)
            {
                try
                {
                    using (var zip = System.IO.Compression.ZipFile.OpenRead(j))
                    {
                        var entry = zip.GetEntry("fabric.mod.json")
                                 ?? zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("mods.toml"));
                        if (entry == null) continue;
                        using (var reader = new StreamReader(entry.Open()))
                        {
                            string meta = reader.ReadToEnd();
                            var m = Regex.Match(meta, @"""id""\s*:\s*""([^""]+)""");
                            if (m.Success && m.Groups[1].Value.Replace("_", "").Replace("-", "").Equals(target, StringComparison.OrdinalIgnoreCase))
                                return j;
                        }
                    }
                }
                catch { }
            }
            // 第二轮：文件名模糊匹配（去掉前缀/版本号）
            foreach (var j in jars)
            {
                string name = Path.GetFileNameWithoutExtension(j).ToLowerInvariant().Replace("_", "").Replace("-", "");
                if (name.Contains(target) || target.Contains(name.Split('-')[0]))
                    return j;
            }
            return null;
        }
    }
}
