using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CraftGate.Services;
using Newtonsoft.Json.Linq;

namespace CraftGate.Core.Game
{
    /// <summary>
    /// 加载器安装器（2026-12-12 重构）：
    /// - 所有加载器生成的版本 JSON 都是【自包含】的（无 inheritsFrom 父模板），
    ///   原版内容在安装时就合并进去，取消版本隔离后也能独立启动。
    /// - Fabric/Quilt：官方 profile API 直接给 version json。
    /// - Forge/NeoForge/OptiFine：下 installer.jar → 解出 version.json + install_profile.json
    ///   → 下载依赖库 → 用 Java 跑 processors（二进制 patch）→ 生成加载器 client.jar。
    /// </summary>
    public static class LoaderInstaller
    {
        private static readonly HttpClient _client = CreateClient();
        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            c.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) CraftGate/1.0");
            return c;
        }

        // ==================== Fabric ====================
        public static async Task<string> InstallFabricAsync(string mcVersion, string loaderVersion, Action<string, double> progress)
        {
            string newVersionName = $"{mcVersion}-fabric-{loaderVersion}";
            try
            {
                progress?.Invoke("[Fabric] 正在获取加载器配置...", 0);
                string api = $"https://meta.fabricmc.net/v2/versions/loader/{mcVersion}/{loaderVersion}/profile/json";
                string json = await HttpService.GetStringCachedAsync(api);
                var profile = JObject.Parse(json);

                // 下载 profile 里的库，然后生成自包含 JSON
                await DownloadProfileLibrariesAsync(profile, "Fabric", progress, 5, 85);
                SelfContainedJsonBuilder.Build(newVersionName, mcVersion, profile);
                progress?.Invoke($"[Fabric] {newVersionName} 安装完成！", 100);
                return newVersionName;
            }
            catch (Exception ex)
            {
                progress?.Invoke($"[错误] Fabric 安装失败: {ex.Message}", 0);
                return null;
            }
        }

        // ==================== Quilt ====================
        public static async Task<string> InstallQuiltAsync(string mcVersion, string loaderVersion, Action<string, double> progress)
        {
            string newVersionName = $"{mcVersion}-quilt-{loaderVersion}";
            try
            {
                progress?.Invoke("[Quilt] 正在获取加载器配置...", 0);
                // Quilt 和 Fabric 共用 meta 协议
                string api = $"https://meta.quiltmc.org/v3/versions/loader/{mcVersion}/{loaderVersion}/profile/json";
                string json = await HttpService.GetStringCachedAsync(api);
                var profile = JObject.Parse(json);

                await DownloadProfileLibrariesAsync(profile, "Quilt", progress, 5, 85);
                SelfContainedJsonBuilder.Build(newVersionName, mcVersion, profile);
                progress?.Invoke($"[Quilt] {newVersionName} 安装完成！", 100);
                return newVersionName;
            }
            catch (Exception ex)
            {
                progress?.Invoke($"[错误] Quilt 安装失败: {ex.Message}", 0);
                return null;
            }
        }

        // ==================== Forge ====================
        /// <param name="loaderVersion">形如 52.1.20 或 1.21.1-52.1.20</param>
        public static async Task<string> InstallForgeAsync(string mcVersion, string loaderVersion, Action<string, double> progress)
        {
            string v = StripMcPrefix(loaderVersion);
            string fullLoader = $"{mcVersion}-{v}";
            string newVersionName = $"{mcVersion}-forge-{v}";
            try
            {
                // 国内优先 BMCLAPI 镜像，官方源兜底（PCL 同款）
                string url = $"https://bmclapi2.bangbang93.com/maven/net/minecraftforge/forge/{fullLoader}/forge-{fullLoader}-installer.jar";
                return await InstallByRunningInstallerAsync(newVersionName, mcVersion, url, "Forge", progress, isForgelike: true);
            }
            catch (Exception ex)
            {
                progress?.Invoke($"[错误] Forge 安装失败: {ex.Message}", 0);
                return null;
            }
        }

        // ==================== NeoForge ====================
        public static async Task<string> InstallNeoForgeAsync(string mcVersion, string loaderVersion, Action<string, double> progress)
        {
            string v = StripMcPrefix(loaderVersion);
            string newVersionName = $"{mcVersion}-neoforge-{v}";
            try
            {
                string installerUrl;
                if (mcVersion == "1.20.1")
                {
                    // 旧版：net.neoforged:forge:1.20.1-{v}
                    installerUrl = $"https://bmclapi2.bangbang93.com/maven/net/neoforged/forge/1.20.1-{v}/forge-1.20.1-{v}-installer.jar";
                }
                else
                {
                    // 新版 1.20.2+：net.neoforged:neoforge:{v}（v 已经是 21.1.268 格式，去掉了 1. 前缀）
                    installerUrl = $"https://bmclapi2.bangbang93.com/maven/net/neoforged/neoforge/{v}/neoforge-{v}-installer.jar";
                }
                return await InstallByRunningInstallerAsync(newVersionName, mcVersion, installerUrl, "NeoForge", progress, isForgelike: true);
            }
            catch (Exception ex)
            {
                progress?.Invoke($"[错误] NeoForge 安装失败: {ex.Message}", 0);
                return null;
            }
        }

        // ==================== OptiFine ====================
        /// <param name="loaderVersion">显示版本（如 HD_U_J1）</param>
        /// <param name="fileName">BMCLAPI 返回的文件名（如 OptiFine_1.21.1_HD_U_J1.jar）</param>
        public static async Task<string> InstallOptiFineAsync(string mcVersion, string loaderVersion, string fileName, Action<string, double> progress)
        {
            string cleanVer = loaderVersion.Replace(" ", "").Replace("(", "").Replace(")", "");
            string newVersionName = $"{mcVersion}-optifine-{cleanVer}";
            try
            {
                // 【2026-12-13 修正】BMCLAPI OptiFine 下载路径是 /optifine/{mc}/{type}/{patch}，
                // 不是 /optifine/{mc}/{fileName}。从 fileName 解析：OptiFine_1.21.1_HD_U_J1.jar → HD_U / J1
                string url = BuildOptiFineUrl(mcVersion, fileName, loaderVersion);
                return await InstallByRunningInstallerAsync(newVersionName, mcVersion, url, "OptiFine", progress, isForgelike: false);
            }
            catch (Exception ex)
            {
                progress?.Invoke($"[错误] OptiFine 安装失败: {ex.Message}", 0);
                return null;
            }
        }

        /// <summary>从文件名/显示名构造 BMCLAPI 的 OptiFine 下载 URL：/optifine/{mc}/{type}/{patch}</summary>
        private static string BuildOptiFineUrl(string mcVersion, string fileName, string display)
        {
            string name = fileName;
            if (string.IsNullOrEmpty(name)) name = display;
            name = Path.GetFileNameWithoutExtension(name); // OptiFine_1.21.1_HD_U_J1
            if (name.StartsWith("preview_")) name = name.Substring("preview_".Length);
            // 去掉 "OptiFine_{mc}_" 前缀，剩下 HD_U_J1
            string prefix = "OptiFine_" + mcVersion + "_";
            string rest = name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? name.Substring(prefix.Length) : name;
            // HD_U_J1 → type=HD_U, patch=J1（最后一段是 patch）
            int last = rest.LastIndexOf('_');
            if (last <= 0) throw new Exception($"无法解析 OptiFine 版本: {name}");
            string type = rest.Substring(0, last);
            string patch = rest.Substring(last + 1);
            return $"https://bmclapi2.bangbang93.com/optifine/{mcVersion}/{type}/{patch}";
        }

        // ==================== 通用：下载官方 installer → 运行它 → 取生成的版本JSON → 自包含合并 ====================
        private static async Task<string> InstallByRunningInstallerAsync(
            string newVersionName, string mcVersion, string installerUrl, string label,
            Action<string, double> progress, bool isForgelike)
        {
            // 记录安装前已有的版本目录，装完对比找新增的
            string versionsRoot = PathManager.VersionsDir;
            var before = new HashSet<string>(
                Directory.Exists(versionsRoot) ? Directory.GetDirectories(versionsRoot).Select(Path.GetFileName) : Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            string tempDir = Path.Combine(PathManager.CacheDir, "LoaderInstaller", newVersionName + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            string installerJar = Path.Combine(tempDir, "installer.jar");

            progress?.Invoke($"[{label}] 正在下载安装器...", 5);
            bool ok = await ModrinthService.DownloadFileAsync(installerUrl, tempDir, "installer.jar", null, null);
            if (!ok || !File.Exists(installerJar) || new FileInfo(installerJar).Length < 64 * 1024)
                throw new Exception("安装器下载失败（网络问题或版本不存在）");

            progress?.Invoke($"[{label}] 正在安装（installer 自动完成全部补丁）...", 15);
            // installer 要求 gameDir 有 launcher_profiles.json，否则报 "there is no minecraft launcher profile"
            InstallerRunner.EnsureLauncherProfiles(PathManager.GameDir, mcVersion);
            // Forge/NeoForge：预下载 installer 依赖（它的官方镜像国内连不上，预先下好让它跳过联网）
            if (isForgelike) await InstallerRunner.PrewarmLibrariesAsync(installerJar, label, progress);
            bool ran = isForgelike
                ? await InstallerRunner.RunForgelikeInstallerAsync(installerJar, PathManager.GameDir, (m, p) => progress?.Invoke(m, 15 + p * 0.6))
                : await InstallerRunner.RunOptiFineInstallerAsync(installerJar, PathManager.GameDir, (m, p) => progress?.Invoke(m, 15 + p * 0.6));
            if (!ran) throw new Exception("安装器运行失败");

            progress?.Invoke($"[{label}] 正在整理版本文件...", 80);

            // 找出新增的版本目录（installer 生成的），取里面的 JSON
            var after = Directory.Exists(versionsRoot) ? Directory.GetDirectories(versionsRoot).Select(Path.GetFileName) : Enumerable.Empty<string>();
            var added = after.Where(n => !before.Contains(n)).ToList();

            // 优先找名字含 loader 标识的目录
            string keyword = label.ToLowerInvariant();
            string genDirName = added.FirstOrDefault(n => n.ToLowerInvariant().Contains(keyword))
                                ?? added.FirstOrDefault();
            if (string.IsNullOrEmpty(genDirName))
                throw new Exception("安装器未生成版本文件（请检查是否选择了正确的 MC 版本）");

            string genDir = Path.Combine(versionsRoot, genDirName);
            string genJson = Path.Combine(genDir, genDirName + ".json");
            if (!File.Exists(genJson))
                genJson = Directory.GetFiles(genDir, "*.json").FirstOrDefault();
            if (string.IsNullOrEmpty(genJson) || !File.Exists(genJson))
                throw new Exception("安装器生成的版本 JSON 不存在");

            var profile = JObject.Parse(File.ReadAllText(genJson));

            // installer 生成的 JSON 带 inheritsFrom，内容是加载器 profile；
            // 下载它声明的 libraries，再交给 SelfContainedJsonBuilder 合并成自包含（无父模板）
            await DownloadProfileLibrariesAsync(profile, label, progress, 82, 90);

            // installer 生成的 jar（patch 后的 client.jar）复制到目标版本目录
            string targetDir = PathManager.GetVersionDir(newVersionName);
            Directory.CreateDirectory(targetDir);
            string targetJar = Path.Combine(targetDir, newVersionName + ".jar");
            string genJar = Path.Combine(genDir, genDirName + ".jar");
            if (!File.Exists(targetJar) && File.Exists(genJar))
                File.Copy(genJar, targetJar, true);

            // SelfContainedJsonBuilder 会把 jar 复制进目标目录（若上面已复制魔改jar则不覆盖）并写自包含 JSON
            SelfContainedJsonBuilder.Build(newVersionName, mcVersion, profile);

            // 清理 installer 临时生成的版本目录（内容已整合进目标版本）
            try { if (!string.Equals(genDir, targetDir, StringComparison.OrdinalIgnoreCase)) Directory.Delete(genDir, true); } catch { }
            try { Directory.Delete(tempDir, true); } catch { }

            progress?.Invoke($"[{label}] {newVersionName} 安装完成！", 100);
            return newVersionName;
        }

        // ==================== 通用：下载 profile 里的 libraries ====================
        private static async Task DownloadProfileLibrariesAsync(JObject profile, string label, Action<string, double> progress, double from, double to)
        {
            var libs = profile["libraries"] as JArray;
            if (libs == null || libs.Count == 0) return;
            int done = 0;
            foreach (var lib in libs)
            {
                string name = lib["name"]?.ToString();
                if (string.IsNullOrEmpty(name)) continue;

                // 规则判断：allow/os 不符的跳过（natives 只下 Windows）
                if (!LibraryAllowed(lib)) continue;

                string local = await MavenHelper.EnsureDownloaded(name, s => progress?.Invoke(s, from));
                done++;
                progress?.Invoke($"[{label}] 依赖库 {done}/{libs.Count}", from + (to - from) * done / libs.Count);

                // natives：解压到版本 natives 目录
                if (name.Contains(":natives-windows") && !string.IsNullOrEmpty(local) && File.Exists(local))
                {
                    try
                    {
                        string nativesDir = Path.Combine(PathManager.LibrariesDir, "natives");
                        Directory.CreateDirectory(nativesDir);
                        using (var zip = ZipFile.OpenRead(local))
                            foreach (var e in zip.Entries)
                            {
                                if (string.IsNullOrEmpty(e.Name)) continue;
                                string dst = Path.Combine(nativesDir, e.Name);
                                if (File.Exists(dst)) continue;
                                e.ExtractToFile(dst, true);
                            }
                    }
                    catch { }
                }
            }
        }

        private static bool LibraryAllowed(JToken lib)
        {
            var rules = lib["rules"] as JArray;
            if (rules == null) return true;
            bool allow = false;
            foreach (var r in rules)
            {
                string action = r["action"]?.ToString();
                JObject os = r["os"] as JObject;
                if (os != null)
                {
                    string osName = os["name"]?.ToString();
                    if (osName == "windows") { allow = action == "allow"; }
                    continue;
                }
                allow = action == "allow";
            }
            return allow;
        }

        // ==================== 工具 ====================
        private static string NormalizeForgeVersion(string mcVersion, string loaderVersion)
        {
            string v = StripMcPrefix(loaderVersion);
            return v.Contains("-") ? v : $"{mcVersion}-{v}";
        }

        private static string StripMcPrefix(string v)
        {
            if (string.IsNullOrEmpty(v)) return v;
            // 形如 1.20.1-47.2.0 → 47.2.0（带连字符）
            var m = Regex.Match(v, @"^\d+\.\d+(\.\d+)?-(.+)$");
            if (m.Success) return m.Groups[2].Value;
            // 【2026-12-13 修复】NeoForge 新版显示号是 "1.21.1.268"（LoaderApiService 用 "1."+v 拼的），
            // 实际 maven 版本号是 "21.1.268"（去掉开头 1.）。旧代码不匹配→URL拼成 1.21.1.268→404 下载失败。
            // 四段纯数字且以 1. 开头 → 去掉第一段
            var m2 = Regex.Match(v, @"^1\.(\d+\.\d+\.\d+)$");
            if (m2.Success) return m2.Groups[1].Value;
            return v;
        }
    }
}
