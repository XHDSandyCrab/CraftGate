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
        /// <summary>
        /// 运行所有 processor（参照 HMCL ForgeNewInstallTask）。
        /// - data 里的 [maven坐标] 只定位本地路径（输入已在 libraries 下载、输出由 processor 生成，不联网下载）
        /// - installer 内的 /data/xxx 文件（如 client.lzma 补丁）复制到本地
        /// - MINECRAFT_JAR 用隔离副本，避免 processor 污染共享原版 jar
        /// - 输出已存在的 processor 跳过（重试友好）
        /// </summary>
        public static async Task<bool> RunProcessorsAsync(
            JObject installProfile,
            string installerJarPath,
            string mcVersion,
            string versionsDir,
            Action<string, double> progress,
            string javaExe = null)
        {
            var processors = (installProfile["processors"] as JArray)?
                .OfType<JObject>()
                .Where(p => IsClientSide(p))  // 只跑 client 侧 processor（HMCL getProcessors 同理）
                .ToList();
            if (processors == null || processors.Count == 0) return true;

            var data = installProfile["data"] as JObject ?? new JObject();
            int total = processors.Count;

            // 1. 构建占位符映射
            var variables = BuildVariables(data, installerJarPath, mcVersion, versionsDir);

            // 2. 准备 Java
            if (string.IsNullOrEmpty(javaExe) || !File.Exists(javaExe))
                javaExe = await JavaManager.EnsureJavaAsync(21, s => progress?.Invoke(s, 5));
            if (string.IsNullOrEmpty(javaExe) || !File.Exists(javaExe))
            {
                progress?.Invoke("[Processor] 找不到可用的 Java，无法应用加载器补丁", 0);
                return false;
            }

            // 3. 逐个执行（输出已存在则跳过）
            int executed = 0;
            for (int i = 0; i < total; i++)
            {
                var proc = processors[i];
                double pct = 5 + (i + 1) * 90.0 / total;

                // outputs 全部存在 → 跳过（HMCL 优化，也让失败重试不用重做）
                if (OutputsAllExist(proc, variables))
                {
                    progress?.Invoke($"[Processor] 第 {i + 1}/{total} 个已有输出，跳过", pct);
                    continue;
                }

                bool ok = await RunOneAsync(proc, variables, installerJarPath, javaExe, progress, pct);
                if (!ok)
                {
                    progress?.Invoke($"[Processor] 第 {i + 1}/{total} 个处理器失败", pct);
                    return false;
                }
                executed++;
            }
            progress?.Invoke($"[Processor] 处理器完成（执行 {executed}，跳过 {total - executed}）", 96);
            return true;
        }

        private static bool IsClientSide(JObject proc)
        {
            var sides = proc["sides"] as JArray;
            if (sides == null) return true; // 没写 sides 默认两边都跑
            return sides.Any(s => string.Equals(s.ToString(), "client", StringComparison.OrdinalIgnoreCase));
        }

        private static Dictionary<string, string> BuildVariables(
            JObject data, string installerJar, string mcVersion, string versionsDir)
        {
            var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string vanillaJar = Path.Combine(versionsDir, mcVersion, mcVersion + ".jar");

            // 【HMCL 关键】processor 会 patch MINECRAFT_JAR，必须用隔离副本，不能污染共享原版 jar
            string isolatedJar = Path.Combine(Path.GetDirectoryName(installerJar) ?? versionsDir, "_minecraft_isolated.jar");
            if (File.Exists(vanillaJar) && !File.Exists(isolatedJar))
                File.Copy(vanillaJar, isolatedJar, true);

            vars["MINECRAFT_JAR"] = File.Exists(isolatedJar) ? isolatedJar : vanillaJar;
            vars["MINECRAFT_VERSION"] = mcVersion;
            vars["INSTALLER"] = installerJar;
            vars["ROOT"] = PathManager.GameDir;
            vars["LIBRARY_DIR"] = PathManager.LibrariesDir;
            vars["SIDE"] = "client";

            // data 段：{KEY} = { client: <值>, server: <值> }
            foreach (var prop in data.Properties())
            {
                JObject sides = prop.Value as JObject;
                JToken val = sides?["client"] ?? prop.Value;
                if (val == null) continue;
                vars[prop.Name] = ResolveDataValue(val.ToString(), installerJar);
            }
            return vars;
        }

        /// <summary>解析 data 值，按 HMCL parseLiteral 的四种形式</summary>
        private static string ResolveDataValue(string raw, string installerJar)
        {
            if (string.IsNullOrWhiteSpace(raw)) return raw;
            raw = raw.Trim();

            // 'literal' → 去掉单引号的字面量
            if (raw.Length >= 2 && raw[0] == '\'' && raw[raw.Length - 1] == '\'')
                return raw.Substring(1, raw.Length - 2);

            // [maven坐标] → 只返回本地 artifact 路径，不下载
            // （输入型坐标已在 libraries 阶段下载；输出型坐标由前面的 processor 生成）
            if (raw.StartsWith("[") && raw.EndsWith("]"))
            {
                var c = MavenHelper.Parse(raw);
                return c != null ? MavenHelper.GetLocalPath(c) : raw;
            }

            // /data/xxx → installer jar 内的补丁文件，复制到 installer 同目录
            if (raw.StartsWith("/data/") || raw.StartsWith("data/"))
            {
                string entryName = raw.TrimStart('/');
                string local = Path.Combine(Path.GetDirectoryName(installerJar) ?? "", entryName.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(local));
                    using (var zip = ZipFile.OpenRead(installerJar))
                    {
                        var entry = zip.GetEntry(entryName) ?? zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(entryName));
                        if (entry != null && !File.Exists(local))
                        {
                            using (var src = entry.Open())
                            using (var dst = File.Create(local))
                                src.CopyTo(dst);
                        }
                    }
                }
                catch { }
                return local;
            }

            return raw;
        }

        private static bool OutputsAllExist(JObject proc, Dictionary<string, string> vars)
        {
            var outputs = proc["outputs"] as JObject;
            if (outputs == null || !outputs.Properties().Any()) return false;
            foreach (var o in outputs.Properties())
            {
                string path = vars.TryGetValue(o.Name, out var v) ? v : o.Name;
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            }
            return true;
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
                    // 【2026-12-14 修复UI卡死】必须异步并行读两个流！
                    // 原来同步 ReadToEnd() 先读 stderr 再读 stdout：若子进程 stdout 缓冲区写满，
                    // 父进程却卡在读 stderr → 管道死锁，UI 线程整个假死（"CraftGate 未响应"）。
                    // 用 ReadToEndAsync 两个流同时读，再 await 进程退出，彻底避免死锁。
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    await Task.Run(() => p.WaitForExit());
                    string outp = await outTask;
                    string err = await errTask;
                    if (p.ExitCode != 0)
                    {
                        string detail = string.IsNullOrEmpty(err) ? outp : err;
                        progress?.Invoke($"[Processor] 失败(exit={p.ExitCode}): " +
                            detail.Substring(0, Math.Min(300, detail.Length)), pct);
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

            // [maven坐标] 整体出现 → 本地 artifact 路径（HMCL parseLiteral）
            if (s.StartsWith("[") && s.EndsWith("]"))
            {
                var c = MavenHelper.Parse(s);
                if (c != null) return MavenHelper.GetLocalPath(c);
            }

            // {KEY} 占位符（整体匹配，和 HMCL 一致）
            if (s.StartsWith("{") && s.EndsWith("}"))
            {
                string key = s.Substring(1, s.Length - 2);
                if (vars.TryGetValue(key, out var v)) return v ?? "";
            }

            // 'literal' 字面量
            if (s.Length >= 2 && s[0] == '\'' && s[s.Length - 1] == '\'')
                return s.Substring(1, s.Length - 2);

            // 混合字符串里的 {KEY} 逐个替换（如 "{ROOT}/libraries/..."）
            foreach (var kv in vars)
                s = s.Replace("{" + kv.Key + "}", kv.Value ?? "");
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
