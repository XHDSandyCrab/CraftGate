using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CraftGate.Services
{
    /// <summary>
    /// 自动资源包应用（2026-12-04）：
    /// 1. 资源包统一下载到 .CG/ResourcePacks/（不再按实例分散）
    /// 2. 启动页"资源包"Tab 勾选启用 = 文件在 ResourcePacks/；取消勾选 = 移到 .disabled/
    /// 3. 新建存档时（CraftGate创建世界 / 游戏内手动新建），把"已启用 + 版本兼容"的资源包
    ///    复制进新存档的 resourcepacks/ 并写进 options.txt 强制启用。
    /// </summary>
    public static class AutoResourcePackService
    {
        // 统一资源包根目录：.CG/ResourcePacks/
        public static string RootDir => Path.Combine(PathManager.LauncherDir, "ResourcePacks");
        // 取消勾选的移到 .disabled/
        public static string DisabledDir => Path.Combine(RootDir, ".disabled");

        private static readonly string[] Extensions = { ".zip", ".jar" };

        static AutoResourcePackService()
        {
            try { Directory.CreateDirectory(RootDir); } catch { }
        }

        /// <summary>
        /// 扫描所有可用资源包（含 .disabled 里的未启用项），供启动页显示。
        /// 返回 (完整路径, 是否启用)。
        /// </summary>
        public static List<Tuple<string, bool>> ScanAll()
        {
            var result = new List<Tuple<string, bool>>();
            try
            {
                if (Directory.Exists(RootDir))
                    foreach (var f in Directory.GetFiles(RootDir, "*.*")
                        .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())))
                        result.Add(Tuple.Create(f, true));
                if (Directory.Exists(DisabledDir))
                    foreach (var f in Directory.GetFiles(DisabledDir, "*.*")
                        .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())))
                        result.Add(Tuple.Create(f, false));
            }
            catch { }
            return result;
        }

        /// <summary>
        /// 切换启用状态：启用则移回 ResourcePacks/，禁用则移到 .disabled/。
        /// </summary>
        public static void SetEnabled(string filePath, bool enable, Action<string> log = null)
        {
            try
            {
                string fileName = Path.GetFileName(filePath);
                string src = enable ? Path.Combine(DisabledDir, fileName) : Path.Combine(RootDir, fileName);
                string dst = enable ? Path.Combine(RootDir, fileName) : Path.Combine(DisabledDir, fileName);
                if (!File.Exists(src))
                {
                    // 已经在那边了，或者源不存在
                    if (File.Exists(dst)) return;
                    src = filePath; // 兜底：调用方给的路可能是另一处
                    if (!File.Exists(src)) return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(src, dst);
                log?.Invoke($"[资源包] {(enable ? "启用" : "禁用")}: {fileName}");
            }
            catch (Exception ex) { log?.Invoke("[资源包] 切换状态失败: " + ex.Message); }
        }

        /// <summary>
        /// 读取资源包 pack.mcmeta 支持的 MC 版本格式号。
        /// 新体系 min_format/max_format（带小数），旧体系 pack_format（整数）。
        /// </summary>
        private static bool TryReadFormat(string packPath, out double minFmt, out double maxFmt)
        {
            minFmt = maxFmt = -1;
            try
            {
                using (var zip = System.IO.Compression.ZipFile.OpenRead(packPath))
                {
                    var entry = zip.GetEntry("pack.mcmeta");
                    if (entry == null) return false;
                    using (var reader = new StreamReader(entry.Open()))
                    {
                        var j = JObject.Parse(reader.ReadToEnd());
                        var pack = j["pack"];
                        if (pack == null) return false;
                        var min = pack["min_format"];
                        var max = pack["max_format"];
                        if (min != null)
                        {
                            minFmt = min.Value<double>();
                            maxFmt = max != null ? max.Value<double>() : minFmt;
                            return true;
                        }
                        var pf = pack["pack_format"];
                        if (pf != null)
                        {
                            minFmt = maxFmt = pf.Value<double>();
                            return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// MC 版本对应的资源包格式号（与 SkinResourcePackService.LookupNewFormat 一致）。
        /// 返回该版本期望的 pack_format；无法判断返回 -1（此时不拦截，让 MC 自己判）。
        /// </summary>
        private static double ExpectedFormat(string mcVersion)
        {
            string s = (mcVersion ?? "").Trim().ToLowerInvariant();
            if (s.StartsWith("26.3")) return 97.1;
            if (s.StartsWith("26.2")) return 88.0;
            if (s.StartsWith("26.1")) return 84.0;
            // 1.21.x 旧体系近似值（只用于兼容过滤，宁可放宽不误杀）
            return -1;
        }

        /// <summary>资源包是否兼容指定 MC 版本。</summary>
        private static bool IsCompatible(string packPath, string mcVersion)
        {
            double expected = ExpectedFormat(mcVersion);
            if (expected < 0) return true; // 版本未知 → 不拦截
            if (!TryReadFormat(packPath, out double min, out double max)) return true; // 读不到 mcmeta → 不拦截
            if (min < 0) return true;
            return expected >= min && expected <= max;
        }

        /// <summary>
        /// 把"已启用 + 版本兼容"的资源包复制进指定新存档，并写进 options.txt 强制启用。
        /// 返回实际应用的资源包数量。
        /// </summary>
        public static int ApplyToWorld(string worldPath, string mcVersion, Action<string> log = null)
        {
            int applied = 0;
            try
            {
                if (string.IsNullOrEmpty(worldPath) || !Directory.Exists(worldPath)) return 0;

                var enabledPacks = ScanAll().Where(p => p.Item2).Select(p => p.Item1).ToList();
                if (enabledPacks.Count == 0) return 0;

                string gameDir = Directory.GetParent(worldPath)?.Parent?.FullName; // worldPath = gameDir/saves/<world>
                string destRpDir = Path.Combine(worldPath, "resourcepacks");
                Directory.CreateDirectory(destRpDir);

                var appliedNames = new List<string>();
                foreach (var pack in enabledPacks)
                {
                    string name = Path.GetFileName(pack);
                    if (!IsCompatible(pack, mcVersion))
                    {
                        log?.Invoke($"[资源包] 跳过不兼容版本: {name}");
                        continue;
                    }
                    try
                    {
                        File.Copy(pack, Path.Combine(destRpDir, name), true);
                        appliedNames.Add("file/" + Path.GetFileNameWithoutExtension(name));
                        applied++;
                    }
                    catch (Exception ex) { log?.Invoke($"[资源包] 复制失败 {name}: {ex.Message}"); }
                }

                if (appliedNames.Count == 0) return 0;

                // 写进 options.txt 的 resourcePacks（新建存档一般没有 options.txt，全局那份在 gameDir）
                string optionsPath = Path.Combine(worldPath, "options.txt");
                if (!File.Exists(optionsPath) && !string.IsNullOrEmpty(gameDir))
                {
                    string globalOptions = Path.Combine(gameDir, "options.txt");
                    if (File.Exists(globalOptions))
                    {
                        try { File.Copy(globalOptions, optionsPath, true); } catch { }
                    }
                }
                WriteResourcePacks(optionsPath, appliedNames);
                log?.Invoke($"[资源包] 已为新存档自动应用 {applied} 个资源包");
            }
            catch (Exception ex) { log?.Invoke("[资源包] 自动应用失败: " + ex.Message); }
            return applied;
        }

        /// <summary>把资源包列表写进 options.txt 的 resourcePacks（保留 vanilla + 已有项，去重）。</summary>
        private static void WriteResourcePacks(string optionsPath, List<string> packs)
        {
            try
            {
                var lines = File.Exists(optionsPath)
                    ? File.ReadAllLines(optionsPath).ToList()
                    : new List<string>();
                int idx = lines.FindIndex(l => l.StartsWith("resourcePacks:", StringComparison.Ordinal));
                var list = new List<string> { "vanilla" };
                if (idx >= 0)
                {
                    string value = lines[idx].Substring("resourcePacks:".Length).Trim();
                    if (value.StartsWith("[") && value.EndsWith("]"))
                    {
                        string inner = value.Substring(1, value.Length - 2);
                        list.AddRange(inner.Split(',')
                            .Select(s => s.Trim().Trim('"'))
                            .Where(s => !string.IsNullOrEmpty(s) && s != "vanilla"));
                    }
                }
                foreach (var p in packs)
                    if (!list.Contains(p)) list.Add(p); // 末尾=最高优先级

                string line = "resourcePacks:[" + string.Join(",", list.Select(p => "\"" + p + "\"")) + "]";
                if (idx >= 0) lines[idx] = line; else lines.Insert(0, line);
                File.WriteAllLines(optionsPath, lines, new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
