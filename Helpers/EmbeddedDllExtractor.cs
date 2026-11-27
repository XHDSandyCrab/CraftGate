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
                // WebAssets 两个文件也嵌入释放，实现真正单exe（不再依赖外部WebAssets文件夹）
                string webDir = Path.Combine(dir, "WebAssets");
                System.IO.Directory.CreateDirectory(webDir);
                Extract("CraftGate.Resources.skinview.html", Path.Combine(webDir, "skinview.html"));
                Extract("CraftGate.Resources.skinview3d.bundle.js", Path.Combine(webDir, "skinview3d.bundle.js"));
                // 内置默认披风：释放到 Assets/capes（GetCapes 从这里扫描），实现单exe自带披风
                string capesDir = Path.Combine(dir, "Assets", "capes");
                System.IO.Directory.CreateDirectory(capesDir);
                foreach (var name in new[] { "classic_red.png", "blue.png", "green.png", "gold.png", "purple.png" })
                    Extract("CraftGate.Resources.capes." + name, Path.Combine(capesDir, name));
            }
            catch (Exception ex)
            {
                // 释放失败不致命：如果目录里本来就有文件，照常工作
                System.Diagnostics.Debug.WriteLine("资源释放失败: " + ex.Message);
            }
        }

        private static void Extract(string resourceName, string targetPath)
        {
            bool isDll = targetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            if (File.Exists(targetPath))
            {
                // DLL 可能被进程占用无法覆盖：存在且非空就跳过
                if (isDll) { if (new FileInfo(targetPath).Length > 10000) return; }
                else
                {
                    // WebAssets 按大小比对，文件更新了才覆盖
                    var asmCheck = Assembly.GetExecutingAssembly();
                    using (var sCheck = asmCheck.GetManifestResourceStream(resourceName))
                    {
                        if (sCheck != null && new FileInfo(targetPath).Length == sCheck.Length) return;
                    }
                }
            }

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
