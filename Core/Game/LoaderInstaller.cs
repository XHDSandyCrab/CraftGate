using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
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
                return await InstallOptiFineViaInstallerAsync(newVersionName, mcVersion, url, loaderVersion, progress);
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

        // ==================== OptiFine 专用：跑 optifine.Installer（它自己 patch 原版 jar）→ 自包含合并 ====================
        /// <summary>
        /// OptiFine 的 installer.jar 跟 Forge/NeoForge 完全不同：里面没有 install_profile.json，
        /// 而是 optifine.Installer 主类直接对原版 jar 做 xdelta 补丁。所以走独立流程：
        /// ①下 installer ②java -cp installer.jar optifine.Installer（带 APPDATA 环境变量定位 .minecraft）
        /// ③它生成 versions/{mc}-OptiFine_xxx 目录（带 inheritsFrom + patched jar）
        /// ④用 SelfContainedJsonBuilder 合并成自包含版本。
        /// </summary>
        private static async Task<string> InstallOptiFineViaInstallerAsync(
            string newVersionName, string mcVersion, string url, string loaderVersion, Action<string, double> progress)
        {
            string versionsRoot = PathManager.VersionsDir;
            var before = new HashSet<string>(
                Directory.Exists(versionsRoot) ? Directory.GetDirectories(versionsRoot).Select(Path.GetFileName) : Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            string tempDir = Path.Combine(PathManager.CacheDir, "LoaderInstaller", newVersionName + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            string installerJar = Path.Combine(tempDir, "installer.jar");

            progress?.Invoke("[OptiFine] 正在下载安装器...", 5);
            bool ok = await ModrinthService.DownloadFileAsync(url, tempDir, "installer.jar", null, "模组加载器");
            if (!ok || !File.Exists(installerJar) || new FileInfo(installerJar).Length < 32 * 1024)
                throw new Exception("OptiFine 安装器下载失败（网络问题或版本不存在）");

            progress?.Invoke("[OptiFine] 正在安装（对原版 jar 打补丁）...", 20);
            // 【2026-12-14】OptiFine installer 启动时要读 .minecraft/launcher_profiles.json，
            // 没有就弹 "File not found: ...\launcher_profiles.json"。先创建一个最小的。
            InstallerRunner.EnsureLauncherProfiles(PathManager.GameDir, mcVersion);
            bool ran = await InstallerRunner.RunOptiFineInstallerAsync(installerJar, PathManager.GameDir,
                (m, p) => progress?.Invoke(m, 20 + p * 0.5));
            if (!ran) throw new Exception("OptiFine 安装器运行失败");

            progress?.Invoke("[OptiFine] 正在整理版本文件...", 75);
            // 找新增的版本目录（名字含 OptiFine）
            var after = Directory.Exists(versionsRoot) ? Directory.GetDirectories(versionsRoot).Select(Path.GetFileName) : Enumerable.Empty<string>();
            var added = after.Where(n => !before.Contains(n)).ToList();
            string genDirName = added.FirstOrDefault(n => n.IndexOf("optifine", StringComparison.OrdinalIgnoreCase) >= 0)
                                ?? added.FirstOrDefault();
            if (string.IsNullOrEmpty(genDirName))
                throw new Exception("OptiFine 安装器未生成版本文件");
            string genDir = Path.Combine(versionsRoot, genDirName);
            string genJson = Directory.GetFiles(genDir, "*.json").FirstOrDefault();
            if (string.IsNullOrEmpty(genJson)) throw new Exception("OptiFine 生成的版本 JSON 不存在");
            var profile = JObject.Parse(File.ReadAllText(genJson));

            // installer 生成的 json 带 inheritsFrom=mcVersion，用 SelfContainedJsonBuilder 合并成自包含
            await DownloadProfileLibrariesAsync(profile, "OptiFine", progress, 78, 85);

            // 复制 patched jar 到目标目录
            string targetDir = PathManager.GetVersionDir(newVersionName);
            Directory.CreateDirectory(targetDir);
            string targetJar = Path.Combine(targetDir, newVersionName + ".jar");
            string genJar = Path.Combine(genDir, genDirName + ".jar");
            if (File.Exists(genJar) && !File.Exists(targetJar))
                File.Copy(genJar, targetJar, true);

            SelfContainedJsonBuilder.Build(newVersionName, mcVersion, profile);

            // 清理 installer 生成的临时版本目录（已整合进目标版本）
            try { if (!string.Equals(genDir, targetDir, StringComparison.OrdinalIgnoreCase)) Directory.Delete(genDir, true); } catch { }
            try { Directory.Delete(tempDir, true); } catch { }

            progress?.Invoke($"[OptiFine] {newVersionName} 安装完成！", 100);
            return newVersionName;
        }

        // ==================== 通用：下 installer → 解 profile → 下 libraries(镜像) → 跑 processor(HMCL式) → 自包含合并 ====================
        private static async Task<string> InstallByRunningInstallerAsync(
            string newVersionName, string mcVersion, string installerUrl, string label,
            Action<string, double> progress, bool isForgelike)
        {
            string tempDir = Path.Combine(PathManager.CacheDir, "LoaderInstaller", newVersionName + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            string installerJar = Path.Combine(tempDir, "installer.jar");

            progress?.Invoke($"[{label}] 正在下载安装器...", 5);
            // 【2026-12-14】注册到 DownloadManager 显示进度——之前 category 传 null，
            // 下载详情窗口空空如也，用户以为卡死。category="模组加载器" 归到加载器分组。
            bool ok = await ModrinthService.DownloadFileAsync(installerUrl, tempDir, "installer.jar", null, "模组加载器");
            if (!ok || !File.Exists(installerJar) || new FileInfo(installerJar).Length < 32 * 1024)
                throw new Exception("安装器下载失败（网络问题或版本不存在）");

            // 1. 从 installer.jar 解出 install_profile.json 和 version.json
            progress?.Invoke($"[{label}] 正在解析安装配置...", 12);
            JObject installProfile;
            JObject launchProfile;
            using (var zip = ZipFile.OpenRead(installerJar))
            {
                var ipEntry = zip.GetEntry("install_profile.json")
                              ?? zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("install_profile.json"));
                if (ipEntry == null) throw new Exception("安装器缺少 install_profile.json");
                using (var r = new StreamReader(ipEntry.Open())) installProfile = JObject.Parse(r.ReadToEnd());

                // json 字段指向 installer 内的 version.json（如 /version.json）
                string jsonEntry = installProfile["json"]?.ToString()?.TrimStart('/') ?? "version.json";
                var vjEntry = zip.GetEntry(jsonEntry)
                              ?? zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("version.json"));
                if (vjEntry == null) throw new Exception("安装器缺少 version.json");
                using (var r = new StreamReader(vjEntry.Open())) launchProfile = JObject.Parse(r.ReadToEnd());
            }

            // 2. 【关键】下载 install_profile.libraries 全部依赖（走 BMCLAPI 镜像，自己控网络）
            progress?.Invoke($"[{label}] 正在下载加载器依赖库...", 18);
            await DownloadInstallProfileLibrariesAsync(installProfile, installerJar, label, progress, 18, 45);

            // 3. 【关键】下载 install_profile.path 指定的主 jar（部分 forge 版本），以及 data 里的输入型 maven 构件
            await DownloadDataInputsAsync(installProfile, label, progress, 45, 55);

            // 4. 跑 processors（HMCL 式，不依赖 installer 进程联网）
            progress?.Invoke($"[{label}] 正在应用加载器补丁（可能需要几分钟）...", 55);

            // 【2026-12-14】processor 阶段也注册到"下载详情"里显示进度——
            // 之前只有 toast 一闪而过，下载详情看不到在干什么。造一个任务项，开始时 AddTask 一次，
            // 之后只改 Progress/FileName（属性变更 WPF 自动 dispatch，不再动集合）。
            var procTask = new Models.FileDownloadTask
            {
                Url = "", SavePath = "", FileName = $"{label} 应用补丁", Category = "模组加载器", FileSize = -1, Status = "处理中"
            };
            DownloadManager.Instance.AddTask(procTask);
            int procCount = 0;
            bool procOk = await InstallerProcessorRunner.RunProcessorsAsync(
                installProfile, installerJar, mcVersion, PathManager.VersionsDir,
                (m, p) =>
                {
                    // m 形如 "[Processor] 运行 binarypatcher-1.3.4.jar ..."，提取动作显示
                    string shortMsg = m.StartsWith("[Processor]") ? m.Substring("[Processor]".Length).Trim() : m;
                    procTask.FileName = $"{label} · {shortMsg}";
                    procTask.Progress = p; // 属性setter会自动触发UI刷新
                    progress?.Invoke(m, 55 + p * 0.4);
                });
            procTask.Status = procOk ? "已完成" : "失败";
            if (procOk) procTask.Progress = 100;
            if (!procOk) throw new Exception("加载器补丁应用失败");

            // 5. 复制补丁产物到目标版本目录
            // 【2026-12-17 重大修复】两种 NeoForge 架构的版本 jar 完全不同：
            // - 老架构(1.20.2~1.21.x, BootstrapLauncher)：版本 jar 必须是【原版混淆 client.jar】(8269类)。
            //   PATCHED(net.neoforged:neoforge:x:client, 仅1613类)是增量补丁，绝不能当版本 jar，
            //   否则 MC 类不全→LoadingOverlay缺失/模块冲突。真正的MC本体srg.jar由FML的
            //   ProductionClientProvider从libraries自动加载，不必进JSON。
            // - 新架构(26.x, fml.startup.Client)：版本 jar 就是 PATCHED 完整jar，保持原逻辑。
            string targetDir = PathManager.GetVersionDir(newVersionName);
            Directory.CreateDirectory(targetDir);
            string targetJar = Path.Combine(targetDir, newVersionName + ".jar");
            var patchedCoord = (installProfile["data"]?["PATCHED"] as JObject)?["client"]?.ToString() ?? "";
            bool legacyArch = patchedCoord.Contains("net.neoforged:neoforge:") && patchedCoord.Contains(":client");
            if (legacyArch)
            {
                // 老架构：复制原版 client.jar（和 HMCL GameDownloadTask 一致）
                string vanillaJar = Path.Combine(PathManager.GetVersionDir(mcVersion), mcVersion + ".jar");
                if (File.Exists(vanillaJar))
                {
                    File.Copy(vanillaJar, targetJar, true);
                    progress?.Invoke($"[{label}] 使用原版客户端作为主 jar（NeoForge 老架构）", 55);
                }
                else
                    CopyPatchedJar(installProfile, targetJar); // 兜底
            }
            else
                CopyPatchedJar(installProfile, targetJar); // 新架构：PATCHED 作主 jar

            // 6. 【2026-12-14 NeoForge 关键】把 patched jar 作为 library 注入 JSON。
            // NeoForge 2.0 启动器(net.neoforged.fml.startup.Client → GameLocator)会在 classpath 里
            // 找一个名字含 "minecraft-client-patched" 的 jar；不在就报 "The patched Minecraft jar is missing"。
            // installer 的 version.json 里没有这个 library（PATCHED 只在 install_profile 的 data 里），
            // 所以我们要手动加进去，让 GameLauncher 把已生成的 patched jar 加入 classpath。
            InjectPatchedLibrary(installProfile, launchProfile);

            // 7. 自包含合并（无 inheritsFrom、jar 指向自己）
            SelfContainedJsonBuilder.Build(newVersionName, mcVersion, launchProfile);

            try { Directory.Delete(tempDir, true); } catch { }
            progress?.Invoke($"[{label}] {newVersionName} 安装完成！", 100);
            return newVersionName;
        }

        /// <summary>下载 install_profile.json 的 libraries（带 downloads.artifact 的走 path/url，无 artifact 的按 maven 坐标）</summary>
        private static async Task DownloadInstallProfileLibrariesAsync(
            JObject installProfile, string installerJar, string label, Action<string, double> progress, double from, double to)
        {
            var libs = installProfile["libraries"] as JArray;
            if (libs == null || libs.Count == 0) return;
            int done = 0;
            foreach (var lib in libs)
            {
                string name = lib["name"]?.ToString();
                if (string.IsNullOrEmpty(name)) continue;
                string coord = name.Split('@')[0];

                // 优先用 downloads.artifact 的 path（最准确，含 classifier）
                var art = lib["downloads"]?["artifact"];
                string local;
                if (art != null && art["path"] != null)
                {
                    string rel = art["path"].ToString();
                    local = Path.Combine(PathManager.LibrariesDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(local) || new FileInfo(local).Length == 0)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(local));
                        string url = "https://bmclapi2.bangbang93.com/maven/" + rel;
                        await TryDownload(url, local);
                    }
                    // natives-windows  classifier
                    var native = lib["downloads"]?["classifiers"]?["natives-windows"];
                    if (native != null && native["path"] != null)
                    {
                        string nrel = native["path"].ToString();
                        string nlocal = Path.Combine(PathManager.LibrariesDir, nrel.Replace('/', Path.DirectorySeparatorChar));
                        if (!File.Exists(nlocal) || new FileInfo(nlocal).Length == 0)
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(nlocal));
                            await TryDownload("https://bmclapi2.bangbang93.com/maven/" + nrel, nlocal);
                        }
                    }
                }
                else
                {
                    local = await MavenHelper.EnsureDownloaded(coord, s => progress?.Invoke(s, from));
                }

                // installer 内嵌的 maven/ 目录里有就直接复制（HMCL preExecute 做法，省下载）
                if (string.IsNullOrEmpty(local) || !File.Exists(local))
                {
                    try
                    {
                        var c = MavenHelper.Parse(coord);
                        if (c != null)
                        {
                            string embedded = "maven/" + c.RelativePath;
                            using (var zip = ZipFile.OpenRead(installerJar))
                            {
                                var e = zip.GetEntry(embedded);
                                if (e != null)
                                {
                                    local = MavenHelper.GetLocalPath(c);
                                    Directory.CreateDirectory(Path.GetDirectoryName(local));
                                    using (var src = e.Open()) using (var dst = File.Create(local)) src.CopyTo(dst);
                                }
                            }
                        }
                    }
                    catch { }
                }

                done++;
                if (done % 10 == 0) progress?.Invoke($"[{label}] 依赖库 {done}/{libs.Count}", from + (to - from) * done / libs.Count);
            }
        }

        /// <summary>下载 data 段里的"输入型"maven 构件（如 neoform@zip、mappings），输出型的跳过</summary>
        private static async Task DownloadDataInputsAsync(JObject installProfile, string label, Action<string, double> progress, double from, double to)
        {
            var data = installProfile["data"] as JObject;
            if (data == null) return;
            // 这些是 processor 的输入（不是输出），需要确保已下载
            string[] inputKeys = { "MAPPINGS", "MOJMAPS", "MERGED_MAPPINGS", "MCP_VERSION" };
            int i = 0;
            foreach (var key in inputKeys)
            {
                var val = (data[key] as JObject)?["client"] ?? data[key];
                string raw = val?.ToString()?.Trim() ?? "";
                if (raw.StartsWith("[") && raw.EndsWith("]"))
                {
                    var c = MavenHelper.Parse(raw);
                    if (c != null)
                    {
                        string local = MavenHelper.GetLocalPath(c);
                        if (!File.Exists(local) || new FileInfo(local).Length == 0)
                            await MavenHelper.EnsureDownloaded(raw, s => progress?.Invoke(s, from));
                    }
                }
                i++;
                progress?.Invoke($"[{label}] 检查输入构件 {i}/{inputKeys.Length}", from + (to - from) * i / inputKeys.Length);
            }
        }

        /// <summary>
        /// 带短超时 + 多镜像 fallback 的库下载（2026-12-14）。
        /// 之前用 ModrinthService.DownloadFileAsync（5分钟超时），单个库 URL 挂起会卡死整个安装流程+UI。
        /// 这里用独立 HttpClient（20秒超时），bmclapi2 失败自动回退官方源，绝不长时间挂起。
        /// </summary>
        private static readonly HttpClient _libClient = CreateLibClient();
        private static HttpClient CreateLibClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            c.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) CraftGate/1.0");
            return c;
        }

        private static async Task TryDownload(string url, string local)
        {
            if (File.Exists(local) && new FileInfo(local).Length > 0) return;
            try { Directory.CreateDirectory(Path.GetDirectoryName(local)); } catch { return; }

            // 构造候选 URL：bmclapi2 镜像 + 官方源（从传入 url 推出官方路径）
            var candidates = new List<string> { url };
            const string bmcl = "https://bmclapi2.bangbang93.com/maven/";
            if (url.StartsWith(bmcl, StringComparison.OrdinalIgnoreCase))
            {
                string rel = url.Substring(bmcl.Length);
                // 按坐标推官方源（forge/neoforged/minecraft 各自 maven）
                if (rel.StartsWith("net/minecraftforge/", StringComparison.OrdinalIgnoreCase))
                    candidates.Add("https://maven.minecraftforge.net/" + rel);
                else if (rel.StartsWith("net/neoforged/", StringComparison.OrdinalIgnoreCase))
                    candidates.Add("https://maven.neoforged.net/releases/" + rel);
                else if (rel.StartsWith("net/minecraft/", StringComparison.OrdinalIgnoreCase))
                    candidates.Add("https://libraries.minecraft.net/" + rel);
                // BMCLAPI 还有个 /maven/ 之外的 mirror 端点可试
                candidates.Add("https://bmclapi2.bangbang93.com/maven/" + rel);
            }

            foreach (var u in candidates.Distinct())
            {
                try
                {
                    using (var resp = await _libClient.GetAsync(u, HttpCompletionOption.ResponseHeadersRead))
                    {
                        if (!resp.IsSuccessStatusCode) continue;
                        using (var fs = new FileStream(local, FileMode.Create, FileAccess.Write, FileShare.None))
                        using (var s = await resp.Content.ReadAsStreamAsync())
                            await s.CopyToAsync(fs);
                        if (new FileInfo(local).Length > 0) return;
                    }
                }
                catch { try { if (File.Exists(local)) File.Delete(local); } catch { } }
            }
        }

        /// <summary>把 processor 产出的 patched jar（PATCHED 坐标）复制到目标路径</summary>
        private static void CopyPatchedJar(JObject installProfile, string targetJar)
        {
            try
            {
                var patched = (installProfile["data"]?["PATCHED"] as JObject)?["client"]?.ToString();
                if (string.IsNullOrEmpty(patched) || !patched.StartsWith("[")) return;
                var c = MavenHelper.Parse(patched);
                if (c == null) return;
                string src = MavenHelper.GetLocalPath(c);
                if (!string.IsNullOrEmpty(src) && File.Exists(src))
                {
                    File.Copy(src, targetJar, true);
                    // 【2026-12-15 修复】NeoForge 26.x binarypatcher 会把 dev 标记(net/neoforged/fml)
                    // 打进 SharedConstants.class → 启动器 detectProduction 判定为 DEV 环境 →
                    // 要求 jar manifest 有 Minecraft-Dists 属性，否则报
                    // "NeoForge dev environment Minecraft jar does not have a Minecraft-Dists attribute"。
                    // 反编译确认 supportsDistCleaning 只检查该 key 存在（containsKey），值随意。
                    // 给 patched jar 的 MANIFEST.MF 补上 Minecraft-Dists: client 即可。
                    EnsureMinecraftDistsAttribute(targetJar);
                }
            }
            catch { }
        }

        /// <summary>给 jar 的 MANIFEST.MF 加 Minecraft-Dists: client（若没有）。需重写 jar。</summary>
        private static void EnsureMinecraftDistsAttribute(string jarPath)
        {
            try
            {
                string tmp = jarPath + ".dists.tmp";
                using (var zin = ZipFile.OpenRead(jarPath))
                using (var zout = System.IO.Compression.ZipFile.Open(tmp, ZipArchiveMode.Create))
                {
                    foreach (var entry in zin.Entries)
                    {
                        var ne = zout.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                        using (var src = entry.Open())
                        using (var dst = ne.Open())
                        {
                            if (entry.FullName == "META-INF/MANIFEST.MF")
                            {
                                using (var reader = new StreamReader(src, Encoding.UTF8, true, 1024, true))
                                {
                                    string mf = reader.ReadToEnd();
                                    if (!mf.Contains("Minecraft-Dists"))
                                    {
                                        string nl = mf.Contains("\r\n") ? "\r\n" : "\n";
                                        var lines = mf.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
                                        int idx = lines.Count > 0 && lines[0].StartsWith("Manifest-Version") ? 1 : 0;
                                        lines.Insert(idx, "Minecraft-Dists: client");
                                        mf = string.Join(nl, lines);
                                    }
                                    var bytes = new UTF8Encoding(false).GetBytes(mf);
                                    dst.Write(bytes, 0, bytes.Length);
                                }
                            }
                            else src.CopyTo(dst);
                        }
                    }
                }
                File.Delete(jarPath);
                File.Move(tmp, jarPath);
            }
            catch { }
        }

        /// <summary>
        /// 【2026-12-17 最终修复】NeoForge 注入库到 JSON，对照 HMCL 官方行为：
        /// - 老架构(1.20.2~1.21.x, BootstrapLauncher+FML4)：【什么都不注入】！
        ///   对照 HMCL 生成的 version.json，其 libraries 里没有 neoforge:client、没有 srg、没有 universal。
        ///   MC 本体 srg.jar 由 FML 的 ProductionClientProvider(+net.neoforged:neoforge:x:client) 从 libraries 目录自动找；
        ///   NeoForge mod universal.jar 由 PathBasedLocator[name=neoforge] 自动找。
        ///   手动注入这些库反而造成"两个MC本体/两个neoforge模块"冲突。版本 jar 用原版 client.jar（见步骤5）。
        /// - 新架构(26.x, FML11)：版本目录主jar是 PATCHED 完整jar，注入 universal 补 NeoForge 类。
        /// </summary>
        private static void InjectPatchedLibrary(JObject installProfile, JObject launchProfile)
        {
            try
            {
                var coords = new List<string>();
                var patched = (installProfile["data"]?["PATCHED"] as JObject)?["client"]?.ToString() ?? "";
                bool oldArch = patched.Contains("net.neoforged:neoforge:") && patched.Contains(":client");

                // 老架构：不注入任何本体库（FML 自动从 libraries 目录发现 srg/universal）
                if (oldArch) return;

                if (installProfile["libraries"] is JArray ipLibs)
                {
                    foreach (var l in ipLibs)
                    {
                        string n = l["name"]?.ToString() ?? "";
                        // 新架构：注入 universal（NeoForge mod 本体）
                        if (n.StartsWith("net.neoforged:neoforge:", StringComparison.OrdinalIgnoreCase)
                            && n.Contains("universal"))
                            coords.Add(n);
                    }
                }

                if (coords.Count == 0) return;
                if (launchProfile["libraries"] == null) launchProfile["libraries"] = new JArray();
                var libs = (JArray)launchProfile["libraries"];

                foreach (string coord in coords)
                {
                    var c = MavenHelper.Parse(coord);
                    if (c == null) continue;
                    string local = MavenHelper.GetLocalPath(c);
                    if (string.IsNullOrEmpty(local) || !File.Exists(local)) continue;
                    if (libs.Any(l => string.Equals(l["name"]?.ToString(), coord, StringComparison.OrdinalIgnoreCase))) continue;

                    string relPath = c.RelativePath; // group/artifact/version/artifact-version[-classifier].jar
                    libs.Add(new JObject
                    {
                        ["name"] = coord,
                        ["downloads"] = new JObject
                        {
                            ["artifact"] = new JObject
                            {
                                ["path"] = relPath,
                                ["url"] = "https://bmclapi2.bangbang93.com/maven/" + relPath
                            }
                        }
                    });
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
            // 形如 1.20.1-47.2.0 → 47.2.0（带连字符）
            var m = Regex.Match(v, @"^\d+\.\d+(\.\d+)?-(.+)$");
            if (m.Success) return m.Groups[2].Value;
            // 【2026-12-13/14 修复】NeoForge 显示号是 LoaderApiService 用 "1."+真实版本号 拼的：
            // MC 1.21.1 → 显示 1.21.1.268，真实 maven 版本 21.1.268（去掉开头 1.）
            // MC 26.2   → 显示 1.26.2.0.95，真实 maven 版本 26.2.0.95
            // 之前正则只匹配三段(^1\.\d+\.\d+\.\d+$)，26.x 的真实版本有 4~5 段匹配不上→
            // URL 拼成 /neoforge/1.26.2.0.95/→404→安装器下载被跳过。改为任意段数通用匹配。
            var m2 = Regex.Match(v, @"^1\.(\d+(?:\.\d+)+)$");
            if (m2.Success) return m2.Groups[1].Value;
            return v;
        }
    }
}
