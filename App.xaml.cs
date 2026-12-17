using System.Windows;
using CraftGate.Services;

namespace CraftGate
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // 单exe：先把嵌入的 WebView2Loader.dll 释放到 exe 同目录（必须在WebView2使用前）
            CraftGate.Helpers.EmbeddedDllExtractor.ExtractAll();

            // 捕获未处理的 UI 异常并写日志，避免 WPF 静默崩溃难以排查
            DispatcherUnhandledException += (s, args) =>
            {
                try
                {
                    string log = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_crash.log");
                    var ex = args.Exception;
                    var sb = new System.Text.StringBuilder();
                    while (ex != null)
                    {
                        sb.AppendLine($"[{ex.GetType().Name}] {ex.Message}");
                        sb.AppendLine(ex.StackTrace);
                        sb.AppendLine("----");
                        ex = ex.InnerException;
                    }
                    System.IO.File.AppendAllText(log, $"=== {System.DateTime.Now} ===\n{sb}\n");
                }
                catch { }
            };
            // 远程/无GPU会话下 WPF 渲染线程可能静默失败（窗口响应但一帧不画 → 全黑）。
            // 设置环境变量 CRAFTGATE_SOFTWARE_RENDER=1 可强制软件渲染兜底；平时不设置则完全不影响。
            var forceSoftware = System.Environment.GetEnvironmentVariable("CRAFTGATE_SOFTWARE_RENDER");
            if (forceSoftware == "1")
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

            base.OnStartup(e);

            PathManager.EnsureDirectoriesCreated();
            DataPackService.MigrateOldDirs(); // 旧位置(.CG/datapacks)的资源迁到 .minecraft/datapacks
            ConfigManager.Load();     // 👈 加载设置
            // 【2026-12-17】主题系统：按保存的深色/浅色 + 主题色，全程序即时换色
            CraftGate.Services.ThemeService.Apply(ConfigManager.Settings.IsDarkMode, ConfigManager.Settings.AccentColor);
            CraftGate.ViewModels.SettingsViewModel.ApplyIconColors(); // 图标强调色（读当前主题色），放 Apply 之后
            // 自定义启动项从独立JSON文件加载（用户可直接编辑/备份）
            try
            {
                var customs = CustomLaunchOptionsStore.Load();
                if (customs.Count > 0) ConfigManager.Settings.CustomLaunchOptions = customs;
            }
            catch { }
            AccountService.Load();    // 👈 加载账户

            // 【自动释放世界模板】启动时为所有已安装版本预生成level.dat，创建生存启动随时可用
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                    $"{System.DateTime.Now:HH:mm:ss} App启动模板释放, VersionsDir={PathManager.VersionsDir}, 存在={System.IO.Directory.Exists(PathManager.VersionsDir)}\n");
                if (System.IO.Directory.Exists(PathManager.VersionsDir))
                {
                    foreach (var dir in System.IO.Directory.GetDirectories(PathManager.VersionsDir))
                    {
                        string v = System.IO.Path.GetFileName(dir);
                        if (!System.IO.File.Exists(System.IO.Path.Combine(dir, v + ".json"))) continue;
                        System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"),
                            $"{System.DateTime.Now:HH:mm:ss} 为版本 {v} 生成模板\n");
                        WorldTemplateService.EnsureTemplate(v);
                    }
                }
            }
            catch (System.Exception ex) { try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_world.log"), $"{System.DateTime.Now:HH:mm:ss} 启动模板异常: {ex.Message}\n"); } catch { } }
        }
    }
}