using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using CraftGate.Services;
using Newtonsoft.Json.Linq;

namespace CraftGate.Core.Game
{
    public static class GameLauncher
    {
        private static readonly HttpClient _client = new HttpClient();

        private static void EnsureChineseLanguage(string gameDir)
        {
            string optionsPath = Path.Combine(gameDir, "options.txt");
            try
            {
                if (File.Exists(optionsPath))
                {
                    var lines = new List<string>(File.ReadAllLines(optionsPath));
                    bool hasLang = false;
                    for (int i = 0; i < lines.Count; i++)
                    {
                        if (lines[i].StartsWith("lang:"))
                        {
                            lines[i] = "lang:zh_cn";
                            hasLang = true;
                            break;
                        }
                    }
                    if (!hasLang) lines.Add("lang:zh_cn");
                    File.WriteAllLines(optionsPath, lines);
                }
                else
                {
                    File.WriteAllText(optionsPath, "version:3465\nlang:zh_cn\n");
                }
            }
            catch { }
        }

        private static string GetOfflineUuid(string name)
        {
            if (string.IsNullOrEmpty(name)) name = "Steve";
            string input = "OfflinePlayer:" + name;
            using (var md5 = MD5.Create())
            {
                byte[] data = md5.ComputeHash(Encoding.UTF8.GetBytes(input));
                data[6] = (byte)((data[6] & 0x0f) | 0x30);
                data[8] = (byte)((data[8] & 0x3f) | 0x80);
                return new Guid(data).ToString();
            }
        }

        private static void PatchVanillaJar(string jarPath, string skinPath, Action<string> logCallback)
        {
            if (!File.Exists(jarPath) || !File.Exists(skinPath)) return;

            try
            {
                byte[] skinBytes = File.ReadAllBytes(skinPath);
                using (var zip = ZipFile.Open(jarPath, ZipArchiveMode.Update))
                {
                    string[] pathsToTry = {
                        "assets/minecraft/textures/entity/steve.png",
                        "assets/minecraft/textures/entity/alex.png"
                    };

                    foreach (var path in pathsToTry)
                    {
                        var entry = zip.GetEntry(path);
                        if (entry != null) entry.Delete();

                        var newEntry = zip.CreateEntry(path);
                        using (var stream = newEntry.Open())
                        {
                            stream.Write(skinBytes, 0, skinBytes.Length);
                        }
                    }

                    var sigEntries = zip.Entries
                        .Where(e => e.FullName.StartsWith("META-INF/") &&
                                   (e.FullName.EndsWith(".SF") || e.FullName.EndsWith(".RSA") || e.FullName.EndsWith(".DSA")))
                        .ToList();

                    foreach (var sig in sigEntries) sig.Delete();

                    logCallback("[皮肤] 已成功替换原版 JAR 贴图！");
                }
            }
            catch (Exception ex)
            {
                logCallback("[警告] 替换核心 JAR 贴图失败: " + ex.Message);
            }
        }

        private static async Task EnsureCustomSkinLoaderAsync(string gameDir, string version, Action<string> logCallback)
        {
            try
            {
                string modsDir = Path.Combine(gameDir, "mods");
                Directory.CreateDirectory(modsDir);

                // 【清掉旧的15.x Universal】它有BootstrapLogger，在preLaunch阶段找log4j失败→
                // 导致Sodium崩溃(NoClassDefFoundError: org/apache/logging/log4j/LogManager)。
                foreach (var old in Directory.GetFiles(modsDir, "*CustomSkinLoader*.jar"))
                {
                    try { File.Delete(old); CslDiag("删除旧CSL: " + Path.GetFileName(old)); } catch { }
                }
                CslDiag($"开始下载CSL, version参数={version}, mcVersion={version.Split('-')[0]}");

                string mcVersion = version.Split('-')[0];
                string apiUrl = "https://api.modrinth.com/v2/project/customskinloader/version";
                var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
                req.Headers.Add("User-Agent", "CraftGate/1.0 (contact@craftgate.com)");

                // 【修复死锁】原来 await _client.SendAsync(req).Result 在UI上下文会死锁→CSL静默下载失败
                var resp = await _client.SendAsync(req).ConfigureAwait(false);
                string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                var versions = JArray.Parse(json);

                // 【避开15.x Universal】它用BootstrapLogger，在preLaunch找log4j失败会导致Sodium崩溃。
                // 版本依赖分界(查自fabric.mod.json)：
                //   14.28-Universal 依赖 minecraft >1.21.11 → 给 26.x 用
                //   14.28-Fabric    依赖 minecraft <=1.21.11 → 给 1.21.4 等老版本用
                // 按MC版本选错会导致"不兼容的模组"崩溃。
                // 【版本比较必须用数值】string.CompareOrdinal("1.21.4","1.21.11")会误判1.21.4>1.21.11('4'>'1')！
                // 1.21.4 必须用 -Fabric，只有 >1.21.11 才用 -Universal。
                bool isNewMc = IsVersionGreater(mcVersion, "1.21.11")
                               || (int.TryParse(mcVersion.Split('.')[0], out int major) && major > 1);
                // 【26.x 无可用CSL】15.1-Universal有bootstrap崩溃(log4j)，14.28-Universal有mixin注入崩溃。
                // 装了必崩，直接跳过，避免反复崩溃↔自动移除循环。披风等CSL出兼容版再说。
                if (mcVersion.StartsWith("26."))
                {
                    CslDiag($"mcVersion={mcVersion} 是26.x，CSL无兼容版本，跳过安装");
                    return;
                }
                string wantedSuffix = isNewMc ? "-Universal" : "-Fabric";
                CslDiag($"mcVersion={mcVersion}, isNewMc={isNewMc}, 目标后缀={wantedSuffix}");

                JObject bestVersion = null;
                // 第一轮：非15.x + 正确后缀 + game_versions精确匹配当前MC版本
                foreach (var ver in versions)
                {
                    string vn = ver["version_number"]?.ToString() ?? "";
                    if (vn.StartsWith("15.")) continue;
                    if (!vn.EndsWith(wantedSuffix)) continue;
                    var gv = ver["game_versions"]?.ToObject<List<string>>();
                    var ld = ver["loaders"]?.ToObject<List<string>>();
                    if (ld == null || !ld.Contains("fabric")) continue;
                    if (gv != null && gv.Contains(mcVersion)) { bestVersion = ver as JObject; break; }
                }
                // 第二轮：非15.x + 正确后缀（不限精确版本，Universal/Fabric靠depends约束）
                if (bestVersion == null)
                {
                    foreach (var ver in versions)
                    {
                        string vn = ver["version_number"]?.ToString() ?? "";
                        if (vn.StartsWith("15.") || !vn.EndsWith(wantedSuffix)) continue;
                        var ld = ver["loaders"]?.ToObject<List<string>>();
                        if (ld != null && ld.Contains("fabric")) { bestVersion = ver as JObject; break; }
                    }
                }

                CslDiag($"API返回{versions.Count}个版本, 匹配到: {bestVersion?["version_number"]?.ToString() ?? "无"}");
                if (bestVersion == null && versions.Count > 0)
                    bestVersion = versions[0] as JObject;

                if (bestVersion?["files"] is JArray files)
                {
                    var primaryFile = files.FirstOrDefault(f => f["primary"]?.ToObject<bool>() == true) ?? files.FirstOrDefault();

                    if (primaryFile != null && primaryFile["url"] is JToken urlToken && primaryFile["filename"] is JToken fnToken)
                    {
                        string url = urlToken.ToString();
                        string filename = fnToken.ToString();
                        string savePath = Path.Combine(modsDir, filename);

                        var data = await _client.GetByteArrayAsync(url).ConfigureAwait(false);
                        File.WriteAllBytes(savePath, data);
                        CslDiag($"CSL已下载: {filename} ({data.Length}字节) -> {savePath}");
                        logCallback("[皮肤] 内置换肤引擎配置完毕！");
                    }
                }
            }
            catch (Exception ex) { CslDiag("下载CSL异常: " + ex.Message); }
        }

        /// <summary>数值版本比较：a > b 返回true（避免字符串比较把1.21.4误判成大于1.21.11）</summary>
        private static bool IsVersionGreater(string a, string b)
        {
            try
            {
                var pa = a.Split('-')[0].Split('.');
                var pb = b.Split('-')[0].Split('.');
                int n = Math.Max(pa.Length, pb.Length);
                for (int i = 0; i < n; i++)
                {
                    int va = i < pa.Length && int.TryParse(pa[i], out int x) ? x : 0;
                    int vb = i < pb.Length && int.TryParse(pb[i], out int y) ? y : 0;
                    if (va > vb) return true;
                    if (va < vb) return false;
                }
                return false;
            }
            catch { return false; }
        }

        private static void CslDiag(string msg)
        {
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_csl.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {msg}\n"); } catch { }
        }

        private static async Task InjectLocalSkinAsync(string gameDir, string username, string localSkinPath, string localCapePath, Action<string> logCallback)
        {
            CslDiag($"InjectLocalSkin: gameDir={gameDir}, user={username}, skin={!string.IsNullOrEmpty(localSkinPath)}, cape={!string.IsNullOrEmpty(localCapePath)}");
            try
            {
                // 【官方路径】CSL LocalSkin 在游戏根目录 CustomSkinLoader/LocalSkin/，
                // 不是 config/CustomSkinLoader/！之前写错位置导致CSL读不到→披风鞘翅不生效。
                string cslRoot = Path.Combine(gameDir, "CustomSkinLoader");
                string localSkinRoot = Path.Combine(cslRoot, "LocalSkin");
                string cslDir = Path.Combine(localSkinRoot, "skins");
                Directory.CreateDirectory(cslDir);
                string targetFile = Path.Combine(cslDir, username + ".png");

                if (!string.IsNullOrEmpty(localSkinPath) && File.Exists(localSkinPath))
                {
                    await SkinService.GenerateGameSkinAsync(localSkinPath, targetFile).ConfigureAwait(false);
                }

                // 披风：CSL 官方路径 LocalSkin/capes/{USERNAME}.png
                string capesDir = Path.Combine(localSkinRoot, "capes");
                string capeTarget = Path.Combine(capesDir, username + ".png");
                if (!string.IsNullOrEmpty(localCapePath) && File.Exists(localCapePath))
                {
                    Directory.CreateDirectory(capesDir);
                    File.Copy(localCapePath, capeTarget, true);
                    // 披风+鞘翅拼接图集：同一张图也写到 elytras 路径，
                    // CSL 的 cape 取 x0-21(披风区)、elytra 取 x22-45(鞘翅区)。
                    string elytrasDir = Path.Combine(localSkinRoot, "elytras");
                    Directory.CreateDirectory(elytrasDir);
                    File.Copy(localCapePath, Path.Combine(elytrasDir, username + ".png"), true);
                    CslDiag($"已写入 cape/elytra: {capeTarget}");
                    logCallback?.Invoke("[披风] 披风/鞘翅拼接图集已写入 CustomSkinLoader");
                }
                else if (File.Exists(capeTarget))
                {
                    File.Delete(capeTarget); // 无披风时清掉旧的
                    string oldElytra = Path.Combine(localSkinRoot, "elytras", username + ".png");
                    if (File.Exists(oldElytra)) File.Delete(oldElytra);
                }

                // 配置文件仍在 config/CustomSkinLoader/CustomSkinLoader.json
                string configDir = Path.Combine(gameDir, "config", "CustomSkinLoader");
                Directory.CreateDirectory(configDir);
                string configFile = Path.Combine(configDir, "CustomSkinLoader.json");
                string jsonContent = @"{
  ""version"": ""15.0.0"",
  ""loadlist"": [
    {
      ""name"": ""LocalSkin"",
      ""type"": ""Legacy"",
      ""checkPNG"": false,
      ""skin"": ""LocalSkin/skins/{USERNAME}.png"",
      ""model"": ""auto"",
      ""cape"": ""LocalSkin/capes/{USERNAME}.png"",
      ""elytra"": ""LocalSkin/elytras/{USERNAME}.png""
    }
  ]
}";
                File.WriteAllText(configFile, jsonContent);

                string[] cacheDirs = {
                    Path.Combine(configDir, "Cache"),
                    Path.Combine(configDir, "CachedImages"),
                    Path.Combine(configDir, "Temp"),
                    Path.Combine(gameDir, "cachedImages")
                };
                foreach (var dir in cacheDirs)
                {
                    if (Directory.Exists(dir)) { try { Directory.Delete(dir, true); } catch { } }
                }
            }
            catch { }
        }

        /// <summary>
        /// 高版本用资源包换肤时，清理旧的 CustomSkinLoader 残留：
        /// 它的配置带 cape/elytra 引用但没对应贴图，会导致外衣自动开启却显示异常。
        /// </summary>
        private static void CleanupLegacySkinConfig(string gameDir)
        {
            try
            {
                string cslConfigDir = Path.Combine(gameDir, "config", "CustomSkinLoader");
                if (Directory.Exists(cslConfigDir))
                {
                    // 只删配置文件与本地皮肤副本，保留目录结构以防用户自有数据
                    string cfg = Path.Combine(cslConfigDir, "CustomSkinLoader.json");
                    if (File.Exists(cfg)) { try { File.Delete(cfg); } catch { } }
                    string localSkinDir = Path.Combine(cslConfigDir, "LocalSkin");
                    if (Directory.Exists(localSkinDir)) { try { Directory.Delete(localSkinDir, true); } catch { } }
                }

                // 删除自动注入的 CustomSkinLoader mod（高版本资源包方案不需要）
                string modsDir = Path.Combine(gameDir, "mods");
                if (Directory.Exists(modsDir))
                {
                    foreach (var f in Directory.GetFiles(modsDir, "*CustomSkinLoader*.jar"))
                    {
                        try { File.Delete(f); } catch { }
                    }
                }
            }
            catch { }
        }

        public static async Task<bool> StartAsync(
            string version, string javaPath, string playerName, // 注意：这里的 javaPath 参数外部仍然需要传入（作为兜底），但内部会优先使用自动匹配的
            string additionalArgs, bool disableMods,
            Action<string> logCallback, Action<int> onGameExit,
            bool fastLaunch = false) // 极速启动：跳过CSL网络检查等非必要步骤
        {
            bool modsMoved = false;
            string modsDir = null;
            string modsDirDisabled = null;

            try
            {
                VersionJsonHelper.MergedVersion merged = VersionJsonHelper.Load(version);
                JObject json = merged.Json;

                if (merged.InheritChain.Count > 1)
                    logCallback("[版本] 继承链: " + string.Join(" -> ", merged.InheritChain));

                // ==========================================
                // 👇 核心新增：自动匹配 Java 版本
                // ==========================================
                int requiredJava = JavaManager.GetRequiredJavaMajorVersion(json);
                string actualJavaPath = javaPath;

                try
                {
                    // 优先使用启动器自动管理的 JRE
                    actualJavaPath = await JavaManager.EnsureJavaAsync(requiredJava, logCallback).ConfigureAwait(false);
                    logCallback($"[Java] 成功匹配并加载 JRE {requiredJava}，路径: {actualJavaPath}");
                }
                catch
                {
                    // 如果下载失败或异常，回退到参数传入的 Java（系统的 Java）
                    logCallback($"[Java] 自动获取 JRE {requiredJava} 失败，正在回退到系统 Java 环境...");
                    if (string.IsNullOrEmpty(actualJavaPath) || !File.Exists(actualJavaPath))
                    {
                        logCallback("[错误] 系统 Java 环境也无效，启动中止！");
                        return false;
                    }
                    // 【2026-12-15修复#10】校验系统Java版本是否满足要求，不满足明确报错而不是让它崩溃。
                    int sysMajor = JavaDetector.GetJavaMajorVersion(actualJavaPath);
                    if (sysMajor > 0 && sysMajor < requiredJava)
                    {
                        logCallback($"[错误] 系统 Java 版本过低：检测到 Java {sysMajor}，但游戏需要 Java {requiredJava}。请先安装/配置 Java {requiredJava} 或联网让启动器自动下载。");
                        return false;
                    }
                    if (sysMajor < 0)
                        logCallback($"[警告] 无法确定系统 Java 版本，尝试启动（若版本不符会失败）");
                    else
                        logCallback($"[Java] 系统 Java {sysMajor} 满足要求（需 {requiredJava}）");
                }

                string versionDir = PathManager.GetVersionDir(version);
                string mainClass = json["mainClass"] is JToken mainToken ? mainToken.ToString() : "net.minecraft.client.main.Main";
                string assetIndex = (json["assetIndex"] is JToken aiToken && aiToken["id"] is JToken aiIdToken) ? aiIdToken.ToString() : "legacy";

                string jarVersion = merged.JarVersion;
                // 【2026-12-17修复】自包含版本(无inheritsFrom)的jar文件就在【当前版本目录】里，文件名由jar字段决定。
                // 原写法 GetVersionDir(jarVersion) 把jar名当目录名，当jar字段≠版本目录名时(如NeoForge老架构
                // jar=neoforge-21.1.268 但目录=1.21.1-neoforge-21.1.268)会找错路径→primary jar不进classpath→
                // NeoForge报 LoadingOverlay 缺失/模块冲突。优先用当前版本目录，找不到再回退旧逻辑(继承版本场景)。
                string jarPath = Path.Combine(versionDir, jarVersion + ".jar");
                if (!File.Exists(jarPath))
                {
                    string fallback = Path.Combine(PathManager.GetVersionDir(jarVersion), jarVersion + ".jar");
                    if (File.Exists(fallback)) jarPath = fallback;
                }

                var classpathEntries = new List<string>();
                var nativesList = new List<string>();

                JArray libraries = json["libraries"] as JArray;
                if (libraries != null)
                {
                    foreach (var lib in libraries)
                    {
                        JToken rules = lib["rules"];
                        if (rules != null && !CheckRulesAllowed(rules)) continue;

                        string libName = lib["name"] is JToken nameToken ? nameToken.ToString() : "unknown";
                        string artifactPath = (lib["downloads"] is JToken downloads && downloads["artifact"] is JToken artifact && artifact["path"] is JToken pathToken) ? pathToken.ToString() : null;

                        // 【自愈】natives-windows 含 lwjgl.dll；老实例可能没下这个 jar，
                        // 启动时若缺就按 json 里的 url 现补下，否则 lwjgl.dll 永远找不到。
                        JToken nativeToken = lib["downloads"]?["classifiers"]?["natives-windows"];
                        string nativePath = nativeToken?["path"]?.ToString();
                        string nativeUrl = nativeToken?["url"]?.ToString();
                        if (!string.IsNullOrEmpty(nativePath) && !string.IsNullOrEmpty(nativeUrl))
                        {
                            string np = Path.Combine(PathManager.LibrariesDir, nativePath.Replace('/', '\\'));
                            if (!File.Exists(np))
                            {
                                try
                                {
                                    Directory.CreateDirectory(Path.GetDirectoryName(np));
                                    var bytes = _client.GetByteArrayAsync(nativeUrl).GetAwaiter().GetResult();
                                    File.WriteAllBytes(np, bytes);
                                }
                                catch { }
                            }
                            if (File.Exists(np) && !nativesList.Contains(np)) nativesList.Add(np);
                        }

                        string fullPath = null;
                        if (!string.IsNullOrEmpty(artifactPath))
                            fullPath = Path.Combine(PathManager.LibrariesDir, artifactPath.Replace('/', '\\'));
                        else
                        {
                            string derived = DeriveLibraryPath(libName);
                            if (derived != null) fullPath = Path.Combine(PathManager.LibrariesDir, derived);
                        }

                        // 【自愈】主库jar缺失也按json里的url现补下（如guava：MC本体不用但CSL等mod需要，
                        // 官方启动器不会下它→本地没有→被跳过→mod报NoClassDefFoundError: com/google/common/collect/Lists）
                        if (fullPath != null && !File.Exists(fullPath))
                        {
                            string artifactUrl = lib["downloads"]?["artifact"]?["url"]?.ToString();
                            if (!string.IsNullOrEmpty(artifactUrl))
                            {
                                try
                                {
                                    Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
                                    var bytes = _client.GetByteArrayAsync(artifactUrl).GetAwaiter().GetResult();
                                    File.WriteAllBytes(fullPath, bytes);
                                    logCallback($"[自愈] 补下缺失库: {libName}");
                                }
                                catch { }
                            }
                        }

                        if (fullPath != null && File.Exists(fullPath))
                        {
                            bool isNative = libName.Contains(":natives-windows") || fullPath.Contains("-natives-windows.jar")
                                            || (!string.IsNullOrEmpty(nativePath) && fullPath.Replace('/', '\\').EndsWith(nativePath.Replace('/', '\\')));
                            if (isNative)
                            {
                                if (!nativesList.Contains(fullPath)) nativesList.Add(fullPath);
                            }
                            else
                                classpathEntries.Add(fullPath);
                        }
                    }
                }

                // 【2026-12-16修复】老架构 NeoForge(1.20.2~1.21.x)：MC 本体是注入的 net.minecraft:client:...:srg，
                // 版本目录的 {version}.jar(neoforge:client 的副本)含相同MC类，官方 -DignoreList 本就忽略它。
                // 两个含相同MC类的jar同时进module path会触发 "Modules minecraft and neoforge export package" 冲突，
                // 故有 MC_SRG 库时跳过版本目录 jar。
                bool legacyNeoForge = false;
                if (libraries != null)
                    legacyNeoForge = libraries.Any(l =>
                    {
                        string n = l["name"]?.ToString() ?? "";
                        return n.StartsWith("net.minecraft:client:", StringComparison.OrdinalIgnoreCase)
                            && n.EndsWith(":srg", StringComparison.OrdinalIgnoreCase);
                    });
                if (File.Exists(jarPath) && !legacyNeoForge) classpathEntries.Add(jarPath);
                string classPath = string.Join(";", classpathEntries);

                string nativesDir = Path.Combine(versionDir, "natives");
                try { if (Directory.Exists(nativesDir)) Directory.Delete(nativesDir, true); } catch { }
                Directory.CreateDirectory(nativesDir);

                foreach (var nativeJar in nativesList)
                {
                    try
                    {
                        using (var zip = ZipFile.OpenRead(nativeJar))
                        {
                            foreach (var entry in zip.Entries)
                            {
                                if (entry.FullName.EndsWith(".dll") || entry.FullName.EndsWith(".so") || entry.FullName.EndsWith(".dylib"))
                                {
                                    string dest = Path.Combine(nativesDir, Path.GetFileName(entry.FullName));
                                    if (!File.Exists(dest)) entry.ExtractToFile(dest, true);
                                }
                            }
                        }
                    }
                    catch { }
                }

                // 账户级隔离：每个账户独立的 saves/mods/config，游戏文件仍全局共享
                string gameDirToUse = PathManager.GetCurrentAccountGameDir(version);
                Directory.CreateDirectory(gameDirToUse);
                EnsureChineseLanguage(gameDirToUse);
                logCallback($"[隔离] 当前账户存档目录: {gameDirToUse}");

                // 【间隔清理本地缓存】按设置里的间隔判断是否执行（版本列表/加载器分析/模组光影缓存）
                try
                {
                    if (ConfigUpdateService.ShouldRunNow())
                        ConfigUpdateService.ClearCaches(logCallback);
                }
                catch (Exception ex) { logCallback("[缓存更新] 跳过（" + ex.Message + "）"); }

                string skinPath = AccountService.CurrentAccount.SkinPath;
                string capePath = AccountService.CurrentAccount.CapePath;
                bool hasCustomSkin = !string.IsNullOrEmpty(skinPath) && File.Exists(skinPath);
                bool hasCustomCape = !string.IsNullOrEmpty(capePath) && File.Exists(capePath);

                if (hasCustomSkin || hasCustomCape)
                {
                    // 【统一换肤包方案】所有支持资源包的版本(1.19.3+)一律用内置换肤资源包，
                    // 不再下载 CustomSkinLoader 等换肤模组（用户要求）。含 fabric/forge 等 mod 实例。
                    if (SkinResourcePackService.UseResourcePack(version))
                    {
                        SkinResourcePackService.EnsurePack(gameDirToUse, version,
                            skinPath, capePath, logCallback);
                        CleanupLegacySkinConfig(gameDirToUse);
                    }
                    else
                    {
                        // ≤1.19.2 + 原版：替换 JAR 贴图；披风通过合并 UV 生成 widened 皮肤
                        string mergedSkinPath = Path.Combine(PathManager.SkinsCacheDir, "merged_vanilla_skin.png");
                        if (hasCustomCape && hasCustomSkin)
                        {
                            // 低版本原版无披风机制：把披风 UV 合并进皮肤图的扩展区域
                            string uvMerged = await SkinService.MergeCapeIntoSkinAsync(skinPath, capePath,
                                Path.Combine(PathManager.SkinsCacheDir, "uv_merged_skin.png")).ConfigureAwait(false);
                            if (!string.IsNullOrEmpty(uvMerged))
                            {
                                await SkinService.GenerateGameSkinAsync(uvMerged, mergedSkinPath).ConfigureAwait(false);
                                logCallback?.Invoke("[披风] 披风 UV 已合并进皮肤（低版本原版方案）");
                            }
                            else
                                await SkinService.GenerateGameSkinAsync(skinPath, mergedSkinPath).ConfigureAwait(false);
                        }
                        else if (hasCustomSkin)
                            await SkinService.GenerateGameSkinAsync(skinPath, mergedSkinPath).ConfigureAwait(false);
                        else
                            File.Copy(capePath, mergedSkinPath, true); // 极端情况：只有披风没皮肤
                        PatchVanillaJar(jarPath, mergedSkinPath, logCallback);
                    }
                }

                modsDir = Path.Combine(gameDirToUse, "mods");
                modsDirDisabled = Path.Combine(gameDirToUse, "mods.disabled");
                if (disableMods && Directory.Exists(modsDir))
                {
                    try
                    {
                        if (Directory.Exists(modsDirDisabled)) Directory.Delete(modsDirDisabled, true);
                        Directory.Move(modsDir, modsDirDisabled);
                        modsMoved = true;
                        logCallback("[设置] 安全/纯净模式已开启，Mods 已临时禁用。");
                    }
                    catch (Exception ex) { logCallback("[警告] 禁用 Mods 失败: " + ex.Message); }
                }

                int maxMem = ConfigManager.Settings.MaxMemoryMB;
                if (maxMem < 1024) maxMem = 1024;

                string offlineUuid = GetOfflineUuid(playerName);

                // 正版账户用真实 token/uuid/user_type=msa；离线账户保持原样
                var acc = AccountService.CurrentAccount;
                bool isMicrosoft = acc.IsMicrosoft && !string.IsNullOrEmpty(acc.AccessToken);
                string authUuid = isMicrosoft ? acc.Uuid : offlineUuid;
                string accessToken = isMicrosoft ? acc.AccessToken : "0";
                string userType = isMicrosoft ? "msa" : "legacy";
                string clientId = isMicrosoft ? acc.Uuid : "0";

                var placeholders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    { "auth_player_name", playerName },
                    { "version_name", version },
                    { "game_directory", gameDirToUse },
                    { "assets_root", PathManager.AssetsDir },
                    { "assets_index_name", assetIndex },
                    { "auth_uuid", authUuid },
                    { "auth_access_token", accessToken },
                    { "auth_session", accessToken },
                    { "user_type", userType },
                    { "version_type", json["type"] is JToken typeToken ? typeToken.ToString() : "release" },
                    { "natives_directory", nativesDir },
                    { "launcher_name", "CraftGate" },
                    { "launcher_version", "1.0" },
                    { "classpath", classPath },
                    { "classpath_separator", ";" },
                    { "library_directory", PathManager.LibrariesDir },
                    { "primary_jar", jarPath },
                    { "clientid", clientId },
                    { "auth_xuid", "0" },
                    { "user_properties", "{}" },
                    { "game_assets", PathManager.AssetsDir },
                    { "resolution_width", "1280" },
                    { "resolution_height", "720" }
                };

                JObject jsonArgs = json["arguments"] as JObject;
                string jvmArgs = BuildJvmArguments(jsonArgs, placeholders);
                string legacyMcArgs = json["minecraftArguments"] is JToken mcArgsToken ? mcArgsToken.ToString() : null;
                string gameArgs = BuildGameArguments(jsonArgs, legacyMcArgs, placeholders);

                if (string.IsNullOrEmpty(gameArgs))
                {
                    gameArgs = $"--username {playerName} --version {version} --gameDir \"{gameDirToUse}\" --assetsDir \"{PathManager.AssetsDir}\" --assetIndex {assetIndex} --uuid {authUuid} --accessToken {accessToken} --userType {userType}";
                }

                var sb = new StringBuilder();
                sb.Append("-Xmx").Append(maxMem).Append("m -Xms1024m ");
                sb.Append("-Djava.library.path=\"").Append(nativesDir).Append("\" ");
                sb.Append("-Djava.io.tmpdir=\"").Append(nativesDir).Append("\" ");
                sb.Append("-Dfile.encoding=UTF-8 -Dstdout.encoding=UTF-8 -Dstderr.encoding=UTF-8 ");

                if (!string.IsNullOrEmpty(jvmArgs)) sb.Append(jvmArgs).Append(' ');
                sb.Append("-cp \"").Append(classPath).Append("\" ");
                sb.Append(mainClass).Append(' ');
                sb.Append(gameArgs);
                if (!string.IsNullOrEmpty(additionalArgs)) sb.Append(' ').Append(additionalArgs);

                string arguments = sb.ToString();
                logCallback("[调试] 完整启动命令: \n" + actualJavaPath + " " + arguments);

                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = actualJavaPath, // 👈 使用自动匹配的 Java 路径
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = gameDirToUse,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                Process process = new Process { StartInfo = psi };
                // 【启动器自维护游戏日志】Fabric早期崩溃(如依赖解析失败)不会写crash-reports/latest.log，
                // 但输出流里有Fix:行——把它写一份到 logs/launcher-latest.log 供崩溃自动修复分析。
                string launcherLogPath = Path.Combine(gameDirToUse, "logs", "launcher-latest.log");
                try { Directory.CreateDirectory(Path.GetDirectoryName(launcherLogPath)); File.WriteAllText(launcherLogPath, ""); } catch { }
                Action<string> appendGameLog = line =>
                {
                    try { File.AppendAllText(launcherLogPath, DateTime.Now.ToString("HH:mm:ss") + " " + line + "\n"); } catch { }
                };
                process.OutputDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data)) { appendGameLog(e.Data); logCallback("[游戏] " + e.Data); }
                };
                process.ErrorDataReceived += (s, e) =>
                {
                    if (!string.IsNullOrEmpty(e.Data)) { appendGameLog(e.Data); logCallback("[游戏异常] " + e.Data); }
                };

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                logCallback("[成功] 游戏已启动！PID: " + process.Id);

                bool capturedModsMoved = modsMoved;
                string capturedModsDir = modsDir;
                string capturedModsDisabled = modsDirDisabled;

                _ = Task.Run(() =>
                {
                    try { process.WaitForExit(); }
                    catch { }
                    finally
                    {
                        if (capturedModsMoved && Directory.Exists(capturedModsDisabled))
                        {
                            try
                            {
                                if (Directory.Exists(capturedModsDir)) Directory.Delete(capturedModsDir, true);
                                Directory.Move(capturedModsDisabled, capturedModsDir);
                                logCallback("[设置] 游戏退出，Mods 已恢复。");
                            }
                            catch { }
                        }
                        int exitCode = -1;
                        try { exitCode = process.ExitCode; } catch { }
                        process.Dispose();
                        onGameExit?.Invoke(exitCode);
                    }
                });

                return true;
            }
            catch (Exception ex)
            {
                if (modsMoved && Directory.Exists(modsDirDisabled))
                {
                    try
                    {
                        if (Directory.Exists(modsDir)) Directory.Delete(modsDir, true);
                        Directory.Move(modsDirDisabled, modsDir);
                    }
                    catch { }
                }
                logCallback("[错误] 启动游戏失败: " + ex.Message);
                return false;
            }
        }

        private static string BuildJvmArguments(JObject args, Dictionary<string, string> placeholders)
        {
            JArray arr = args?["jvm"] as JArray;
            if (arr == null) return "";
            var parts = new List<string>();
            for (int i = 0; i < arr.Count; i++)
            {
                // 一个 token 可能展开成多个参数（规则 value 是数组时），必须逐个处理
                var tokens = EvaluateArgumentTokens(arr[i], placeholders);
                if (tokens.Count == 0) continue;
                // -cp / -classpath 后面的 ${classpath} 是单独一个参数，跳过这对
                if (tokens[0] == "-cp" || tokens[0] == "-classpath") { i++; continue; }
                foreach (string raw in tokens)
                {
                    if (raw.StartsWith("-Djava.library.path") || raw.StartsWith("-Djava.io.tmpdir")
                        || raw.StartsWith("-Xmx") || raw.StartsWith("-Xms")) continue;
                    parts.Add(QuoteArgument(raw));
                }
            }
            return string.Join(" ", parts);
        }

        private static string BuildGameArguments(JObject args, string legacyMcArgs, Dictionary<string, string> placeholders)
        {
            JArray arr = args?["game"] as JArray;
            if (arr != null)
            {
                var parts = new List<string>();
                foreach (var token in arr)
                {
                    foreach (string raw in EvaluateArgumentTokens(token, placeholders))
                        parts.Add(QuoteArgument(raw));
                }
                return string.Join(" ", parts);
            }
            if (!string.IsNullOrEmpty(legacyMcArgs))
            {
                // 【2026-12-15修复#11】老版本(≤1.12.2)用 minecraftArguments 字符串，
                // 之前只做占位符替换不逐参数加引号 → --gameDir 含空格路径被拆成多个参数 → 启动失败。
                // 先展开占位符，再按 "--key value" 结构逐参数 QuoteArgument。
                string expanded = ReplacePlaceholders(legacyMcArgs, placeholders);
                var legacyParts = new List<string>();
                // 匹配 "--key" 后跟的值（值可能含空格，取到下一个 "--" 之前）
                var m = System.Text.RegularExpressions.Regex.Match(expanded, @"(?:^|\s)(--\S+)(?:\s+(.*?))?(?=\s+--|$)");
                while (m.Success)
                {
                    legacyParts.Add(m.Groups[1].Value); // --key
                    string val = m.Groups[2].Value.Trim();
                    if (!string.IsNullOrEmpty(val)) legacyParts.Add(QuoteArgument(val));
                    m = m.NextMatch();
                }
                return legacyParts.Count > 0 ? string.Join(" ", legacyParts) : expanded;
            }
            return null;
        }

        /// <summary>把一个 JSON 参数 token 展开成多个独立参数（规则 value 为数组时逐个返回，绝不 Join）。</summary>
        private static List<string> EvaluateArgumentTokens(JToken token, Dictionary<string, string> placeholders)
        {
            var result = new List<string>();
            if (token == null) return result;
            if (token.Type == JTokenType.String)
            {
                result.Add(ReplacePlaceholders(token.ToString(), placeholders));
                return result;
            }
            if (token.Type == JTokenType.Object)
            {
                JToken rules = token["rules"];
                // 【2026-12-16修复】jvm/game 参数默认不启用(false)，只有明确 allow 当前平台才加入，
                // 否则 allow-osx 的 -XstartOnFirstThread 会被错误加到 Windows 命令。
                if (rules != null && !CheckRulesAllowed(rules, defaultAllowed: false)) return result;
                JToken value = token["value"];
                if (value == null) return result;
                if (value.Type == JTokenType.String) result.Add(ReplacePlaceholders(value.ToString(), placeholders));
                else if (value.Type == JTokenType.Array)
                    foreach (var v in value) result.Add(ReplacePlaceholders(v.ToString(), placeholders));
            }
            return result;
        }

        /// <summary>对一个已经确定的"单个参数"加引号：含空格才加，且保留参数边界。</summary>
        private static string QuoteArgument(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            if (s.StartsWith("\"") && s.EndsWith("\"")) return s; // 已加引号
            if (s.IndexOf(' ') >= 0) return "\"" + s.Replace("\"", "\\\"") + "\"";
            return s;
        }

        private static string ReplacePlaceholders(string s, Dictionary<string, string> map)
        {
            if (string.IsNullOrEmpty(s)) return s;
            foreach (var kv in map)
            {
                // 占位符值不再内层加引号，统一由 QuoteArgument 在参数级别加，避免 -Dkey="a b" 式错误
                s = s.Replace("${" + kv.Key + "}", kv.Value ?? "");
            }
            return s;
        }

        private static string QuoteIfNeeded(string v)
        {
            if (string.IsNullOrEmpty(v)) return v;
            if (v.IndexOf(' ') >= 0 && !v.StartsWith("\"")) return "\"" + v + "\"";
            return v;
        }

        private static string DeriveLibraryPath(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            string[] parts = name.Split(':');
            if (parts.Length < 3) return null;
            string group = parts[0].Replace('.', '\\');
            string artifact = parts[1];
            string ver = parts[2];
            string classifier = parts.Length >= 4 ? "-" + parts[3] : "";
            return Path.Combine(group, artifact, ver, artifact + "-" + ver + classifier + ".jar");
        }

        /// <summary>
        /// 判断 Mojang rules 是否适用于当前平台。
        /// 【2026-12-16 修复回归】库(libraries)与 jvm/game 参数语义不同，必须区分默认值：
        /// - 库：defaultAllowed=true，无规则/规则的os不匹配Windows时默认加载（否则缺库）；
        /// - jvm/game参数：defaultAllowed=false，只有明确 allow 当前平台才启用，
        ///   否则 "-XstartOnFirstThread"(allow osx) 会被错误加到 Windows 启动命令导致JVM拒绝启动。
        /// </summary>
        private static bool CheckRulesAllowed(JToken rules, bool defaultAllowed = true)
        {
            bool allowed = defaultAllowed;
            bool is64 = System.Environment.Is64BitProcess;
            string currentArch = is64 ? "x64" : "x86";
            foreach (var rule in rules)
            {
                string action = rule["action"] is JToken actionToken ? actionToken.ToString() : null;
                string osName = (rule["os"] is JToken osToken && osToken["name"] is JToken osNameToken) ? osNameToken.ToString() : null;
                string osArch = (rule["os"] is JToken osTok2 && osTok2["arch"] is JToken archTok) ? archTok.ToString() : null;
                if (rule["features"] != null) continue;
                // os.name 不符合 → 跳过该规则（不是否定，是不适用）
                if (osName != null && osName != "windows") continue;
                // os.arch 不符合 → 跳过该规则
                if (osArch != null && osArch != currentArch) continue;
                if (action == "allow") allowed = true;
                else if (action == "disallow") allowed = false;
            }
            return allowed;
        }
    }
}