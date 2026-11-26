using System;
using System.IO;
using System.Reflection;

namespace CraftGate.Helpers
{
    /// <summary>
    /// 运行时把嵌入的原生 DLL（WebView2Loader.dll）释放到 exe 同目录。
    /// Costura/Fody 无法嵌入原生 DLL，所以手动作为 EmbeddedResource 打包，
    /// 启动时释放——对外只需分发一个 exe，首次运行自动落地依赖。
    /// </summary>
    public static class EmbeddedDllExtractor
    {
        public static void ExtractAll()
        {
            try
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                Extract("CraftGate.Resources.WebView2Loader.dll", Path.Combine(dir, "WebView2Loader.dll"));
            }
            catch (Exception ex)
            {
                // 释放失败不致命：如果目录里本来就有DLL，WebView2照常工作
                System.Diagnostics.Debug.WriteLine("DLL释放失败: " + ex.Message);
            }
        }

        private static void Extract(string resourceName, string targetPath)
        {
            // 已存在且大小合理就不再覆盖（避免每次启动写磁盘 / 占用中的DLL无法覆盖）
            if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 10000) return;

            var asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream(resourceName))
            {
                if (s == null) return; // 资源没打进去（开发环境可能没有），跳过
                string tmp = targetPath + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                    s.CopyTo(fs);
                // 原子替换：先删目标再移动（目标若被占用则保留旧文件）
                try
                {
                    if (File.Exists(targetPath)) File.Delete(targetPath);
                    File.Move(tmp, targetPath);
                }
                catch
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }
    }
}
