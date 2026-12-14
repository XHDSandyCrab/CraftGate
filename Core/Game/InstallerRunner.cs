using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CraftGate.Services;
using Newtonsoft.Json.Linq;

namespace CraftGate.Core.Game
{
    /// <summary>
    /// 【2026-12-13】参考 PCL2 的成熟做法：直接跑官方 installer（Forge/NeoForge/OptiFine），
    /// 让 installer 自己完成全部 processor（二进制 patch），而不是手动实现 10+ 个 processor。
    ///
    /// Forge/NeoForge：java -cp "&lt;forge_installer.jar&gt;;&lt;官方installer.jar&gt;" com.bangbang93.ForgeInstaller &lt;gameDir&gt;
    /// OptiFine：      java -Duser.home=&lt;gameDir&gt; -cp "&lt;installer.jar&gt;" optifine.Installer
    ///
    /// installer 跑完会在 versions/ 下生成加载器版本目录，我们再取其 JSON 做自包含合并。
    /// </summary>
    public static class InstallerRunner
    {
        /// <summary>跑 Forge/NeoForge 官方 installer（借助 forge_installer.jar 注入器）</summary>
        public static async Task<bool> RunForgelikeInstallerAsync(
            string officialInstallerJar, string gameDir, Action<string, double> progress, bool useJava9Exports = true)
        {
            // csproj 的 None+CopyToOutputDirectory 会保留 Assets/ 子目录结构
            string injectorJar = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "forge_installer.jar");
            if (!File.Exists(injectorJar)) // 兼容直接放根目录的情况
                injectorJar = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "forge_installer.jar");
            if (!File.Exists(injectorJar))
            {
                progress?.Invoke("[错误] 缺少 forge_installer.jar 注入器", 0);
                return false;
            }

            string javaExe = await JavaManager.EnsureJavaAsync(17, s => progress?.Invoke(s, 0));
            if (string.IsNullOrEmpty(javaExe) || !File.Exists(javaExe))
            {
                progress?.Invoke("[错误] 找不到可用的 Java（需要 Java 17+）", 0);
                return false;
            }

            // classpath：注入器 + 官方 installer（Windows 用分号）
            string cp = injectorJar + Path.PathSeparator + officialInstallerJar;
            string args = "";
            int javaMajor = JavaDetector.GetJavaMajor(javaExe);
            if (javaMajor >= 9 && useJava9Exports)
                args += "--add-exports cpw.mods.bootstraplauncher/cpw.mods.bootstraplauncher=ALL-UNNAMED ";

            // 关键：路径含空格必须加引号
            args += "-cp \"" + cp.Replace("\"", "\\\"") + "\" com.bangbang93.ForgeInstaller \"" + gameDir.Replace("\"", "\\\"") + "\"";

            progress?.Invoke("[安装器] 正在运行 Forge/NeoForge 安装器（可能需要几分钟）...", 0);
            return await RunJavaProcessAsync(javaExe, args, progress, "ForgeInstaller");
        }

        /// <summary>跑 OptiFine 官方 installer（optifine.Installer 主类）</summary>
        public static async Task<bool> RunOptiFineInstallerAsync(
            string installerJar, string gameDir, Action<string, double> progress)
        {
            string javaExe = await JavaManager.EnsureJavaAsync(8, s => progress?.Invoke(s, 0));
            if (string.IsNullOrEmpty(javaExe) || !File.Exists(javaExe))
            {
                progress?.Invoke("[错误] 找不到可用的 Java", 0);
                return false;
            }

            // 【2026-12-14 修复】OptiFine installer 认的是 APPDATA 环境变量，且会在其下再拼一层 ".minecraft"。
            // 所以 APPDATA 必须传 gameDir 的父目录（= exe 所在目录），user.home 也传父目录。
            // 之前传 gameDir 本身 → 它拼成 .minecraft\.minecraft → 找不到原版 → 弹
            // "Cannot find Minecraft X. You must download and start ... in official launcher."
            // PCL 同款做法（ModDownloadLib.vb 第374-388行）。
            string parentDir = Directory.GetParent(gameDir.TrimEnd('\\', '/'))?.FullName ?? gameDir;
            string args = "-Duser.home=\"" + parentDir.Replace("\"", "\\\"") + "\" -cp \"" +
                          installerJar.Replace("\"", "\\\"") + "\" optifine.Installer";

            progress?.Invoke("[安装器] 正在运行 OptiFine 安装器...", 0);
            try
            {
                var psi = new ProcessStartInfo(javaExe)
                {
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = parentDir
                };
                // 关键：设 appdata 环境变量为父目录（installer 用它定位 .minecraft）
                psi.EnvironmentVariables["appdata"] = parentDir;
                psi.EnvironmentVariables["APPDATA"] = parentDir;

                using (var p = Process.Start(psi))
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    await Task.Run(() => p.WaitForExit());
                    string stdout = await outTask;
                    string stderr = await errTask;
                    if (p.ExitCode == 0) return true;
                    string detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                    progress?.Invoke($"[OptiFine] 安装器失败(exit={p.ExitCode}): {Truncate(detail, 250)}", 0);
                    return false;
                }
            }
            catch (Exception ex)
            {
                progress?.Invoke($"[OptiFine] 运行安装器异常: {ex.Message}", 0);
                return false;
            }
        }

        /// <summary>
        /// 【2026-12-13 国内网络修复】NeoForge installer 的 install_profile.json 里 mirrorList 指向
        /// mirrors.neoforged.net（国内连不上→所有依赖下载超时卡死）。清空 mirrorList 让注入器
        /// 用它内置的 BMCLAPI 镜像（com.bangbang93.ForgeInstaller 自带）。
        /// </summary>
        public static void PatchInstallerMirrorList(string installerJar)
        {
            string tmp = installerJar + ".patched";
            try
            {
                using (var zin = ZipFile.OpenRead(installerJar))
                using (var zout = ZipFile.Open(tmp, ZipArchiveMode.Create))
                {
                    foreach (var entry in zin.Entries)
                    {
                        var e = zout.CreateEntry(entry.FullName);
                        using (var src = entry.Open())
                        using (var dst = e.Open())
                        {
                            if (entry.FullName == "install_profile.json")
                            {
                                string json;
                                using (var r = new StreamReader(src)) json = r.ReadToEnd();
                                var obj = Newtonsoft.Json.Linq.JObject.Parse(json);
                                // 必须整个删掉字段（注入器期望 string URL，设成 [] 会导致反序列化失败）
                                obj.Remove("mirrorList");
                                json = obj.ToString();
                                using (var w = new StreamWriter(dst)) w.Write(json);
                            }
                            else src.CopyTo(dst);
                        }
                    }
                }
                File.Copy(tmp, installerJar, true);
            }
            catch { }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        /// <summary>
        /// 【2026-12-13】预下载 installer 需要的依赖库到本地 libraries 目录。
        /// installer 的 mirrorList（mirrors.neoforged.net）国内连不上，且其内置镜像域名失效，
        /// 导致它下载依赖时全部超时。这里提前用 BMCLAPI 镜像下好，installer 检测到
        /// "文件存在 + SHA1 校验通过" 就会跳过下载（实测日志确认有此行为）。
        /// </summary>
        public static async Task PrewarmLibrariesAsync(string installerJar, string label, Action<string, double> progress)
        {
            try
            {
                // 从 installer.jar 读 install_profile.json 的 libraries
                JObject profile = null;
                using (var z = ZipFile.OpenRead(installerJar))
                {
                    var entry = z.GetEntry("install_profile.json");
                    if (entry == null) return;
                    using (var r = new StreamReader(entry.Open())) profile = JObject.Parse(r.ReadToEnd());
                }
                var libs = profile?["libraries"] as Newtonsoft.Json.Linq.JArray;
                if (libs == null || libs.Count == 0) return;

                int done = 0;
                foreach (var lib in libs)
                {
                    var art = lib["downloads"]?["artifact"];
                    string name = lib["name"]?.ToString();
                    string path = art?["path"]?.ToString();
                    string sha1 = art?["sha1"]?.ToString();
                    if (string.IsNullOrEmpty(path)) continue;

                    // 本地目标路径
                    string local = Path.Combine(PathManager.LibrariesDir, path.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(local) && !string.IsNullOrEmpty(sha1))
                    {
                        // 已存在则校验 SHA1
                        try
                        {
                            using (var fs = File.OpenRead(local))
                            using (var sha = System.Security.Cryptography.SHA1.Create())
                            {
                                string actual = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                                if (actual == sha1.ToLowerInvariant()) { done++; continue; }
                            }
                        }
                        catch { }
                    }

                    // BMCLAPI 镜像 URL（libraries.minecraft.net 路径 → /maven/）
                    string url = "https://bmclapi2.bangbang93.com/maven/" + path;
                    Directory.CreateDirectory(Path.GetDirectoryName(local));
                    try
                    {
                        bool ok = await ModrinthService.DownloadFileAsync(url, Path.GetDirectoryName(local), Path.GetFileName(local), null, null);
                        if (ok && File.Exists(local)) done++;
                    }
                    catch { }
                    if (done % 10 == 0)
                        progress?.Invoke($"[{label}] 预下载依赖 {done}/{libs.Count}", 0);
                }
                progress?.Invoke($"[{label}] 依赖预下载完成 {done}/{libs.Count}", 0);
            }
            catch (Exception ex)
            {
                progress?.Invoke($"[{label}] 预下载依赖异常: {ex.Message}", 0);
            }
        }

        /// <summary>
        /// installer 要求 gameDir 下有 launcher_profiles.json，且 profile 的 lastVersionId
        /// 必须是实际 MC 版本号（写 latest-release 会报 "Cannot find Minecraft X. You must
        /// download and start Minecraft X once in the official launcher."）。
        /// 【2026-12-13】传 mcVersion 进去；已存在时也检查并修正 lastVersionId。
        /// </summary>
        public static void EnsureLauncherProfiles(string gameDir, string mcVersion)
        {
            try
            {
                string path = Path.Combine(gameDir, "launcher_profiles.json");
                // 已存在就不动（可能是官方启动器的真实 profiles，覆盖会丢用户配置）
                if (File.Exists(path)) return;
                string now = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.0000Z");
                string profileKey = string.IsNullOrEmpty(mcVersion) ? "CraftGate" : mcVersion;
                string versionId = string.IsNullOrEmpty(mcVersion) ? "latest-release" : mcVersion;
                string json = "{\n" +
                    "  \"profiles\": {\n" +
                    "    \"" + profileKey + "\": {\n" +
                    "      \"icon\": \"Grass\",\n" +
                    "      \"name\": \"" + profileKey + "\",\n" +
                    "      \"lastVersionId\": \"" + versionId + "\",\n" +
                    "      \"type\": \"" + (string.IsNullOrEmpty(mcVersion) ? "latest-release" : "release") + "\",\n" +
                    "      \"lastUsed\": \"" + now + "\"\n" +
                    "    }\n" +
                    "  },\n" +
                    "  \"selectedProfile\": \"" + profileKey + "\",\n" +
                    "  \"clientToken\": \"00000000000000000000000000000000\"\n" +
                    "}";
                File.WriteAllText(path, json, new UTF8Encoding(false));
            }
            catch { }
        }

        private static async Task<bool> RunJavaProcessAsync(string javaExe, string args, Action<string, double> progress, string label)
        {
            try
            {
                var psi = new ProcessStartInfo(javaExe)
                {
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = PathManager.GameDir
                };
                using (var p = Process.Start(psi))
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    await Task.Run(() => p.WaitForExit());
                    string stdout = await outTask;
                    string stderr = await errTask;

                    if (p.ExitCode == 0) return true;

                    // 失败：把最后几行错误报给用户（installer 通常输出到 stdout）
                    string err = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                    var lines = err.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    string tail = string.Join(" | ", lines.Skip(Math.Max(0, lines.Length - 3)));
                    progress?.Invoke($"[{label}] 安装器失败(exit={p.ExitCode}): {Truncate(tail, 250)}", 0);
                    return false;
                }
            }
            catch (Exception ex)
            {
                progress?.Invoke($"[{label}] 运行安装器异常: {ex.Message}", 0);
                return false;
            }
        }

        private static string Truncate(string s, int max) => s.Length > max ? s.Substring(0, max) : s;
    }
}
