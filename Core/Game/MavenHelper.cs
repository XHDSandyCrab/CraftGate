using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Linq;
using System.Threading.Tasks;
using CraftGate.Services;

namespace CraftGate.Core.Game
{
    /// <summary>
    /// 【2026-12-12】Maven 坐标解析/下载工具，供 Forge/NeoForge/OptiFine installer processor 使用。
    /// 支持把 "group:artifact:version[:classifier][@ext]" 坐标映射到本地 libraries 路径，
    /// 并从多个 maven 仓库（带 fallback）下载。
    /// </summary>
    public static class MavenHelper
    {
        // 各加载器/依赖的 maven 仓库，按顺序 fallback
        // 【2026-12-13】国内镜像放第一位！官方源(maven.neoforged.net 等)国内连不上，
        // 排前面会导致每个库都先超时几十秒才轮到镜像，安装慢到像卡死。
        private static readonly string[] Repositories =
        {
            "https://bmclapi2.bangbang93.com/maven/",
            "https://maven.minecraftforge.net/",
            "https://maven.neoforged.net/releases/",
            "https://maven.fabricmc.net/",
            "https://maven.quiltmc.org/repository/release/",
            "https://libraries.minecraft.net/"
        };

        public class Coordinate
        {
            public string Group { get; set; }
            public string Artifact { get; set; }
            public string Version { get; set; }
            public string Classifier { get; set; }
            public string Extension { get; set; } = "jar";
            public string FullName { get; set; }

            public string GroupPath => Group.Replace('.', '/');
            public string RelativePath =>
                $"{GroupPath}/{Artifact}/{Version}/{Artifact}-{Version}{(string.IsNullOrEmpty(Classifier) ? "" : "-" + Classifier)}.{Extension}";
        }

        /// <summary>解析 maven 坐标字符串（支持 [xxx] 包裹和 @ext 后缀）</summary>
        public static Coordinate Parse(string coord)
        {
            if (string.IsNullOrWhiteSpace(coord)) return null;
            coord = coord.Trim().Trim('[', ']');
            string ext = "jar";
            int at = coord.LastIndexOf('@');
            if (at > 0) { ext = coord.Substring(at + 1); coord = coord.Substring(0, at); }
            string[] parts = coord.Split(':');
            if (parts.Length < 3) return null;
            var c = new Coordinate
            {
                Group = parts[0], Artifact = parts[1], Version = parts[2], Extension = ext,
                FullName = coord
            };
            if (parts.Length >= 4) c.Classifier = parts[3];
            return c;
        }

        /// <summary>取坐标对应的本地 jar 绝对路径（PathManager.LibrariesDir 下）</summary>
        public static string GetLocalPath(Coordinate c)
        {
            if (c == null) return null;
            return Path.Combine(PathManager.LibrariesDir, c.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        /// <summary>确保坐标文件在本地存在，不存在则从仓库下载（多源 fallback）。返回本地路径，失败返回 null。</summary>
        // 【2026-12-14】独立短超时 client：避免单个源挂起 5 分钟卡死 UI
        private static readonly HttpClient _fastClient = CreateFastClient();
        private static HttpClient CreateFastClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            c.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) CraftGate/1.0");
            return c;
        }

        public static async Task<string> EnsureDownloaded(string coord, Action<string> log = null, string preferredRepo = null)
        {
            var c = Parse(coord);
            if (c == null) return null;
            string local = GetLocalPath(c);
            if (File.Exists(local) && new FileInfo(local).Length > 0) return local;

            Directory.CreateDirectory(Path.GetDirectoryName(local));
            var repos = new List<string>();
            if (!string.IsNullOrEmpty(preferredRepo)) repos.Add(preferredRepo);
            repos.AddRange(Repositories);

            foreach (var repo in repos.Distinct())
            {
                string url = repo.TrimEnd('/') + "/" + c.RelativePath;
                try
                {
                    log?.Invoke($"[Maven] 下载 {c.Artifact}-{c.Version} ← {new Uri(repo).Host}");
                    using (var resp = await _fastClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                    {
                        if (!resp.IsSuccessStatusCode) continue;
                        using (var fs = new FileStream(local, FileMode.Create, FileAccess.Write, FileShare.None))
                        using (var s = await resp.Content.ReadAsStreamAsync())
                            await s.CopyToAsync(fs);
                        if (new FileInfo(local).Length > 0) return local;
                    }
                }
                catch { try { if (File.Exists(local)) File.Delete(local); } catch { } }
            }
            log?.Invoke($"[Maven] 下载失败: {coord}");
            return null;
        }
    }
}
