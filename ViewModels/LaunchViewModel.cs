using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CraftGate.Models;
using CraftGate.Services;
using CraftGate.Core.Game;

namespace CraftGate.ViewModels
{
    public class LaunchViewModel : ViewModelBase
    {
        private string _playerName = "";
        private ImageSource _skinImage;
        private bool _isLaunching;
        private double _progress;
        private string _latestStatusText = "准备就绪";
        private string _selectedVersion = "无版本";
        private bool _isVersionPopupOpen;
        private LaunchOption _selectedLaunchOption;
        private double _displayProgress;
        private string _displayProgressText = "0.0%";
        private readonly DispatcherTimer _progressTickTimer;
        private readonly Random _progressRandom = new Random();

        public string PlayerName { get => _playerName; set => Set(ref _playerName, value); }
        public bool HasAccount { get => CraftGate.Services.AccountService.HasAccount; }
        public ImageSource SkinImage { get => _skinImage; set => Set(ref _skinImage, value); }
        public ImageSource CapeImage { get => _capeImage; set => Set(ref _capeImage, value); }
        private ImageSource _capeImage;
        public bool IsLaunching { get => _isLaunching; set => Set(ref _isLaunching, value); }
        public double Progress
        {
            get => _progress;
            set
            {
                if (!Set(ref _progress, value)) return;
                if (value <= 0)
                {
                    // 进度归零时，显示值也立即归零
                    _displayProgress = 0;
                    DisplayProgressText = "0.0%";
                    _progressTickTimer.Stop();
                }
                else
                {
                    // 进度推进：启动显示定时器，让文字按 0.1 逐步逼近
                    _progressTickTimer.Interval = TimeSpan.FromMilliseconds(20);
                    if (!_progressTickTimer.IsEnabled) _progressTickTimer.Start();
                }
            }
        }

        // 进度条下方显示的进度文字：每次只 +0.1，精确到一位小数
        public string DisplayProgressText
        {
            get => _displayProgressText;
            set => Set(ref _displayProgressText, value);
        }

        // 启动进度旁 GIF 动画路径：优先用配置（用户自制），否则用内置 Assets/loading.gif
        public string LaunchGifPath
        {
            get
            {
                string configured = ConfigManager.Settings.LaunchGifPath;
                if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
                    return configured;

                string builtin = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "loading.gif");
                return File.Exists(builtin) ? builtin : "";
            }
        }

        public string LatestStatusText { get => _latestStatusText; set => Set(ref _latestStatusText, value); }
        public bool IsVersionPopupOpen { get => _isVersionPopupOpen; set => Set(ref _isVersionPopupOpen, value); }

        public string SelectedVersion
        {
            get => _selectedVersion;
            set
            {
                if (Set(ref _selectedVersion, value))
                {
                    // 【记住版本】保存选中项，下次启动恢复（只在有效版本时保存）
                    if (!string.IsNullOrEmpty(value) && value != "无可用版本")
                    {
                        ConfigManager.Settings.LastSelectedVersion = value;
                        ConfigManager.Save();
                    }
                    _ = RefreshAccountAsync();
                }
            }
        }

        public LaunchOption SelectedLaunchOption
        {
            get => _selectedLaunchOption;
            set
            {
                if (Set(ref _selectedLaunchOption, value) && value != null)
                {
                    // 【记住启动项】保存选中项Id，下次启动恢复
                    ConfigManager.Settings.DefaultLaunchOptionId = value.Id;
                    ConfigManager.Save();
                }
            }
        }

        public ObservableCollection<string> AvailableVersions { get; } = new ObservableCollection<string>();
        // 版本下拉菜单显示项（带实例图标+名称，与创建向导统一）
        public ObservableCollection<VersionDisplayItem> VersionItems { get; } = new ObservableCollection<VersionDisplayItem>();
        public ObservableCollection<LaunchOption> LaunchOptions { get; } = new ObservableCollection<LaunchOption>();
        // 只有一种启动项(仅正常启动)时隐藏底部横条——没有切换意义
        public bool ShowLaunchOptions => LaunchOptions.Count > 1;
        public ObservableCollection<string> Logs { get; } = new ObservableCollection<string>();

        public ICommand LaunchCommand { get; }
        public ICommand SelectVersionCommand { get; }
        public ICommand SelectLaunchOptionCommand { get; }

        public LaunchViewModel()
        {
            // 进度显示定时器：每次推进 0.1%~0.5% 的随机步长，差值大时步长大、频率高，
            // 接近目标时步长与频率都收紧，避免冲过头，整体显得自然不死板。
            _progressTickTimer = new DispatcherTimer();
            _progressTickTimer.Tick += (s, e) =>
            {
                double diff = _progress - _displayProgress;
                if (diff <= 0.0001)
                {
                    _displayProgress = _progress;
                    DisplayProgressText = $"{_displayProgress:F1}%";
                    _progressTickTimer.Stop();
                    return;
                }

                // 差值大 → 步长 0.1~0.5 随机；接近目标(<=0.5) → 收敛到 0.1~0.2
                double minStep = 0.1;
                double maxStep = diff > 2 ? 0.5 : (diff > 0.5 ? 0.3 : 0.2);
                double raw = minStep + _progressRandom.NextDouble() * (maxStep - minStep);
                double step = Math.Round(raw, 1); // 保留一位小数
                if (step < 0.1) step = 0.1;

                _displayProgress = Math.Min(_progress, _displayProgress + step);
                DisplayProgressText = $"{_displayProgress:F1}%";

                // 剩余差距大 → 高频(8ms)，接近目标 → 低频(45ms)
                double remain = _progress - _displayProgress;
                _progressTickTimer.Interval = TimeSpan.FromMilliseconds(remain > 3 ? 8 : (remain > 0.5 ? 20 : 45));
            };

            // 从统一目录构建启动项，按设置页的勾选状态过滤（未勾选的不在启动页显示）
            RefreshLaunchOptions();

            LaunchCommand = new RelayCommand(_ => { if (!IsLaunching) _ = LaunchAsync(); });

            SelectVersionCommand = new RelayCommand(version =>
            {
                string v = version is VersionDisplayItem item ? item.Version : version as string;
                if (v != null)
                {
                    SelectedVersion = v;
                    IsVersionPopupOpen = false;
                    AddLog($"[版本] 已切换至 {v}");
                }
            });

            SelectLaunchOptionCommand = new RelayCommand(option =>
            {
                if (option is LaunchOption opt && opt != SelectedLaunchOption)
                {
                    foreach (var o in LaunchOptions) o.IsSelected = false;
                    opt.IsSelected = true;
                    SelectedLaunchOption = opt;
                    AddLog($"[启动项] 已切换至 {opt.Name}");
                }
            });
        }

        /// <summary>按设置页勾选状态重建启动项列表；默认项设为 DefaultLaunchOptionId。</summary>
        public void RefreshLaunchOptions()
        {
            string prevId = SelectedLaunchOption?.Id;
            LaunchOptions.Clear();
            foreach (var def in CraftGate.Models.LaunchOptionCatalog.GetAllWithCustom())
            {
                if (!CraftGate.Models.LaunchOptionCatalog.IsVisible(def.Id)) continue;
                LaunchOptions.Add(new LaunchOption
                {
                    Id = def.Id, Name = def.Name, ButtonText = def.ButtonText,
                    Description = def.Description, IsNewWorld = def.IsNewWorld,
                    CustomConfig = CraftGate.Services.ConfigManager.Settings.CustomLaunchOptions
                        ?.FirstOrDefault(c => c.Id == def.Id)
                });
            }
            if (LaunchOptions.Count == 0) return;

            // 默认启动项：优先用配置里的 DefaultLaunchOptionId，找不到则 normal，再兜底第一项
            string defaultId = CraftGate.Services.ConfigManager.Settings.DefaultLaunchOptionId;
            var target = LaunchOptions.FirstOrDefault(o => o.Id == defaultId)
                      ?? LaunchOptions.FirstOrDefault(o => o.Id == "normal")
                      ?? LaunchOptions[0];
            foreach (var o in LaunchOptions) o.IsSelected = false;
            target.IsSelected = true;
            SelectedLaunchOption = target;
            OnPropertyChanged(nameof(ShowLaunchOptions));
        }

        public async Task InitializeAsync()
        {
            AddLog("[CraftGate] 启动器已就绪");
            ScanVersions();
            await RefreshAccountAsync();
        }

        public async Task RefreshAccountAsync()
        {
            OnPropertyChanged(nameof(HasAccount));
            // 【无账户】不显示游离的 Steve 兜底对象，清空皮肤/名字，界面显示空状态
            if (!AccountService.HasAccount)
            {
                PlayerName = "";
                SkinImage = null;
                CapeImage = null;
                return;
            }
            PlayerName = AccountService.CurrentAccount.Username;
            string skinPath = AccountService.CurrentAccount.SkinPath;

            AddLog($"[皮肤] 尝试刷新，读取路径: {skinPath}");

            try
            {
                SkinImage = null;
                var img = await SkinService.GetSkinAsync(PlayerName, skinPath, SelectedVersion);
                SkinImage = img;
                // 加载当前账户披风
                string capePath = AccountService.CurrentAccount.CapePath;
                CapeImage = null;
                if (!string.IsNullOrEmpty(capePath) && File.Exists(capePath))
                {
                    using (var fs = new FileStream(capePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        var frame = dec.Frames[0];
                        // 【高清预览】和皮肤一样把披风放大20倍(64x32→1280x640)，NearestNeighbor保持像素风，
                        // 否则原始64x32贴在3D披风上会很糊。
                        var scaled = SkinService.ScaleBitmapNearestNeighbor(frame, 20);
                        var cf = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
                        cf.Freeze();
                        CapeImage = cf;
                    }
                }
            }
            catch (Exception ex)
            {
                AddLog($"[皮肤] 严重错误: {ex.Message}");
                SkinImage = await SkinService.LoadDefaultAsync();
            }
        }

        public void ScanVersions()
        {
            AvailableVersions.Clear();
            VersionItems.Clear();
            if (Directory.Exists(PathManager.VersionsDir))
            {
                foreach (var dir in Directory.GetDirectories(PathManager.VersionsDir))
                {
                    string v = Path.GetFileName(dir);
                    if (!File.Exists(Path.Combine(dir, $"{v}.json"))) continue;
                    AvailableVersions.Add(v);

                    // 【自动释放世界模板】每个已安装版本都预生成level.dat，创建生存启动随时可用
                    try { WorldTemplateService.EnsureTemplate(v); } catch { }

                    // 读取实例元数据（名称+图标），没有则用默认值
                    var meta = InstanceMetaService.Load(dir);
                    VersionItems.Add(new VersionDisplayItem
                    {
                        Version = v,
                        DisplayName = !string.IsNullOrWhiteSpace(meta?.Name) ? meta.Name : v,
                        IconImage = InstanceMetaService.LoadIcon(meta?.Icon ?? "Grass.png")
                    });
                }
            }
            if (AvailableVersions.Count > 0)
            {
                // 【恢复上次版本】优先用记住的版本（若仍存在），否则用当前/第一个
                string last = ConfigManager.Settings.LastSelectedVersion;
                string toSelect = !string.IsNullOrEmpty(last) && AvailableVersions.Contains(last)
                    ? last
                    : (AvailableVersions.Contains(SelectedVersion) ? SelectedVersion : AvailableVersions[0]);
                if (SelectedVersion != toSelect) SelectedVersion = toSelect;
                AddLog($"[版本] 已扫描到本地版本: {string.Join(", ", AvailableVersions)}");
            }
            else
            {
                SelectedVersion = "无可用版本";
                AddLog("[版本] 未找到版本，请先下载。");
            }
        }

        private bool SupportsQuickPlay(string version)
        {
            try
            {
                var match = Regex.Match(version, @"\d+(\.\d+)+");
                if (match.Success)
                {
                    var ver = new Version(match.Value);
                    // --quickPlaySingleplayer 从 1.20.2 引入；26.x 新版本体系(Major>1)都支持
                    if (ver.Major > 1) return true;
                    if (ver.Major == 1 && ver.Minor > 20) return true;
                    if (ver.Major == 1 && ver.Minor == 20 && ver.Build >= 2) return true;
                }
            }
            catch { }
            return false;
        }

        // 防止无限循环：记录"游戏目录+修复签名"，同一修复已试过才跳过；
        // 若崩溃依旧但可换方案(如降级版本)，签名不同→允许继续修。
        private static readonly System.Collections.Generic.HashSet<string> _autoFixedSignatures =
            new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 游戏崩溃后：自动分析 crash report → 下载正确版本依赖/移除不兼容mod → 重启游戏。
        /// </summary>
        private async Task AutoFixCrashAndRestartAsync(string gameDir)
        {
            try
            {
                await Task.Delay(800); // 等游戏完全退出、日志写完
                AddLog("[自动修复] 检测到游戏异常退出，正在分析崩溃原因...");
                string mcVer = SelectedVersion.Split('-')[0];
                string loader = SelectedVersion.Contains("forge") ? "forge" : "fabric";
                var result = await CraftGate.Services.ModCrashAutoFixService.AnalyzeAsync(gameDir, mcVer, loader).ConfigureAwait(false);

                if (!result.HasProblem)
                {
                    AddLog("[自动修复] " + result.Summary + "，跳过。");
                    return;
                }
                // 防循环：同一修复方案已试过就跳过；否则允许换方案(如降级版本)重试
                string signature = gameDir + "|" + string.Join("+", result.Actions.Select(a => a.Kind + ":" + a.ModId + ":" + a.TargetVersion));
                if (_autoFixedSignatures.Contains(signature))
                {
                    AddLog("[自动修复] 该修复方案已尝试过仍崩溃，为避免循环不再重复。");
                    return;
                }

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    LatestStatusText = "自动修复崩溃中...";
                    AddLog("[自动修复] " + result.Summary + "：");
                    foreach (var a in result.Actions)
                        AddLog($"  - {a.Kind} {a.ModName} {a.TargetVersion}：{a.Reason}");
                });

                string modsDir = Path.Combine(gameDir, "mods");
                string done = await CraftGate.Services.ModCrashAutoFixService.ApplyAsync(result.Actions, modsDir,
                    msg => Application.Current.Dispatcher.Invoke(() => AddLog(msg))).ConfigureAwait(false);

                if (string.IsNullOrEmpty(done))
                {
                    AddLog("[自动修复] 没有可执行的修复动作。");
                    return;
                }

                _autoFixedSignatures.Add(signature); // 记录已试方案，同一方案不再重复
                AddLog("[自动修复] 修复完成：" + done + "，正在重启游戏...");
                await Task.Delay(600);
                await Application.Current.Dispatcher.InvokeAsync(() => { _ = LaunchAsync(); });
            }
            catch (Exception ex)
            {
                AddLog("[自动修复] 异常: " + ex.Message);
            }
        }

        private async Task LaunchAsync()
        {
            if (SelectedVersion == "无可用版本" || string.IsNullOrEmpty(SelectedVersion))
            {
                AddLog("[错误] 请先选择游戏版本！");
                LatestStatusText = "启动失败：未选择版本";
                await Task.Delay(2000);
                return;
            }

            IsLaunching = true;
            IsVersionPopupOpen = false;
            Progress = 0;
            Logs.Clear();
            _fastLaunchActive = SelectedLaunchOption.Id == "fast";
            if (_fastLaunchActive) AddLog("[极速] 极速启动模式：跳过非必要等待，目标1-3秒拉起游戏");
            AddLog("========== 启动流程开始 ==========");

            string gameDir = PathManager.GetCurrentAccountGameDir(SelectedVersion);
            string savesDir = Path.Combine(gameDir, "saves");
            Directory.CreateDirectory(savesDir);

            string additionalArgs = SelectedLaunchOption.AdditionalArgs ?? "";
            bool disableMods = SelectedLaunchOption.Id == "safe" || SelectedLaunchOption.Id == "pure";
            var customCfg = SelectedLaunchOption.CustomConfig;

            // 【自定义命令模式】把命令注入启动参数
            if (customCfg != null && customCfg.Mode == "command" && !string.IsNullOrWhiteSpace(customCfg.Command))
            {
                additionalArgs = (string.IsNullOrWhiteSpace(additionalArgs) ? "" : additionalArgs + " ") + customCfg.Command;
                AddLog($"[自定义] 已注入启动命令: {customCfg.Command}");
            }

            if (SelectedLaunchOption.IsNewWorld)
            {
                string newWorldName = $"NewWorld_{DateTime.Now:yyyyMMdd_HHmmss}";
                AddLog($"[世界] 正在通过模板生成全新生存世界: {newWorldName}...");

                // 自定义世界模板：读取seed/模式/困难度/群系配置
                int gameType = 0; bool hardcore = false; string userSeed = "";
                string worldType = "noise", biome = ""; bool bonusChest = false, genStructures = true;
                if (customCfg != null && customCfg.Mode == "world")
                {
                    userSeed = customCfg.WorldSeed ?? "";
                    hardcore = customCfg.Hardcore;
                    worldType = string.IsNullOrEmpty(customCfg.WorldType) ? "noise" : customCfg.WorldType;
                    biome = customCfg.Biome ?? "";
                    bonusChest = customCfg.BonusChest;
                    genStructures = customCfg.GenerateStructures;
                    gameType = customCfg.GameMode == "creative" ? 1
                             : customCfg.GameMode == "adventure" ? 2
                             : customCfg.GameMode == "spectator" ? 3 : 0;
                    AddLog($"[世界] 自定义模板: 模式={customCfg.GameMode}, 难度={customCfg.Difficulty}, 世界类型={worldType}, 群系={biome}, 种子={userSeed}");
                }

                string result = WorldTemplateService.CreateQuickPlayWorld(
                    version: SelectedVersion,
                    savesDir: savesDir,
                    worldName: newWorldName,
                    userSeed: userSeed,
                    gameType: gameType,
                    hardcore: hardcore,
                    generator: "minecraft:noise",
                    worldType: worldType,
                    biome: biome,
                    bonusChest: bonusChest,
                    generateStructures: genStructures
                );

                if (result != null)
                {
                    // 【自动应用资源包】新世界生成后，把启动页勾选启用且版本兼容的资源包复制进去并强制启用
                    try
                    {
                        string newWorldPath = Path.Combine(savesDir, newWorldName);
                        int rpCount = CraftGate.Services.AutoResourcePackService.ApplyToWorld(
                            newWorldPath, SelectedVersion, msg => AddLog(msg));
                        if (rpCount > 0) AddLog($"[资源包] 已为新世界自动应用 {rpCount} 个资源包");
                    }
                    catch (Exception exRp) { AddLog($"[资源包] 自动应用异常: {exRp.Message}"); }

                    if (SupportsQuickPlay(SelectedVersion))
                    {
                        additionalArgs = $"--quickPlaySingleplayer \"{newWorldName}\"";
                        AddLog("[世界] 世界生成完毕，已注入快速启动参数！");
                    }
                    else
                    {
                        AddLog("[世界] 世界生成完毕。当前版本不支持原生快速直达，将正常进入主菜单。");
                    }
                }
            }

            LatestStatusText = "检测 Java 环境中...";
            await AnimateProgressToAsync(15);

            // 这里的 javaPath 只是作为兜底，因为 GameLauncher 内部会优先使用 JavaManager 自动匹配的
            // 极速启动跳过外层系统Java扫描（内部 EnsureJavaAsync 已覆盖，避免重复检测耗时）
            string javaPath = _fastLaunchActive ? null : JavaDetector.DetectJava();
            if (string.IsNullOrEmpty(javaPath) && !_fastLaunchActive)
            {
                AddLog("[提示] 未检测到系统 Java 环境，启动器将尝试为您自动下载内置 JRE...");
            }

            LatestStatusText = "校验核心文件中...";
            await AnimateProgressToAsync(40);
            LatestStatusText = "拼装参数并拉起游戏...";
            await AnimateProgressToAsync(70);

            if (SelectedLaunchOption.Id == "backup")
            {
                AddLog("[备份] 正在备份存档...");
                if (Directory.Exists(savesDir))
                {
                    string backupDir = Path.Combine(PathManager.DataDir, "Backups", $"{SelectedVersion}_{DateTime.Now:yyyyMMdd_HHmmss}");
                    Directory.CreateDirectory(backupDir);
                    foreach (var file in Directory.GetFiles(savesDir, "*.*", SearchOption.AllDirectories))
                    {
                        string dest = Path.Combine(backupDir, file.Substring(savesDir.Length + 1));
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        File.Copy(file, dest, true);
                    }
                    AddLog($"[备份] 存档已备份至 {backupDir}");
                }
            }

            await RefreshAccountAsync();

            // 兜底：旧账户名可能含空格等非法字符，传给游戏会被服务器踢（连接中断）
            string launchName = AccountService.SanitizeUsername(PlayerName);
            if (launchName != PlayerName)
            {
                PlayerName = launchName;
                AddLog($"[修正] 玩家名含非法字符，启动名已改为 {launchName}");
            }

            bool isStarted = await GameLauncher.StartAsync(
                version: SelectedVersion,
                javaPath: javaPath,
                playerName: launchName,
                additionalArgs: additionalArgs,
                disableMods: disableMods,
                fastLaunch: _fastLaunchActive,
                logCallback: (msg) => AddLog(msg),
                onGameExit: (exitCode) =>
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        LatestStatusText = "游戏已关闭";
                        AddLog($"[信息] 游戏已关闭（退出码 {exitCode}）。");
                        IsLaunching = false;
                        Progress = 0;
                    });
                    // 【崩溃自动分析修复】退出码非0 → 分析crash report → 修复 → 重启
                    if (exitCode != 0)
                        _ = AutoFixCrashAndRestartAsync(gameDir);
                    else
                        Task.Delay(2000).ContinueWith(_ => Application.Current.Dispatcher.Invoke(() =>
                        { if (!IsLaunching) LatestStatusText = "准备就绪"; }));
                }
            );

            if (isStarted)
            {
                await AnimateProgressToAsync(100);
                LatestStatusText = "游戏运行中";
                AddLog("[信息] 游戏正在后台运行。");
            }
            else
            {
                LatestStatusText = "启动失败：请检查日志";
                await Task.Delay(2000);
                ResetState();
            }
        }

        // 极速启动标志：LaunchAsync 期间为真，进度动画直接跳过（省2-3秒）
        private bool _fastLaunchActive;

        private async Task AnimateProgressToAsync(double target)
        {
            if (_fastLaunchActive) { Progress = target; return; } // 极速：瞬间到位
            while (Progress < target - 0.1)
            {
                await Task.Delay(30);
                Progress = Math.Min(target, Progress + Math.Max(0.5, (target - Progress) * 0.2));
            }
            Progress = target;
        }

        private void ResetState()
        {
            Progress = 0;
            LatestStatusText = "准备就绪";
            IsLaunching = false;
            _fastLaunchActive = false;
            AddLog("========== 启动流程结束 ==========");
        }

        public void AddLog(string text)
        {
            string logLine = $"[{DateTime.Now:HH:mm:ss}] {text}";
            if (Application.Current.Dispatcher.CheckAccess()) Logs.Add(logLine);
            else Application.Current.Dispatcher.Invoke(() => Logs.Add(logLine));

            // JRE首次下载可能几分钟：把日志里的下载百分比接到进度条，避免卡在70%装死。
            // 映射到 70→99%（下载发生在进度已经走到70%之后，必须Higher才会更新）
            if (!string.IsNullOrEmpty(text) && IsLaunching)
            {
                var m = Regex.Match(text, @"下载 JRE \d+:\s*(\d+)%");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int pct))
                {
                    double target = 70 + pct * 0.29;
                    if (Application.Current.Dispatcher.CheckAccess())
                    {
                        if (target > Progress) Progress = target;
                        LatestStatusText = $"首次下载 Java 运行环境 {pct}%...";
                    }
                    else Application.Current.Dispatcher.Invoke(() =>
                    {
                        if (target > Progress) Progress = target;
                        LatestStatusText = $"首次下载 Java 运行环境 {pct}%...";
                    });
                }
                else if (text.Contains("JRE") && text.Contains("解压"))
                {
                    if (Application.Current.Dispatcher.CheckAccess()) LatestStatusText = "Java 环境解压中...";
                    else Application.Current.Dispatcher.Invoke(() => LatestStatusText = "Java 环境解压中...");
                }
            }
        }
    }
}