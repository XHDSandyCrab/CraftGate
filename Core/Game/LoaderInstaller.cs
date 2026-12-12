using System;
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
        /// <param name="loaderVersion">形如 47.2.0（不含mc版本前缀）或 1.20.1-47.2.0</param>
        public static async Task<string> InstallForgeAsync(string mcVersion, string loaderVersion, Action<string, double> progress)
        {
            string fullLoader = NormalizeForgeVersion(mcVersion, loaderVersion);
            string newVersionName = $"{mcVersion}-forge-{StripMcPrefix(loaderVersion)}";
            try
            {
                string installerUrl = $"https://maven.minecraftforge.net/net/minecraftforge/forge/{fullLoader}/forge-{fullLoader}-installer.jar";
                return await InstallFromInstallerAsync(newVersionName, mcVersion, installerUrl, "Forge", progress);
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
            string newVersionName = $"{mcVersion}-neoforge-{StripMcPrefix(loaderVersion)}";
            try
            {
                string installerUrl;
                // 1.20.1 用旧坐标 net.neoforged:forge；1.20.2+ 用 net.neoforged:neoforge
                if (mcVersion == "1.20.1")
                {
                    string v = StripMcPrefix(loaderVersion);
                    installerUrl = $"https://maven.neoforged.net/releases/net/neoforged/forge/1.20.1-{v}/forge-1.20.1-{v}-installer.jar";
                }
                else
                {
                    string v = StripMcPrefix(loaderVersion); // 如 21.1.176
                    installerUrl = $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{v}/neoforge-{v}-installer.jar";
                }
                return await InstallFromInstallerAsync(newVersionName, mcVersion, installerUrl, "NeoForge", progress);
            }
            catch (Exception ex)
            {
                progress?.Invoke($"[错误] NeoForge 安装失败: {ex.Message}", 0);
                return null;
            }
        }

        // ==================== OptiFine ====================
        /// <param name="loaderVersion">显示版本（如 HD_U_I7），extra 存 jar 文件名</param>
        public static async Task<string> InstallOptiFineAsync(string mcVersion, string loaderVersion, string fileName, Action<string, double> progress)
        {
            string newVersionName = $"{mcVersion}-optifine-{loaderVersion.Replace(" ", "").Replace("(", "").Replace(")", "")}";
            try
            {
                // BMCLAPI 的 optifine 列表给出 filename，用 BMCLAPI 下载 installer
                string url;
                if (!string.IsNullOrEmpty(fileName))
                    url = $"https://bmclapi2.bangbang93.com/optifine/{mcVersion}/{fileName}";
                else
                    throw new Exception("缺少 OptiFine 安装文件名");

                return await InstallFromInstallerAsync(newVersionName, mcVersion, url, "OptiFine", progress);
            }
            catch (Exception ex)
            {
                progress?.Invoke($"[错误] OptiFine 安装失败: {ex.Message}", 0);
                return null;
            }
        }

        // ==================== 通用 installer.jar 安装（Forge/NeoForge/OptiFine） ====================
        private static async Task<string> InstallFromInstallerAsync(
            string newVersionName, string mcVersion, string installerUrl, string label, Action<string, double> progress)
        {
            string tempDir = Path.Combine(PathManager.CacheDir, "LoaderInstaller", newVersionName + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            string installerJar = Path.Combine(tempDir, "installer.jar");

            progress?.Invoke($"[{label}] 正在下载安装器...", 0);
            bool ok = await ModrinthService.DownloadFileAsync(installerUrl, tempDir, "installer.jar", null, null);
            if (!ok || !File.Exists(installerJar))
                throw new Exception("安装器下载失败（可能是网络或版本不存在）");

            progress?.Invoke($"[{label}] 正在解包安装器...", 3);
            ZipFile.ExtractToDirectory(installerJar, tempDir);

            // version.json：加载器的版本 profile（要合并进自包含JSON）
            string versionJsonPath = Path.Combine(tempDir, "version.json");
            if (!File.Exists(versionJsonPath))
                throw new Exception("安装器里缺少 version.json");
            var profile = JObject.Parse(File.ReadAllText(versionJsonPath));

            // install_profile.json：processors 定义
            string installProfilePath = Path.Combine(tempDir, "install_profile.json");
            JObject installProfile = File.Exists(installProfilePath) ? JObject.Parse(File.ReadAllText(installProfilePath)) : null;

            // 1. 下载 version.json 里的 libraries 到共享库目录
            await DownloadProfileLibrariesAsync(profile, label, progress, 8, 35);

            // 2. 跑 processors（二进制patch生成加载器client.jar）
            if (installProfile != null)
            {
                progress?.Invoke($"[{label}] 正在应用加载器补丁（可能需要几分钟）...", 40);
                bool procOk = await InstallerProcessorRunner.RunProcessorsAsync(
                    installProfile, installerJar, mcVersion, PathManager.VersionsDir,
                    (m, p) => progress?.Invoke(m, 40 + p * 0.5));
                if (!procOk)
                    throw new Exception("加载器补丁应用失败");
            }

            // 3. 生成自包含版本JSON（无inheritsFrom）
            // 如果 processor 生成了加载器自己的 client.jar（version.json 的 downloads.client 或 data 里的 OUTPUT），
            // jar 字段应指向新版本；否则指向原版共享 jar。
            string jarFrom = mcVersion;
            string loaderJar = Path.Combine(PathManager.VersionsDir, newVersionName, newVersionName + ".jar");
            if (File.Exists(loaderJar)) jarFrom = newVersionName;

            SelfContainedJsonBuilder.Build(newVersionName, mcVersion, profile, jarFrom);

            // 4. 把 install_profile.json 里 data 声明的输出文件（如 lzma patch生成的.jar）复制到版本目录
            CopyProcessorOutputs(installProfile, tempDir, newVersionName, installerJar);

            progress?.Invoke($"[{label}] {newVersionName} 安装完成！", 100);
            return newVersionName;
        }

        /// <summary>把 processor 产出（data 里 {OUTPUT} 指向的文件）拷到版本目录，供启动 classpath 使用</summary>
        private static void CopyProcessorOutputs(JObject installProfile, string tempDir, string newVersionName, string installerJar)
        {
            try
            {
                var data = installProfile?["data"] as JObject;
                if (data == null) return;
                string versionDir = Path.Combine(PathManager.VersionsDir, newVersionName);
                Directory.CreateDirectory(versionDir);
                foreach (var prop in data.Properties())
                {
                    string key = prop.Name;
                    if (!key.Contains("OUTPUT") && !key.Contains("CLIENT")) continue;
                    JToken v = (prop.Value as JObject)?["client"] ?? prop.Value;
                    string path = v?.ToString();
                    if (string.IsNullOrEmpty(path) || path.StartsWith("[")) continue; // maven坐标产物已在libraries
                    if (path.StartsWith("/data/") || path.StartsWith("data/"))
                        path = Path.Combine(tempDir, path.TrimStart('/'));
                    if (File.Exists(path))
                        File.Copy(path, Path.Combine(versionDir, Path.GetFileName(path)), true);
                }
            }
            catch { }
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
            // 形如 1.20.1-47.2.0 → 47.2.0；21.1.176 保持
            var m = Regex.Match(v, @"^\d+\.\d+(\.\d+)?-(.+)$");
            return m.Success ? m.Groups[2].Value : v;
        }
    }
}
