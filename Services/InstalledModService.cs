using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CraftGate.Services
{
    public class InstalledModInfo
    {
        public string FileName { get; set; }          // jar 文件名
        public string EnglishName { get; set; }       // 从 mod 元数据读到的英文名
        public string DisplayName { get; set; }       // 中文译名（命中词库/在线补漏），否则英文名
        public string Version { get; set; }
        public string Loader { get; set; }            // fabric / forge / neoforge
        private bool _isEnabled = true;
        public bool IsEnabled
        {
            get => _isEnabled;
            set { _isEnabled = value; OnPropertyChanged(); }
        }
        public string FullPath { get; set; }         // 文件/文件夹完整路径（用于禁用时移入.disabled）

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
    }

    /// <summary>扫描游戏 mods 文件夹，读取 mod 元数据并用翻译服务显示中文名。</summary>
    public static class InstalledModService
    {
        /// <summary>去掉Minecraft颜色代码（§a、§l、§1 等），否则显示为乱码</summary>
        private static string StripColorCodes(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return System.Text.RegularExpressions.Regex.Replace(s, "§.", "");
        }

        /// <summary>从资源包文件名提取版本，如 Bliss_v2.1.2_xxx → 2.1.2，BSL_v10.1.8 → 10.1.8</summary>
        private static string ExtractVersionFromFileName(string fileName)
        {
            var m = System.Text.RegularExpressions.Regex.Match(fileName,
                @"[vV]?(\d+\.\d+(?:\.\d+)?)");
            return m.Success ? m.Groups[1].Value : "";
        }

        /// <summary>
        /// 解析 pack.mcmeta 的 description：新版MC用JSON组件(字符串/数组/对象{text,color})，
        /// 直接ToString()会把原始JSON打出来。这里递归提取所有text拼成纯文本。
        /// </summary>
        private static string ParsePackDescription(JToken token)
        {
            if (token == null) return null;
            if (token.Type == JTokenType.String) return token.Value<string>();
            if (token is JArray arr)
            {
                var parts = arr.Select(ParsePackDescription).Where(s => !string.IsNullOrEmpty(s));
                return string.Concat(parts);
            }
            if (token is JObject obj)
            {
                // 组件对象：优先text字段，其次translate
                var text = obj["text"] ?? obj["translate"];
                string s = ParsePackDescription(text);
                // 追加extra里的文字
                var extra = obj["extra"];
                if (extra != null)
                {
                    string e = ParsePackDescription(extra);
                    if (!string.IsNullOrEmpty(e)) s += e;
                }
                return s;
            }
            return token.ToString();
        }

        /// <summary>
        /// 扫描资源类型：mods(模组) / shaders(光影) / resourcepacks(资源包) / datapacks(数据包)。
        /// 光影/资源包/数据包是zip+mcmeta格式，模组是jar+fabric.mod.json。
        /// </summary>
        public static async Task<List<InstalledModInfo>> ScanCategoryAsync(string gameDir, string category)
        {
            string subDir;
            string[] extensions;
            switch (category)
            {
                case "shaders": subDir = "shaderpacks"; extensions = new[] { ".zip", ".jar" }; break;
                case "resourcepacks":
                    // 2026-12-06：资源包统一放 .minecraft/datapacks（和下载路径一致）
                    subDir = PathManager.DataPacksDir;
                    extensions = new[] { ".zip", ".jar" }; break;
                case "datapacks":
                    // 数据包在MC里是按世界存放的(saves/<世界>/datapacks/)，也可能放在gameDir/datapacks/。
                    // 用特殊标记，下面扫描时覆盖这两处。
                    subDir = "*datapacks*"; extensions = new[] { ".zip", ".jar" }; break;
                default: return await ScanAsync(gameDir).ConfigureAwait(false);
            }
            var result = new List<InstalledModInfo>();
            if (string.IsNullOrEmpty(gameDir)) return result;

            // 收集要扫描的目录：普通类=单一子目录；数据包=gameDir/datapacks + 每个世界saves/*/datapacks
            var dirs = new List<string>();
            if (subDir == "*datapacks*")
            {
                // 【2026-12-06】不再扫 gameDir/datapacks —— 那是"资源包下载库"(隐藏文件夹)，
                // 由资源包 tab 显示；数据包 tab 只显示真正按存档生效的 saves/*/datapacks，避免两tab内容重复。
                string savesDir = Path.Combine(gameDir, "saves");
                if (Directory.Exists(savesDir))
                    foreach (var w in Directory.GetDirectories(savesDir))
                    {
                        string dp = Path.Combine(w, "datapacks");
                        if (Directory.Exists(dp)) dirs.Add(dp);
                    }
            }
            else
            {
                // subDir 可能是绝对路径（资源包统一放 .minecraft/datapacks）
                string dir = Path.IsPathRooted(subDir) ? subDir : Path.Combine(gameDir, subDir);
                if (Directory.Exists(dir)) dirs.Add(dir);
            }

            // 【连同 .disabled 一起扫描】：取消勾选的移到各目录的.disabled/，仍要显示(未勾选)
            var scanPairs = new List<Tuple<string, bool>>();
            foreach (var d in dirs)
            {
                scanPairs.Add(Tuple.Create(d, true));
                string dis = Path.Combine(d, ".disabled");
                if (Directory.Exists(dis)) scanPairs.Add(Tuple.Create(dis, false));
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in scanPairs)
            {
                string dir = pair.Item1;
                bool enabled = pair.Item2;
                // 文件形式（zip/jar）
                foreach (string file in Directory.GetFiles(dir, "*.*")
                    .Where(f => extensions.Contains(Path.GetExtension(f).ToLowerInvariant())))
                {
                    if (!seen.Add(Path.GetFileName(file))) continue;
                    string display = Path.GetFileNameWithoutExtension(file);
                    string ver = ExtractVersionFromFileName(Path.GetFileName(file)); // 光影/资源包：从文件名提取版本
                    bool skipThis = false; // 【2026-12-06】按包内容区分资源包/数据包，混放时各归各位
                    try
                    {
                        using (var zip = ZipFile.OpenRead(file))
                        {
                            // 顶层目录判定类型：data/=数据包, assets/=资源包, shaders/=光影
                            if (category == "resourcepacks" || category == "datapacks")
                            {
                                bool hasData = zip.Entries.Any(e => e.FullName.StartsWith("data/"));
                                bool hasAssets = zip.Entries.Any(e => e.FullName.StartsWith("assets/"));
                                if (category == "resourcepacks" && hasData && !hasAssets) skipThis = true;   // 数据包不算资源包
                                if (category == "datapacks" && hasAssets && !hasData) skipThis = true;       // 资源包不算数据包
                            }
                            if (skipThis) { }
                            var mcmeta = zip.GetEntry("pack.mcmeta");
                            if (mcmeta != null)
                            {
                                using (var reader = new StreamReader(mcmeta.Open()))
                                {
                                    var json = JObject.Parse(reader.ReadToEnd());
                                    var desc = StripColorCodes(ParsePackDescription(json["pack"]?["description"]));
                                    if (!string.IsNullOrEmpty(desc)) display = desc.Replace("\r", " ").Replace("\n", " ").Trim();
                                    // 有pack_format的资源包/数据包用格式号；光影没有mcmeta，保留文件名提取的版本
                                    var fmt = json["pack"]?["pack_format"]?.ToString();
                                    if (!string.IsNullOrEmpty(fmt) && category != "shaders") ver = "格式 " + fmt;
                                }
                            }
                        }
                    }
                    catch { }
                    if (skipThis) continue; // 包内容类型与当前tab不符，跳过
                    result.Add(new InstalledModInfo
                    {
                        FileName = Path.GetFileName(file),
                        EnglishName = Path.GetFileNameWithoutExtension(file),
                        DisplayName = display,
                        Version = ver,
                        // 光影显示Iris（Fabric/Forge用Iris/OptiFine加载光影），其他显示类别名
                        Loader = category == "shaders" ? "Iris" : category == "resourcepacks" ? "资源包" : "数据包",
                        FullPath = file,
                        IsEnabled = enabled
                    });
                }
                // 文件夹形式（解压后的数据包，含 pack.mcmeta）——MC最常用
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string mcmeta = Path.Combine(sub, "pack.mcmeta");
                    if (!File.Exists(mcmeta) || !seen.Add(Path.GetFileName(sub))) continue;
                    // 【2026-12-06】文件夹形式也按内容区分：data/=数据包, assets/=资源包
                    bool dirHasData = Directory.Exists(Path.Combine(sub, "data"));
                    bool dirHasAssets = Directory.Exists(Path.Combine(sub, "assets"));
                    if (category == "resourcepacks" && dirHasData && !dirHasAssets) continue;
                    if (category == "datapacks" && dirHasAssets && !dirHasData) continue;
                    string display = Path.GetFileName(sub);
                    string ver = "";
                    try
                    {
                        var json = JObject.Parse(File.ReadAllText(mcmeta));
                        var desc = StripColorCodes(ParsePackDescription(json["pack"]?["description"]));
                        if (!string.IsNullOrEmpty(desc)) display = desc.Replace("\r", " ").Replace("\n", " ").Trim();
                        var fmt = json["pack"]?["pack_format"]?.ToString();
                        if (!string.IsNullOrEmpty(fmt)) ver = "格式 " + fmt;
                    }
                    catch { }
                    result.Add(new InstalledModInfo
                    {
                        FileName = Path.GetFileName(sub),
                        EnglishName = Path.GetFileName(sub),
                        DisplayName = display,
                        Version = ver,
                        Loader = "数据包",
                        FullPath = sub,
                        IsEnabled = enabled
                    });
                }
            }
            return result.OrderBy(m => m.IsEnabled).ThenBy(m => m.DisplayName).ToList();
        }

        /// <summary>扫描指定游戏目录下的 mods，返回已安装模组（中文名优先）。</summary>
        public static async Task<List<InstalledModInfo>> ScanAsync(string gameDir)
        {
            var result = new List<InstalledModInfo>();
            if (string.IsNullOrEmpty(gameDir)) return result;

            string modsDir = Path.Combine(gameDir, "mods");
            if (!Directory.Exists(modsDir)) return result;

            // 【连同 .disabled 一起扫描】：取消勾选的模组移到 mods/.disabled/，仍要显示(未勾选状态)
            var scanPairs = new List<Tuple<string, bool>>();
            scanPairs.Add(Tuple.Create(modsDir, true)); // true=启用
            string disabledDir = Path.Combine(modsDir, ".disabled");
            if (Directory.Exists(disabledDir)) scanPairs.Add(Tuple.Create(disabledDir, false));

            foreach (var pair in scanPairs)
            {
                foreach (string jar in Directory.GetFiles(pair.Item1, "*.jar"))
                {
                    var info = ReadModMeta(jar);
                    if (info == null) continue;
                    info.IsEnabled = pair.Item2; // .disabled里的显示未勾选

                    // 翻译：先词库即时命中，未命中异步补漏
                    string zh = ModTranslationService.TranslateInstant(info.EnglishName);
                    info.DisplayName = (zh != info.EnglishName)
                        ? zh
                        : await ModTranslationService.TranslateAsync(info.EnglishName).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(info.DisplayName)) info.DisplayName = info.EnglishName;

                    result.Add(info);
                }
            }

            return result.OrderBy(m => m.IsEnabled).ThenBy(m => m.DisplayName).ToList();
        }

        private static InstalledModInfo ReadModMeta(string jarPath)
        {
            try
            {
                using (var zip = ZipFile.OpenRead(jarPath))
                {
                    // Fabric / Quilt
                    var fabricEntry = zip.GetEntry("fabric.mod.json");
                    if (fabricEntry != null)
                    {
                        JObject json;
                        using (var reader = new StreamReader(fabricEntry.Open()))
                            json = JObject.Parse(reader.ReadToEnd());

                        string name = json["name"]?.ToString();
                        string id = json["id"]?.ToString();
                        string ver = json["version"]?.ToString();
                        return new InstalledModInfo
                        {
                            FileName = Path.GetFileName(jarPath),
                            EnglishName = !string.IsNullOrEmpty(name) ? name : (id ?? Path.GetFileNameWithoutExtension(jarPath)),
                            Version = ver,
                            Loader = "Fabric",
                            FullPath = jarPath
                        };
                    }

                    // Forge / NeoForge (mods.toml)
                    var tomlEntry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("mods.toml"));
                    if (tomlEntry != null)
                    {
                        string displayName = null;
                        string version = null;
                        using (var reader = new StreamReader(tomlEntry.Open()))
                        {
                            string line;
                            bool inMods = false;
                            while ((line = reader.ReadLine()) != null)
                            {
                                line = line.Trim();
                                if (line.StartsWith("[[mods]]")) { inMods = true; continue; }
                                if (line.StartsWith("[[") && !line.StartsWith("[[mods]]")) inMods = false;
                                if (!inMods) continue;
                                if (displayName == null && line.StartsWith("displayName"))
                                    displayName = line.Substring(line.IndexOf('=') + 1).Trim().Trim('"', '\'');
                                if (version == null && line.StartsWith("version"))
                                    version = line.Substring(line.IndexOf('=') + 1).Trim().Trim('"', '\'');
                            }
                        }
                        return new InstalledModInfo
                        {
                            FileName = Path.GetFileName(jarPath),
                            EnglishName = !string.IsNullOrEmpty(displayName) ? displayName : Path.GetFileNameWithoutExtension(jarPath),
                            Version = version,
                            Loader = "Forge",
                            FullPath = jarPath
                        };
                    }
                }
            }
            catch { }

            // 解析元数据失败：回退用文件名（去掉版本号部分）
            return new InstalledModInfo
            {
                FileName = Path.GetFileName(jarPath),
                EnglishName = CleanFileName(Path.GetFileNameWithoutExtension(jarPath)),
                Loader = "未知",
                FullPath = jarPath
            };
        }

        private static string CleanFileName(string name)
        {
            // 常见文件名：sodium-fabric-mc1.21.1-0.6.13 → sodium
            string[] seps = { "-mc", "-fabric", "-forge", "-neoforge", "-quilt" };
            foreach (var sep in seps)
            {
                int idx = name.IndexOf(sep, StringComparison.OrdinalIgnoreCase);
                if (idx > 0) name = name.Substring(0, idx);
            }
            // 去掉末尾的纯版本号 "-1.2.3"
            var m = System.Text.RegularExpressions.Regex.Match(name, @"^(.*?)-\d+\.\d+");
            if (m.Success) name = m.Groups[1].Value;
            return name;
        }
    }
}
