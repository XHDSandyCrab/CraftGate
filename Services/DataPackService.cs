using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CraftGate.Models;

namespace CraftGate.Services
{
    /// <summary>
    /// 数据包库服务：自动扫描 .CG/DataPacks 下的 zip 和含 pack.mcmeta 的目录。
    /// 用户把数据包文件放进去，创建世界时即可选择。
    /// </summary>
    public static class DataPackService
    {
        /// <summary>把旧位置(.CG/datapacks 与 .CG/DataPacks)的资源迁移到 .minecraft/datapacks</summary>
        public static void MigrateOldDirs()
        {
            try
            {
                string dest = PathManager.DataPacksDir;
                Directory.CreateDirectory(dest);
                foreach (var oldName in new[] { "datapacks", "DataPacks" })
                {
                    string old = Path.Combine(PathManager.LauncherDir, oldName);
                    if (!Directory.Exists(old) || string.Equals(old, dest, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var f in Directory.GetFiles(old))
                    {
                        string target = Path.Combine(dest, Path.GetFileName(f));
                        if (!File.Exists(target)) File.Copy(f, target);
                    }
                    foreach (var d in Directory.GetDirectories(old))
                    {
                        string target = Path.Combine(dest, Path.GetFileName(d));
                        if (!Directory.Exists(target)) CopyDirectory(d, target);
                    }
                }
            }
            catch { }
        }

        /// <summary>扫描 .minecraft/datapacks（隐藏文件夹），返回可用数据包列表</summary>
        public static List<DataPackItem> ScanDataPacks()
        {
            var result = new List<DataPackItem>();
            try
            {
                string dir = PathManager.DataPacksDir;
                Directory.CreateDirectory(dir);

                // 1) zip 文件
                foreach (var f in Directory.GetFiles(dir, "*.zip", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    result.Add(new DataPackItem
                    {
                        Name = name,
                        Description = "数据包压缩包（.zip）",
                        IconKey = "数据包",
                        Path = f
                    });
                }

                // 2) 含 pack.mcmeta 的目录
                foreach (var d in Directory.GetDirectories(dir))
                {
                    string meta = Path.Combine(d, "pack.mcmeta");
                    if (!File.Exists(meta)) continue;
                    string name = Path.GetFileName(d);
                    string desc = ReadDescription(meta);
                    result.Add(new DataPackItem
                    {
                        Name = name,
                        Description = string.IsNullOrWhiteSpace(desc) ? "数据包目录" : desc,
                        IconKey = "数据包",
                        Path = d
                    });
                }
            }
            catch { }
            return result.OrderBy(p => p.Name).ToList();
        }

        /// <summary>从 pack.mcmeta 读取 pack.description（简单字符串解析）</summary>
        private static string ReadDescription(string metaPath)
        {
            try
            {
                string json = File.ReadAllText(metaPath);
                int idx = json.IndexOf("\"description\"", StringComparison.OrdinalIgnoreCase);
                if (idx < 0) return "";
                int colon = json.IndexOf(':', idx + 13);
                if (colon < 0) return "";
                int q1 = json.IndexOf('"', colon + 1);
                if (q1 < 0) return "";
                int q2 = json.IndexOf('"', q1 + 1);
                if (q2 < 0) return "";
                return json.Substring(q1 + 1, q2 - q1 - 1);
            }
            catch { return ""; }
        }

        /// <summary>复制选中的数据包到新世界的 datapacks 目录</summary>
        public static void CopyPacksToWorld(string worldPath, IEnumerable<string> packNames)
        {
            if (packNames == null) return;
            try
            {
                var available = ScanDataPacks();
                string dpDir = Path.Combine(worldPath, "datapacks");
                Directory.CreateDirectory(dpDir);
                foreach (var name in packNames)
                {
                    var pack = available.FirstOrDefault(p => p.Name == name);
                    if (pack == null || string.IsNullOrWhiteSpace(pack.Path)) continue;
                    string dest = Path.Combine(dpDir, Path.GetFileName(pack.Path));
                    if (Directory.Exists(pack.Path))
                        CopyDirectory(pack.Path, dest);
                    else if (File.Exists(pack.Path))
                        File.Copy(pack.Path, dest, true);
                }
            }
            catch { }
        }

        private static void CopyDirectory(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src))
                File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(src))
                CopyDirectory(d, Path.Combine(dst, Path.GetFileName(d)));
        }
    }
}
