using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using CraftGate.Services;

namespace CraftGate.Core.Game
{
    /// <summary>
    /// 【2026-12-12】Forge/NeoForge/OptiFine installer processor 执行器。
    /// 负责：解析 install_profile.json 里的 processors，替换占位符/坐标，用 Java 跑二进制 patch，
    /// 生成加载器自己的 client.jar（自包含版本用）。
    /// </summary>
    public static class InstallerProcessorRunner
    {
        /// <summary>运行所有 processor。返回是否成功。</summary>
        public static async Task<bool> RunProcessorsAsync(
            JObject installProfile,
            string installerJarPath,
            string mcVersion,
            string versionsDir,
            Action<string, double> progress,
            string javaExe = null)
        {
            var processors = installProfile["processors"] as JArray;
            if (processors == null || processors.Count == 0) return true; // 没有 processor，直接成功

            var data = installProfile["data"] as JObject ?? new JObject();
            int total = processors.Count;

            // 1. 构建占位符映射（data 里的值 + 内置变量）
            var variables = await BuildVariablesAsync(data, installerJarPath, mcVersion, versionsDir, progress, 5);

            // 2. 准备 Java（跑 processor 至少需要 Java 17/21）
            if (string.IsNullOrEmpty(javaExe) || !File.Exists(javaExe))
                javaExe = await JavaManager.EnsureJavaAsync(21, s => progress?.Invoke(s, 5));
            if (string.IsNullOrEmpty(javaExe) || !File.Exists(javaExe))
            {
                progress?.Invoke("[Processor] 找不到可用的 Java，无法应用加载器补丁", 0);
                return false;
            }

            // 3. 逐个执行 processor
            for (int i = 0; i < total; i++)
            {
                var proc = processors[i] as JObject;
                if (proc == null) continue;
                double pct = 5 + (i + 1) * 90.0 / total;

                bool ok = await RunOneAsync(proc, variables, installerJarPath, javaExe, progress, pct);
                if (!ok)
                {
                    progress?.Invoke($"[Processor] 第 {i + 1}/{total} 个处理器失败", pct);
                    return false;
                }
            }
            progress?.Invoke($"[Processor] 全部 {total} 个处理器完成", 96);
            return true;
        }

        private static async Task<Dictionary<string, string>> BuildVariablesAsync(
            JObject data, string installerJar, string mcVersion, string versionsDir,
            Action<string, double> progress, double pct)
        {
            var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string vanillaJar = Path.Combine(versionsDir, mcVersion, mcVersion + ".jar");

            // 内置变量
            vars["MINECRAFT_JAR"] = vanillaJar;
            vars["MINECRAFT_VERSION"] = mcVersion;
            vars["INSTALLER"] = installerJar;
            vars["ROOT"] = PathManager.GameDir;
            vars["LIBRARY_DIR"] = PathManager.LibrariesDir;

            // data 段：每个 {KEY} = { client: <值>, server: <值> }
            foreach (var prop in data.Properties())
            {
                string key = prop.Name;
                JObject sides = prop.Value as JObject;
                JToken val = sides?["client"] ?? prop.Value;
                if (val == null) continue;
                string raw = val.ToString();

                // [maven坐标] → 本地jar路径（下载）
                string resolved = await ResolveDataValueAsync(raw, progress, pct);
                vars[key] = resolved;
            }
            return vars;
        }

        private static async Task<string> ResolveDataValueAsync(string raw, Action<string, double> progress, double pct)
        {
            if (string.IsNullOrWhiteSpace(raw)) return raw;

            // 可能带 [..] 前缀修饰，如 "[net.minecraft:client:1.20.2:slim]" 或 "/data/client.lzma"
            if (raw.StartsWith("[") && raw.EndsWith("]"))
                return await MavenHelper.EnsureDownloaded(raw, s => progress?.Invoke(s, pct)) ?? raw;

            // 相对路径（installer 解包目录里的补丁文件），调用方会把 installer temp 目录注入
            if (raw.StartsWith("/data/") || raw.StartsWith("data/"))
                return "__INSTALLER_DIR__" + raw.TrimStart('/');

            return raw;
        }

        private static async Task<bool> RunOneAsync(
            JObject proc, Dictionary<string, string> vars, string installerJar, string javaExe,
            Action<string, double> progress, double pct)
        {
            try
            {
                // 1. processor 主 jar（maven 坐标）
                string jarCoord = proc["jar"]?.ToString();
                string mainJar = await MavenHelper.EnsureDownloaded(jarCoord, s => progress?.Invoke(s, pct));
                if (string.IsNullOrEmpty(mainJar) || !File.Exists(mainJar))
                {
                    progress?.Invoke($"[Processor] 主jar下载失败: {jarCoord}", pct);
                    return false;
                }

                // 2. classpath：主 jar + classpath 数组里的依赖
                var cp = new List<string> { mainJar };
                if (proc["classpath"] is JArray cpArr)
                {
                    foreach (var item in cpArr)
                    {
                        string dep = await MavenHelper.EnsureDownloaded(item.ToString(), s => progress?.Invoke(s, pct));
                        if (!string.IsNullOrEmpty(dep)) cp.Add(dep);
                    }
                }

                // 3. 主类名：从 processor jar 的 MANIFEST.MF 读 Main-Class
                string mainClass = ReadMainClass(mainJar);
                if (string.IsNullOrEmpty(mainClass))
                {
                    progress?.Invoke($"[Processor] 无法读取主类名: {Path.GetFileName(mainJar)}", pct);
                    return false;
                }

                // 4. args 替换占位符
                var args = new List<string>();
                if (proc["args"] is JArray argArr)
                {
                    foreach (var a in argArr)
                    {
                        string s = ReplaceVariables(a.ToString(), vars, installerJar);
                        if (!string.IsNullOrEmpty(s)) args.Add(s);
                    }
                }

                // 5. 执行 java -cp <cp> <mainClass> <args>
                string cpStr = string.Join(Path.PathSeparator.ToString(), cp);
                var psi = new ProcessStartInfo(javaExe)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                // .NET Framework 无 ArgumentList：手动拼接，含空格的参数加引号
                var argLine = new StringBuilder();
                argLine.Append("-cp \"").Append(cpStr.Replace("\"", "\\\"")).Append("\" ");
                argLine.Append(Quote(mainClass));
                foreach (var a in args) argLine.Append(' ').Append(Quote(a));
                psi.Arguments = argLine.ToString();

                progress?.Invoke($"[Processor] 运行 {Path.GetFileName(mainJar)} ...", pct);
                using (var p = Process.Start(psi))
                {
                    string err = p.StandardError.ReadToEnd();
                    string outp = p.StandardOutput.ReadToEnd();
                    await Task.Run(() => p.WaitForExit());
                    if (p.ExitCode != 0)
                    {
                        progress?.Invoke($"[Processor] 失败(exit={p.ExitCode}): " +
                            (string.IsNullOrEmpty(err) ? outp : err).Substring(0, Math.Min(300, (err.Length > 0 ? err : outp).Length)), pct);
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                progress?.Invoke($"[Processor] 异常: {ex.Message}", pct);
                return false;
            }
        }

        private static string ReplaceVariables(string s, Dictionary<string, string> vars, string installerJar)
        {
            if (string.IsNullOrEmpty(s)) return s;

            // {KEY} 占位符
            foreach (var kv in vars)
                s = s.Replace("{" + kv.Key + "}", kv.Value ?? "");

            // [maven坐标] 内联（在 args 里出现时）
            if (s.StartsWith("[") && s.EndsWith("]"))
            {
                var c = MavenHelper.Parse(s);
                if (c != null)
                {
                    string local = MavenHelper.GetLocalPath(c);
                    if (File.Exists(local)) s = local;
                }
            }

            // installer 目录相对路径
            if (s.StartsWith("__INSTALLER_DIR__"))
            {
                string installerDir = Path.GetDirectoryName(installerJar);
                s = Path.Combine(installerDir, s.Substring("__INSTALLER_DIR__".Length).TrimStart('\\', '/'));
            }
            return s;
        }

        /// <summary>给参数加引号（含空格且未被引号包裹时）</summary>
        private static string Quote(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            if (s.Contains(" ") && !s.StartsWith("\"") && !s.StartsWith("["))
                return "\"" + s.Replace("\"", "\\\"") + "\"";
            return s;
        }

        private static string ReadMainClass(string jarPath)
        {
            try
            {
                using (var zip = ZipFile.OpenRead(jarPath))
                {
                    var entry = zip.GetEntry("META-INF/MANIFEST.MF");
                    if (entry == null) return null;
                    using (var r = new StreamReader(entry.Open()))
                    {
                        string line;
                        while ((line = r.ReadLine()) != null)
                        {
                            // MANIFEST 可能折行，这里只处理单行 Main-Class（绝大多数 installer 符合）
                            if (line.StartsWith("Main-Class:", StringComparison.OrdinalIgnoreCase))
                                return line.Substring("Main-Class:".Length).Trim();
                        }
                    }
                }
            }
            catch { }
            return null;
        }
    }
}
