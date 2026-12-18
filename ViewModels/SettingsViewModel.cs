using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using CraftGate.Services;
using CraftGate.Models;

namespace CraftGate.ViewModels
{
    public class MaterialOption : ViewModelBase
    {
        public string Name { get; }
        public string Value { get; }
        public string IconCode { get; }   // 效果1悬浮图标（Segoe 图标码，每个材质不同）
        public string IconKey { get; }    // 2026-12-05：新矢量图标资源名（IconResources.xaml）
        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }
        public MaterialOption(string name, string value, string iconCode, string iconKey)
        {
            Name = name;
            Value = value;
            IconCode = iconCode;
            IconKey = iconKey;
        }
    }

    // 版本隔离切换时选择的版本项（单选，带实例图标）
    public class VersionChoiceItem : ViewModelBase
    {
        private readonly Action _onSelectionChanged;
        public VersionChoiceItem(Action onSelectionChanged = null) { _onSelectionChanged = onSelectionChanged; }
        public string Version { get; set; }
        public string DisplayName { get; set; }
        public ImageSource IconImage { get; set; }
        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (Set(ref _isSelected, value)) _onSelectionChanged?.Invoke();
            }
        }
    }

    // 设置页"启动项管理"里的单个方块项
    public class LaunchManageItem : ViewModelBase
    {
        private readonly Action<LaunchManageItem, bool> _onCheckedChanged;
        public LaunchManageItem(Action<LaunchManageItem, bool> onCheckedChanged = null) { _onCheckedChanged = onCheckedChanged; }
        public string Id { get; set; }
        public string Name { get; set; }
        public string ButtonText { get; set; }
        public string IconCode { get; set; }
        public bool CanDelete { get; set; }        // 内置项=false(垃圾桶置灰)
        public bool CanUncheck { get; set; } = true; // normal=false(勾选框置灰)
        public bool IsDefault { get; set; }        // 是否默认启动项

        private bool _isChecked;
        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value) return;
                if (!CanUncheck) return; // 强制勾选项不允许取消
                if (Set(ref _isChecked, value)) _onCheckedChanged?.Invoke(this, value);
            }
        }
        // 初始化时不触发回调
        public void SetCheckedSilent(bool v) => _isChecked = v;
    }

    public class SettingsViewModel : ViewModelBase
    {
        private bool _useMirror;
        private bool _useAccentColor;

        // 【2026-12-18】主题：深浅模式 + 主题色
        private bool _isDarkMode = true;
        private string _accentColor = "green";
        private int _downloadThreads;
        private int _maxMemoryMB;
        private bool _enableVersionIsolation;
        private string _backgroundMaterial;
        private string _backgroundImagePath;
        private string _microsoftClientId;

        // 背景材质选项
        public IReadOnlyList<MaterialOption> MaterialOptions { get; } = new[]
        {
            new MaterialOption("原始", "None",     "\uE71D", "原始"),
            new MaterialOption("云母", "Mica",     "\uE7C4", "云母"),
            new MaterialOption("亚克力", "Acrylic", "\uE7B3", "亚克力"),
            new MaterialOption("毛玻璃", "MicaAlt", "\uE7EF", "毛玻璃"),
            new MaterialOption("图片", "Image",     "\uE91B", "图片"),
        };

        public string BackgroundImagePath => _backgroundImagePath;

        public string BackgroundMaterial
        {
            get => _backgroundMaterial;
            set
            {
                if (!Set(ref _backgroundMaterial, value)) return;
                SyncMaterialSelection(value);
                ConfigManager.Settings.BackgroundMaterial = value;
                ConfigManager.Save();
                ApplyMaterialToWindow(value);
            }
        }

        public ICommand SelectImageCommand { get; }
        public ICommand SelectMaterialCommand { get; }

        // 打开账户/游戏数据文件夹（存档、模组、配置按账户+版本隔离）
        public ICommand OpenAccountFolderCommand { get; }
        public ICommand OpenSavesFolderCommand { get; }
        public ICommand OpenModsFolderCommand { get; }
        public ICommand OpenConfigFolderCommand { get; }
        public ICommand OpenGameRootFolderCommand { get; }

        public bool UseMirror
        {
            get => _useMirror;
            set { if (Set(ref _useMirror, value)) SaveSettings(); }
        }

        /// <summary>图标强调色：关闭=图标白/选中绿；开启=图标主题绿/选中深绿。全局 DynamicResource 即时生效。</summary>
        public bool UseAccentColor
        {
            get => _useAccentColor;
            set
            {
                if (Set(ref _useAccentColor, value))
                {
                    // 【2026-12-05 17:45修】必须先写回Settings再刷新画刷！
                    // ApplyIconColors 读的是 ConfigManager.Settings.UseAccentColor，
                    // 之前先调它再SaveSettings→读到旧值→开关点了不变色。
                    ConfigManager.Settings.UseAccentColor = value;
                    ConfigManager.Save();
                    ApplyIconColors();
                }
            }
        }

        // ===== 【2026-12-18】主题：深浅模式 + 主题色 =====
        public bool IsDarkMode
        {
            get => _isDarkMode;
            set
            {
                if (Set(ref _isDarkMode, value))
                {
                    ConfigManager.Settings.IsDarkMode = value;
                    ConfigManager.Save();
                    ApplyTheme();
                }
            }
        }

        public string AccentColor
        {
            get => _accentColor;
            set
            {
                if (Set(ref _accentColor, value))
                {
                    ConfigManager.Settings.AccentColor = value;
                    ConfigManager.Save();
                    ApplyTheme();
                }
            }
        }

        /// <summary>主题色候选（给设置页色块列表绑定）</summary>
        public System.Collections.Generic.IReadOnlyList<Services.ThemeService.AccentPreset> AccentPresets
            => Services.ThemeService.Presets;

        /// <summary>当前选中的主题色预设（设置页色块 ListBox 双向绑定）</summary>
        public Services.ThemeService.AccentPreset SelectedAccentPreset
        {
            get => Services.ThemeService.GetPreset(_accentColor);
            set
            {
                if (value != null && value.Key != _accentColor) AccentColor = value.Key;
            }
        }

        private void ApplyTheme()
        {
            Services.ThemeService.Apply(_isDarkMode, _accentColor);
            ApplyIconColors(); // 图标强调色跟随新主题色刷新

            // 【2026-12-18】主题切换全量实时生效：窗口背景材质(云母/亚克力/原始)的明暗、
            // 内容区背景色都读 IsDarkMode，之前只在启动时应用，所以出现"一半生效一半不生效"。
            // 这里重新应用一次当前背景材质，DWM 明暗 + SetContentTransparency 立即刷新，无需重启。
            try
            {
                if (Application.Current?.MainWindow is MainWindow mw)
                    mw.ApplyBackgroundMaterial(ConfigManager.Settings.BackgroundMaterial, silent: true);
            }
            catch { }

            // 不再弹"需重启才完全生效"——所有主题相关画刷/背景现已即时刷新
            IsThemeRestartNoticeVisible = false;
        }

        /// <summary>
        /// 把图标画刷切到对应颜色（IconResources.xaml 里的 DynamicResource）。
        /// 【2026-12-05 17:35修】之前改 brush.Color 不生效——资源字典合并后取到的是冻结副本，
        /// 改了不触发UI刷新。改为整个替换资源项，DynamicResource 会重新解析并即时生效。
        /// </summary>
        public static void ApplyIconColors()
        {
            try
            {
                bool accent = ConfigManager.Settings.UseAccentColor;
                var appRes = Application.Current?.Resources;
                if (appRes == null) return;

                // 【关键】DynamicResource 的查找起点是"定义它的字典"(IconResources.xaml)，
                // 必须替换那个字典里的画刷才会刷新；只改 Application.Resources 会被 MergedDictionary 里的原件遮蔽。
                var target = appRes.MergedDictionaries.FirstOrDefault(d => d.Contains("IconBrush"));
                // 双保险：MergedDictionary 和 Application.Resources 都改（有的系统 DynamicResource 从后者解析）
                var dicts = target != null
                    ? new[] { target, appRes }
                    : new[] { appRes };
                // 【2026-12-17】用当前主题色（不再是固定绿），图标强调色开关才跟主题色联动
                var preset = Services.ThemeService.GetPreset(ConfigManager.Settings.AccentColor);
                Color accentMain = preset.Main;
                Color accentDark = preset.Dark;
                Color icon = accent ? accentMain : Colors.White;
                Color iconSel = accent ? accentDark : accentMain;
                Color navText = accent ? accentMain : Color.FromRgb(0xF2, 0xF3, 0xF5);
                Color navTextSel = accent ? accentDark : accentMain;
                Color card = accent ? Color.FromArgb(0x3D, accentDark.R, accentDark.G, accentDark.B)
                                    : Color.FromArgb(0x1F, accentMain.R, accentMain.G, accentMain.B);
                foreach (var dict in dicts)
                {
                    SetBrush(dict, "IconBrush", icon);
                    SetBrush(dict, "IconSelectedBrush", iconSel);
                    SetBrush(dict, "NavTextBrush", navText);
                    SetBrush(dict, "NavTextSelectedBrush", navTextSel);
                    SetBrush(dict, "NavSelectedCardBrush", card);
                }

                // 【2026-12-05 18:00 关键修复】DrawingImage 内的 GeometryDrawing.Brush
                // 是 DynamicResource，但资源字典里的 DrawingImage 被 freeze 后 DynamicResource 不再刷新
                // → 运行中切强调色不生效（只有启动时生效）。直接改每个 GeometryDrawing 的画刷。
                if (target != null)
                {
                    Brush normalB = new SolidColorBrush(icon);
                    Brush selectedB = new SolidColorBrush(iconSel);
                    foreach (var key in target.Keys.OfType<string>().ToList())
                    {
                        if (!key.StartsWith("Icon") || key.EndsWith("Brush")) continue;
                        if (!(target[key] is DrawingImage di)) continue;
                        if (di.Drawing is GeometryDrawing gd && !gd.IsFrozen)
                            gd.Brush = key.EndsWith("On") ? selectedB : normalB;
                        else
                        {
                            // 冻结了无法改：克隆一份替换资源项（引用它的 Image 会在下次解析用到）
                            if (di.IsFrozen) di = di.Clone();
                            if (di.Drawing is GeometryDrawing gd2 && !gd2.IsFrozen)
                                gd2.Brush = key.EndsWith("On") ? selectedB : normalB;
                            target[key] = di;
                        }
                    }
                }

            }
            catch (Exception ex)
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_crash.log"),
                    $"[ApplyIconColors] {ex.Message}\n");
            }
        }

        private static void SetBrush(ResourceDictionary dict, string key, Color color)
        {
            if (dict.Contains(key))
                dict[key] = new SolidColorBrush(color); // 替换对象触发 DynamicResource 刷新
        }


        public int DownloadThreads
        {
            get => _downloadThreads;
            set
            {
                if (value < 1) value = 1;
                if (value > 64) value = 64;
                if (Set(ref _downloadThreads, value)) SaveSettings();
            }
        }

        public int MaxMemoryMB
        {
            get => _maxMemoryMB;
            set
            {
                if (value < 1024) value = 1024;
                if (Set(ref _maxMemoryMB, value)) SaveSettings();
            }
        }

        public bool EnableVersionIsolation
        {
            get => _enableVersionIsolation;
            set
            {
                // 开启↔关闭都要弹版本选择列表：关闭=选版本把数据迁到全局；开启=选版本把全局数据迁到该版本
                if (_enableVersionIsolation != value)
                {
                    _pendingIsolationState = value;
                    OpenVersionSelectPopup();
                    OnPropertyChanged(); // 还原 UI 开关状态（不真正切换）
                    return;
                }
                if (Set(ref _enableVersionIsolation, value)) SaveSettings();
            }
        }

        // ===== 关闭版本隔离时的版本选择弹窗（单选，样式仿资源下载依赖确认弹窗）=====
        private bool _isVersionSelectOpen;
        public bool IsVersionSelectOpen
        {
            get => _isVersionSelectOpen;
            set => Set(ref _isVersionSelectOpen, value);
        }
        public IReadOnlyList<VersionChoiceItem> VersionChoices { get; private set; } = new List<VersionChoiceItem>();
        public string SelectedVersionName => VersionChoices?.FirstOrDefault(v => v.IsSelected)?.Version ?? "未选择";
        // 是否已选版本（控制"确认"按钮显隐）
        public bool HasSelectedVersion => VersionChoices?.Any(v => v.IsSelected) == true;
        // 弹窗标题/说明：根据是开启还是关闭隔离
        public bool PendingEnableIsolation => _pendingIsolationState;
        public string IsolationDialogTitle => _pendingIsolationState ? "开启版本隔离" : "关闭版本隔离";
        public string IsolationDialogHint => _pendingIsolationState
            ? "开启后数据按版本隔离，请选择要把全局数据迁移到哪个版本（只能选一项）："
            : "关闭后数据不再按版本隔离，请选择以哪个版本为准（只能选一项）：";
        public string IsolationConfirmText => _pendingIsolationState ? "确认开启" : "确认关闭";
        private bool _pendingIsolationState;
        public ICommand ConfirmCloseIsolationCommand { get; }
        public ICommand CancelCloseIsolationCommand { get; }
        public ICommand SelectVersionCommand { get; }

        private void OpenVersionSelectPopup()
        {
            var list = new List<VersionChoiceItem>();
            try
            {
                if (Directory.Exists(PathManager.VersionsDir))
                {
                    foreach (var dir in Directory.GetDirectories(PathManager.VersionsDir).OrderBy(x => x))
                    {
                        string v = Path.GetFileName(dir);
                        if (!File.Exists(Path.Combine(dir, $"{v}.json"))) continue;
                        var meta = InstanceMetaService.Load(dir);
                        list.Add(new VersionChoiceItem(() => NotifySelectionChanged())
                        {
                            Version = v,
                            DisplayName = !string.IsNullOrWhiteSpace(meta?.Name) ? meta.Name : v,
                            IconImage = InstanceMetaService.LoadIcon(meta?.Icon ?? "Grass.png"),
                            IsSelected = false
                        });
                    }
                }
            }
            catch { }
            VersionChoices = list;
            OnPropertyChanged(nameof(VersionChoices));
            OnPropertyChanged(nameof(SelectedVersionName));
            OnPropertyChanged(nameof(HasSelectedVersion));
            OnPropertyChanged(nameof(IsolationDialogTitle));
            OnPropertyChanged(nameof(IsolationDialogHint));
            OnPropertyChanged(nameof(IsolationConfirmText));
            IsVersionSelectOpen = true;
        }

        // 勾选框直接点击时也会走这里，刷新"已选：xxx"和确认按钮显隐
        private void NotifySelectionChanged()
        {
            OnPropertyChanged(nameof(SelectedVersionName));
            OnPropertyChanged(nameof(HasSelectedVersion));
        }

        private void SelectVersion(string version)
        {
            foreach (var v in VersionChoices) v.IsSelected = v.Version == version;
            NotifySelectionChanged();
        }

        // 迁移进度状态（弹窗内显示）
        private bool _isMigrating;
        public bool IsMigrating
        {
            get => _isMigrating;
            set => Set(ref _isMigrating, value);
        }
        private double _migrateProgress;
        public double MigrateProgress
        {
            get => _migrateProgress;
            set => Set(ref _migrateProgress, value);
        }
        private string _migrateStatus = "";
        public string MigrateStatus
        {
            get => _migrateStatus;
            set => Set(ref _migrateStatus, value);
        }

        private async void ConfirmCloseIsolation()
        {
            string chosen = VersionChoices?.FirstOrDefault(v => v.IsSelected)?.Version;
            if (string.IsNullOrEmpty(chosen))
            {
                if (Application.Current.MainWindow is MainWindow mwNo)
                    mwNo.ShowToastError("请先选择一个版本");
                return;
            }

            // 双向迁移：开启=全局→选中版本隔离目录；关闭=选中版本隔离目录→全局
            string accId = CraftGate.Services.AccountService.CurrentAccount?.Id;
            if (string.IsNullOrWhiteSpace(accId)) accId = "default";
            accId = accId.Replace('\\', '_').Replace('/', '_');
            string globalDir = Path.Combine(PathManager.GameDir, "accounts", accId);
            string isolatedDir = Path.Combine(PathManager.VersionsDir, chosen, "accounts", accId);
            bool enabling = _pendingIsolationState;
            string src = enabling ? globalDir : isolatedDir;
            string dst = enabling ? isolatedDir : globalDir;

            IsMigrating = true;
            MigrateProgress = 0;
            MigrateStatus = "准备迁移数据…";
            bool ok = false;
            string error = null;
            try
            {
                ok = await Task.Run(() => CopyDirectoryWithProgress(src, dst, (done, total, name) =>
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        MigrateProgress = total == 0 ? 100 : (double)done / total * 100;
                        MigrateStatus = $"正在复制 {done}/{total}：{name}";
                    });
                }));

                if (!ok)
                    error = "复制失败，部分文件可能未迁移（原目录已保留）";
                else if (Directory.Exists(dst))
                {
                    // 复制成功才删源，且只在目标目录存在时删
                    MigrateStatus = "复制完成，正在清理旧目录…";
                    Directory.Delete(src, recursive: true);
                }
            }
            catch (Exception ex)
            {
                error = "迁移出错：" + ex.Message;
            }

            // 【无论成功或出错】滑块都要切到用户操作的目标状态，不弹回。
            ConfigManager.Settings.IsolationExitVersion = chosen;
            ConfigManager.Settings.EnableVersionIsolation = enabling;
            ConfigManager.Save();
            _enableVersionIsolation = enabling;
            OnPropertyChanged(nameof(EnableVersionIsolation));
            IsVersionSelectOpen = false;
            IsMigrating = false;

            if (error != null)
            {
                MigrateStatus = error;
                if (Application.Current.MainWindow is MainWindow mwErr)
                    mwErr.ShowToastError($"版本隔离已{(enabling ? "开启" : "关闭")}，但数据迁移异常：{error}。请手动检查文件夹。");
            }
            else if (Application.Current.MainWindow is MainWindow mw)
            {
                MigrateStatus = "迁移完成";
                mw.ShowToastSuccess(enabling
                    ? $"已开启版本隔离，全局数据已迁移到版本「{chosen}」"
                    : $"已关闭版本隔离，数据已从版本「{chosen}」迁移到全局");
            }
        }

        /// <summary>带进度的目录复制（保留目录结构，覆盖同名文件）。返回是否全部成功。</summary>
        private static bool CopyDirectoryWithProgress(string src, string dst, Action<int, int, string> progress)
        {
            if (!Directory.Exists(src)) return true; // 没有数据要迁移，视为成功
            try
            {
                var files = Directory.GetFiles(src, "*", SearchOption.AllDirectories);
                Directory.CreateDirectory(dst);
                for (int i = 0; i < files.Length; i++)
                {
                    string rel = files[i].Substring(src.Length).TrimStart('\\', '/');
                    string target = Path.Combine(dst, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(files[i], target, overwrite: true);
                    progress?.Invoke(i + 1, files.Length, rel);
                }
                return true;
            }
            catch { return false; }
        }

        public string MicrosoftClientId
        {
            get => _microsoftClientId;
            set
            {
                if (Set(ref _microsoftClientId, value))
                {
                    ConfigManager.Settings.MicrosoftClientId = value?.Trim() ?? "";
                    ConfigManager.Save();
                }
            }
        }

        // 启动项管理：所有内置启动项方块
        public System.Collections.ObjectModel.ObservableCollection<LaunchManageItem> LaunchManageItems { get; }
            = new System.Collections.ObjectModel.ObservableCollection<LaunchManageItem>();
        public ICommand SetDefaultLaunchOptionCommand { get; }
        public ICommand DeleteLaunchOptionCommand { get; }
        // 【2026-12-17】主题重启提示弹窗（切换主题色时提示重启才完全生效；浅色模式已移除）
        private bool _isThemeRestartNoticeVisible;
        public bool IsThemeRestartNoticeVisible { get => _isThemeRestartNoticeVisible; set => Set(ref _isThemeRestartNoticeVisible, value); }
        public ICommand CloseThemeRestartNoticeCommand { get; }
        public ICommand CloseThemeNoticeOnlyCommand { get; }

        // 删除启动项确认弹窗（自定义美化弹窗，替代丑陋的系统MessageBox）
        private bool _isDeleteLaunchConfirmVisible;
        public bool IsDeleteLaunchConfirmVisible { get => _isDeleteLaunchConfirmVisible; set => Set(ref _isDeleteLaunchConfirmVisible, value); }
        private LaunchManageItem _pendingDeleteLaunchItem;
        public string DeleteLaunchConfirmText { get => _pendingDeleteLaunchItem?.Name ?? ""; }
        public ICommand ConfirmDeleteLaunchCommand { get; }
        public ICommand CancelDeleteLaunchCommand { get; }

        // ===== 新增启动项页面 =====
        private bool _isAddLaunchPageOpen;
        public bool IsAddLaunchPageOpen { get => _isAddLaunchPageOpen; set => Set(ref _isAddLaunchPageOpen, value); }
        private bool _isLaunchConfigPageOpen;
        public bool IsLaunchConfigPageOpen { get => _isLaunchConfigPageOpen; set => Set(ref _isLaunchConfigPageOpen, value); }
        public ICommand OpenAddLaunchPageCommand { get; }
        public ICommand CloseLaunchConfigPageCommand { get; }
        public ICommand CloseAddLaunchPageCommand { get; }
        public ICommand SaveNewLaunchOptionCommand { get; }
        public ICommand SetNewLaunchModeCommand { get; }
        public ICommand OpenLaunchConfigCommand { get; }
        // 原版创建世界界面命令
        public ICommand SetWorldTabCommand { get; }
        public ICommand OpenDataPackPickerCommand { get; }
        public ICommand CloseDataPackPickerCommand { get; }
        public ICommand OpenBiomePickerCommand { get; }
        public ICommand CloseBiomePickerCommand { get; }
        public ICommand AddDataPackCommand { get; }
        public ICommand RemoveDataPackCommand { get; }
        public ICommand SelectBiomeCommand { get; }
        public ICommand ToggleBiomeCheckCommand { get; }
        public ICommand CycleGameModeCommand { get; }
        public ICommand CycleDifficultyCommand { get; }
        public ICommand SetGameModeCommand { get; }
        public ICommand SetDifficultyCommand { get; }
        public ICommand CycleWorldTypeCommand { get; }
        public ICommand SetWorldTypeDirectCommand { get; }
        public ICommand ToggleAllowCommandsCommand { get; }
        public ICommand ToggleStructuresCommand { get; }
        public ICommand ToggleBonusChestCommand { get; }
        public ICommand ToggleExperimentalCommand { get; }
        public ICommand OpenGameRulesCommand { get; }

        // 通知MainWindow切换到独立配置页 / 返回设置页（像账户编辑页那样）
        public event Action ConfigPageRequested;
        public event Action ConfigPageClosed;

        // 二选一模式：command / world
        private string _newLaunchMode = "command";
        public string NewLaunchMode { get => _newLaunchMode; set => Set(ref _newLaunchMode, value); }
        // 命令模式
        private string _newLaunchCommand = "";
        public string NewLaunchCommand { get => _newLaunchCommand; set => Set(ref _newLaunchCommand, value); }
        // 勾选"基础模板"时显示在输入框顶部的绿色只读默认命令（不可删除，取消勾选才消失）
        public string DefaultLaunchCommandPrefix => NewLaunchUseBaseTemplate ? "-Xmx4G -XX:+UseG1GC" : "";
        private bool _newLaunchUseBaseTemplate = true;
        public bool NewLaunchUseBaseTemplate
        {
            get => _newLaunchUseBaseTemplate;
            set
            {
                if (Set(ref _newLaunchUseBaseTemplate, value))
                {
                    // 前缀是只读的，不再往可编辑框里塞文字
                    OnPropertyChanged(nameof(DefaultLaunchCommandPrefix));
                }
            }
        }
        // 世界模板模式
        private string _newWorldSeed = "";
        public string NewWorldSeed { get => _newWorldSeed; set => Set(ref _newWorldSeed, value); }
        private string _newWorldGameMode = "生存";
        public string NewWorldGameMode { get => _newWorldGameMode; set => Set(ref _newWorldGameMode, value); }
        private string _newWorldDifficulty = "普通";
        public string NewWorldDifficulty { get => _newWorldDifficulty; set => Set(ref _newWorldDifficulty, value); }

        // 【2026-12-17】单选卡片列表（CheckCardGrid，替代原来 13 个手写 Button）
        // 图标走 IconKey(矢量)，选中态由 grid.SelectedValue 与 Value 比较，点击执行 SelectionCommand 回写 VM。
        public ObservableCollection<CheckCardItem> GameModeCards { get; } = new ObservableCollection<CheckCardItem>();
        public ObservableCollection<CheckCardItem> DifficultyCards { get; } = new ObservableCollection<CheckCardItem>();
        public ObservableCollection<CheckCardItem> WorldTypeCards { get; } = new ObservableCollection<CheckCardItem>();
        private string _newWorldBiome = "";
        public string NewWorldBiome { get => _newWorldBiome; set => Set(ref _newWorldBiome, value); }
        private bool _newWorldHardcore;
        public bool NewWorldHardcore { get => _newWorldHardcore; set => Set(ref _newWorldHardcore, value); }
        private bool _newWorldStructures = true;
        public bool NewWorldStructures { get => _newWorldStructures; set => Set(ref _newWorldStructures, value); }
        private string _newWorldType = "默认";
        public string NewWorldType
        {
            get => _newWorldType;
            set { Set(ref _newWorldType, value); OnPropertyChanged(nameof(IsSingleBiome)); OnPropertyChanged(nameof(BiomesLocked)); }
        }
        private bool _newWorldBonusChest;
        public bool NewWorldBonusChest { get => _newWorldBonusChest; set => Set(ref _newWorldBonusChest, value); }

        // ===== 原版创建世界界面（2026-12-05）=====
        private string _newWorldTab = "game"; // game / world / more
        public string NewWorldTab { get => _newWorldTab; set => Set(ref _newWorldTab, value); }
        private bool _newWorldAllowCommands; // 允许命令
        public bool NewWorldAllowCommands { get => _newWorldAllowCommands; set => Set(ref _newWorldAllowCommands, value); }
        private bool _newWorldExperimental; // 实验性内容
        public bool NewWorldExperimental { get => _newWorldExperimental; set => Set(ref _newWorldExperimental, value); }
        // 数据包双栏选择
        private bool _isDataPackPickerOpen;
        public bool IsDataPackPickerOpen { get => _isDataPackPickerOpen; set => Set(ref _isDataPackPickerOpen, value); }
        private bool _isBiomePickerOpen;
        public bool IsBiomePickerOpen { get => _isBiomePickerOpen; set => Set(ref _isBiomePickerOpen, value); }
        // 可用数据包（示例+用户下载的，这里先用内置示例）
        public System.Collections.ObjectModel.ObservableCollection<DataPackItem> AvailableDataPacks { get; } = new System.Collections.ObjectModel.ObservableCollection<DataPackItem>();
        public System.Collections.ObjectModel.ObservableCollection<DataPackItem> SelectedDataPacks { get; } = new System.Collections.ObjectModel.ObservableCollection<DataPackItem>();
        // 更多页：所有数据包卡片（带勾选框，直接勾选选择）
        public System.Collections.ObjectModel.ObservableCollection<DataPackItem> AllDataPacks { get; } = new System.Collections.ObjectModel.ObservableCollection<DataPackItem>();
        private DataPackItem _selectedAvailablePack;
        public DataPackItem SelectedAvailablePack { get => _selectedAvailablePack; set => Set(ref _selectedAvailablePack, value); }
        private DataPackItem _selectedChosenPack;
        public DataPackItem SelectedChosenPack { get => _selectedChosenPack; set => Set(ref _selectedChosenPack, value); }
        private string _dataPackSearch = "";
        public string DataPackSearch { get => _dataPackSearch; set => Set(ref _dataPackSearch, value); }
        // 生物群系选择（手风琴下拉，单选勾选框）
        public System.Collections.ObjectModel.ObservableCollection<BiomeOptionItem> BiomeOptionList { get; } = new System.Collections.ObjectModel.ObservableCollection<BiomeOptionItem>();
        // 群系勾选框是否置灰：世界类型不是"单一生物群系"时置灰(不生效)，已勾的保持勾选
        public bool BiomesLocked => !IsSingleBiome;
        private string _biomeSearch = "";
        public string BiomeSearch { get => _biomeSearch; set { if (Set(ref _biomeSearch, value)) OnPropertyChanged(nameof(FilteredBiomes)); } }
        public string[] FilteredBiomes => string.IsNullOrWhiteSpace(BiomeSearch)
            ? BiomeMap.Keys.ToArray()
            : BiomeMap.Keys.Where(k => k.Contains(BiomeSearch)).ToArray();
        // 命名弹窗（复用皮肤命名样式）
        private bool _isLaunchNameModalOpen;
        public bool IsLaunchNameModalOpen { get => _isLaunchNameModalOpen; set => Set(ref _isLaunchNameModalOpen, value); }
        // 世界模板下拉选项（中文显示，创建时映射成内部值）
        public string[] GameModeOptions => new[] { "生存", "创造", "冒险", "旁观" };
        public string[] DifficultyOptions => new[] { "和平", "简单", "普通", "困难" };
        public string[] WorldTypeOptions => new[] { "默认", "超平坦", "巨型生物群系", "单一生物群系（自定义）", "调试模式" };
        // 群系中文名→内部ID（MC minecraft:xxx）
        public static readonly System.Collections.Generic.Dictionary<string, string> BiomeMap =
            new System.Collections.Generic.Dictionary<string, string>
            {
                { "平原", "minecraft:plains" }, { "森林", "minecraft:forest" }, { "热带草原", "minecraft:savanna" },
                { "沙漠", "minecraft:desert" }, { "针叶林", "minecraft:taiga" }, { "雪原", "minecraft:snowy_plains" },
                { "沼泽", "minecraft:swamp" }, { "丛林", "minecraft:jungle" }, { "恶地", "minecraft:badlands" },
                { "红树沼泽", "minecraft:mangrove_swamp" }, { "樱花林", "minecraft:cherry_grove" }, { "蘑菇岛", "minecraft:mushroom_fields" },
                { "裸岩山峰", "minecraft:stony_peaks" }, { "积雪山峰", "minecraft:snowy_peaks" }, { "风蚀恶地", "minecraft:eroded_badlands" },
                { "末地", "minecraft:the_end" }, { "末地高地", "minecraft:end_highlands" }, { "末地荒地", "minecraft:end_barrens" },
                { "末地内陆", "minecraft:midlands" }, { "末地小型岛屿", "minecraft:small_end_islands" },
                { "暖水海洋", "minecraft:warm_ocean" }, { "温水海洋", "minecraft:lukewarm_ocean" }, { "海洋", "minecraft:ocean" },
                { "冷水海洋", "minecraft:cold_ocean" }, { "冻洋", "minecraft:frozen_ocean" }, { "深海", "minecraft:deep_ocean" },
                { "河流", "minecraft:river" }, { "海滩", "minecraft:beach" }, { "石岸", "minecraft:stony_shore" },
                { "草甸", "minecraft:meadow" }, { "桦木森林", "minecraft:birch_forest" }, { "黑森林", "minecraft:dark_forest" },
                { "苍白之园", "minecraft:pale_garden" }, { "绯红森林", "minecraft:crimson_forest" }, { "诡异森林", "minecraft:warped_forest" },
                { "灵魂沙峡谷", "minecraft:soul_sand_valley" }, { "玄武岩三角洲", "minecraft:basalt_deltas" }
            };
        public string[] BiomeOptions => new[] { "" }.Concat(BiomeMap.Keys).ToArray();
        // 只有选了"单一生物群系（自定义）"才激活群系列表
        public bool IsSingleBiome => NewWorldType == "单一生物群系（自定义）";
        private string _newLaunchName = "我的启动项";
        public string NewLaunchName { get => _newLaunchName; set => Set(ref _newLaunchName, value); }
        public ICommand ConfirmLaunchNameCommand { get; }
        public ICommand CancelLaunchNameCommand { get; }

        // ===== 游戏配置文件间隔更新 =====
        public string[] ConfigIntervalOptions => new[] { "关闭", "每次启动", "每天", "每周", "每月", "自定义天数" };
        private string _configIntervalDisplay = "关闭";
        public string ConfigIntervalDisplay
        {
            get
            {
                // 从设置里读内部值映射成中文显示
                switch (ConfigManager.Settings.ConfigUpdateInterval)
                {
                    case "startup": return "每次启动";
                    case "daily": return "每天";
                    case "weekly": return "每周";
                    case "monthly": return "每月";
                    case "custom": return "自定义天数";
                    default: return "关闭";
                }
            }
            set
            {
                if (value == _configIntervalDisplay) return;
                _configIntervalDisplay = value;
                string internalVal = "off";
                switch (value)
                {
                    case "每次启动": internalVal = "startup"; break;
                    case "每天": internalVal = "daily"; break;
                    case "每周": internalVal = "weekly"; break;
                    case "每月": internalVal = "monthly"; break;
                    case "自定义天数": internalVal = "custom"; break;
                }
                ConfigManager.Settings.ConfigUpdateInterval = internalVal;
                ConfigManager.Save();
                OnPropertyChanged(nameof(ConfigIntervalDisplay));
                OnPropertyChanged(nameof(ConfigShowCustomDays));
                OnPropertyChanged(nameof(ConfigUpdateStatusText));
            }
        }
        public bool ConfigShowCustomDays => ConfigManager.Settings.ConfigUpdateInterval == "custom";
        public int ConfigCustomDays
        {
            get => ConfigManager.Settings.ConfigUpdateCustomDays;
            set { ConfigManager.Settings.ConfigUpdateCustomDays = value < 1 ? 1 : value; ConfigManager.Save(); OnPropertyChanged(nameof(ConfigCustomDays)); OnPropertyChanged(nameof(ConfigUpdateStatusText)); }
        }
        public string ConfigUpdateUrl
        {
            get => ConfigManager.Settings.ConfigUpdateUrl;
            set { ConfigManager.Settings.ConfigUpdateUrl = value; ConfigManager.Save(); OnPropertyChanged(nameof(ConfigUpdateUrl)); }
        }
        public string ConfigUpdateStatusText => CraftGate.Services.ConfigUpdateService.DescribeInterval();
        public ICommand RunConfigUpdateNowCommand { get; }
        private bool _isConfigMenuOpen;
        public bool IsConfigMenuOpen { get => _isConfigMenuOpen; set => Set(ref _isConfigMenuOpen, value); }
        public ICommand ToggleConfigMenuCommand { get; }
        public ICommand SetConfigIntervalCommand { get; }

        public ICommand CheckUpdateCommand { get; }
        public ICommand ToggleUpdateMenuCommand { get; }
        public ICommand SetUpdateModeCommand { get; }

        // 当前版本文字（供设置页显示）
        public string CurrentVersionText => "当前版本 v" + UpdateService.CurrentVersion;

        // 更新状态上拉菜单
        private bool _isUpdateMenuOpen;
        public bool IsUpdateMenuOpen
        {
            get => _isUpdateMenuOpen;
            set => Set(ref _isUpdateMenuOpen, value);
        }
        // 检查更新按钮的进度状态（MorphProgressButton）
        private bool _isCheckingUpdate;
        public bool IsCheckingUpdate
        {
            get => _isCheckingUpdate;
            set => Set(ref _isCheckingUpdate, value);
        }
        private int _updateCheckProgress;
        public int UpdateCheckProgress
        {
            get => _updateCheckProgress;
            set => Set(ref _updateCheckProgress, value);
        }

        // 更新模式：Auto / NotifyOnly / ForceOnly / Paused
        public string UpdateMode
        {
            get => string.IsNullOrEmpty(ConfigManager.Settings.UpdateMode) ? "Auto" : ConfigManager.Settings.UpdateMode;
            set
            {
                ConfigManager.Settings.UpdateMode = value;
                ConfigManager.Save();
                RaiseUpdateChanged();
            }
        }
        // 状态文字（设置页左侧一行显示）
        public string UpdateStatusText
        {
            get
            {
                switch (UpdateMode)
                {
                    case "NotifyOnly": return "有新版本仅通知，不自动下载";
                    case "ForceOnly": return "仅在要求强制更新时自动更新";
                    case "Paused": return "更新已暂停（手动检查仍可用）";
                    default: return "有新版本自动更新";
                }
            }
        }
        private void RaiseUpdateChanged()
        {
            OnPropertyChanged(nameof(UpdateMode));
            OnPropertyChanged(nameof(UpdateStatusText));
            OnPropertyChanged(nameof(IsAutoUpdate));
            OnPropertyChanged(nameof(IsPausedUpdate));
        }
        // 兼容旧绑定
        public bool IsAutoUpdate
        {
            get => UpdateMode == "Auto";
            set => UpdateMode = value ? "Auto" : "NotifyOnly";
        }
        public bool IsPausedUpdate => UpdateMode == "Paused";

        // 更新源仓库（owner/repo）
        public string UpdateRepo
        {
            get => ConfigManager.Settings.UpdateRepo;
            set
            {
                ConfigManager.Settings.UpdateRepo = value;
                ConfigManager.Save();
            }
        }

        /// <summary>加载所有内置启动项为管理方块，勾选状态从配置读；normal强制勾选+置灰。</summary>
        private void LoadLaunchManageItems()
        {
            LaunchManageItems.Clear();
            string defaultId = ConfigManager.Settings.DefaultLaunchOptionId;
            foreach (var def in CraftGate.Models.LaunchOptionCatalog.GetAllWithCustom())
            {
                bool visible = CraftGate.Models.LaunchOptionCatalog.IsVisible(def.Id);
                var item = new LaunchManageItem(OnLaunchCheckedChanged)
                {
                    Id = def.Id,
                    Name = def.Name,
                    ButtonText = def.ButtonText,
                    IconCode = def.IconCode,
                    CanDelete = def.CanDelete,         // 自定义项可删(垃圾桶红)，内置项置灰
                    CanUncheck = !def.ForceChecked,    // normal 勾选框置灰
                    IsDefault = def.Id == defaultId
                };
                // 强制勾选项(normal)永远选中；其余按配置的勾选状态
                item.SetCheckedSilent(def.ForceChecked || visible);
                LaunchManageItems.Add(item);
            }
        }

        // 勾选变化：写入配置JSON并保存
        private void OnLaunchCheckedChanged(LaunchManageItem item, bool isChecked)
        {
            var states = ConfigManager.Settings.LaunchOptionStates;
            states[item.Id] = isChecked;
            // 取消勾选的项如果正好是默认项，默认回退到 normal
            if (!isChecked && ConfigManager.Settings.DefaultLaunchOptionId == item.Id)
            {
                ConfigManager.Settings.DefaultLaunchOptionId = "normal";
                foreach (var m in LaunchManageItems) m.IsDefault = (m.Id == "normal");
            }
            ConfigManager.Save();
        }

        public SettingsViewModel()
        {
            var s = ConfigManager.Settings;
            _useMirror = s.UseMirror;
            _useAccentColor = s.UseAccentColor;
            _isDarkMode = s.IsDarkMode;
            _accentColor = string.IsNullOrEmpty(s.AccentColor) ? "green" : s.AccentColor;
            ApplyIconColors(); // 按设置刷新图标画刷（白/绿、选中绿/深绿）
            _downloadThreads = s.DownloadThreads;
            _maxMemoryMB = s.MaxMemoryMB;
            _enableVersionIsolation = s.EnableVersionIsolation;
            _backgroundMaterial = string.IsNullOrEmpty(s.BackgroundMaterial) ? "None" : s.BackgroundMaterial;
            _backgroundImagePath = s.BackgroundImagePath ?? "";
            _microsoftClientId = s.MicrosoftClientId ?? "";

            // ===== 启动项管理：加载所有内置启动项方块 + 勾选/默认状态 =====
            LoadLaunchManageItems();

            // 设为默认启动项
            SetDefaultLaunchOptionCommand = new RelayCommand(param =>
            {
                var item = param as LaunchManageItem;
                if (item == null || !item.IsChecked) return; // 未勾选的不能设为默认
                ConfigManager.Settings.DefaultLaunchOptionId = item.Id;
                ConfigManager.Save();
                foreach (var m in LaunchManageItems) m.IsDefault = (m.Id == item.Id);
            });

            // 删除启动项：先打开自定义确认弹窗（不再用丑陋的系统MessageBox）
            DeleteLaunchOptionCommand = new RelayCommand(param =>
            {
                var item = param as LaunchManageItem;
                if (item == null || !item.CanDelete) return;
                _pendingDeleteLaunchItem = item;
                OnPropertyChanged(nameof(DeleteLaunchConfirmText));
                IsDeleteLaunchConfirmVisible = true;
            });

            CloseThemeNoticeOnlyCommand = new RelayCommand(_ => IsThemeRestartNoticeVisible = false);

            // 【2026-12-17】点确定后自动重启程序（主题需重启才完全生效）
            CloseThemeRestartNoticeCommand = new RelayCommand(_ =>
            {
                IsThemeRestartNoticeVisible = false;
                try
                {
                    ConfigManager.Save(); // 确保主题设置已落盘
                    string exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
                    if (!string.IsNullOrEmpty(exe))
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
                    Application.Current.Shutdown();
                }
                catch (Exception ex)
                {
                    System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_crash.log"),
                        "[重启失败] " + ex.Message + "\n");
                }
            });

            CancelDeleteLaunchCommand = new RelayCommand(_ =>
            {
                IsDeleteLaunchConfirmVisible = false;
                _pendingDeleteLaunchItem = null;
            });

            ConfirmDeleteLaunchCommand = new RelayCommand(_ =>
            {
                var item = _pendingDeleteLaunchItem;
                IsDeleteLaunchConfirmVisible = false;
                _pendingDeleteLaunchItem = null;
                if (item == null || !LaunchManageItems.Contains(item)) return;
                LaunchManageItems.Remove(item);
                var states = ConfigManager.Settings.LaunchOptionStates;
                if (states.ContainsKey(item.Id)) states.Remove(item.Id);
                // 【关键】从持久化配置里移除，否则重启后自定义项又回来
                var customs = ConfigManager.Settings.CustomLaunchOptions;
                if (customs != null)
                {
                    var c = customs.FirstOrDefault(x => x.Id == item.Id);
                    if (c != null) customs.Remove(c);
                }
                if (ConfigManager.Settings.DefaultLaunchOptionId == item.Id)
                    ConfigManager.Settings.DefaultLaunchOptionId = "normal";
                ConfigManager.Save();
                CustomLaunchOptionsStore.Save(customs ?? new List<CraftGate.Models.CustomLaunchOption>());
            });

            // ===== 新增启动项页面 =====
            OpenAddLaunchPageCommand = new RelayCommand(_ =>
            {
                // 重置表单
                NewLaunchMode = "command";
                NewLaunchCommand = "";
                NewLaunchUseBaseTemplate = true;
                NewWorldSeed = ""; NewWorldGameMode = "生存"; NewWorldDifficulty = "普通";
                NewWorldBiome = ""; NewWorldType = "默认"; NewWorldBonusChest = false; NewWorldHardcore = false; NewWorldStructures = true;
                NewWorldTab = "game"; NewWorldAllowCommands = false; NewWorldExperimental = false;
                // 数据包：自动扫描 .CG/DataPacks 下的 zip 和目录
                AvailableDataPacks.Clear();
                AllDataPacks.Clear();
                foreach (var p in DataPackService.ScanDataPacks()) { AvailableDataPacks.Add(p); AllDataPacks.Add(p); }
                SelectedDataPacks.Clear();
                // 群系列表初始化（默认都不勾）
                BiomeOptionList.Clear();
                foreach (var kv in BiomeMap) BiomeOptionList.Add(new BiomeOptionItem { Name = kv.Key, Id = kv.Value });
                IsAddLaunchPageOpen = true;
            });
            CloseAddLaunchPageCommand = new RelayCommand(_ => { IsAddLaunchPageOpen = false; IsLaunchNameModalOpen = false; });
            CloseLaunchConfigPageCommand = new RelayCommand(_ =>
            {
                IsLaunchConfigPageOpen = false;
                ConfigPageClosed?.Invoke(); // 返回设置页
            });
            // 名称框"下一步"：关弹窗、MainWindow切到独立配置页
            OpenLaunchConfigCommand = new RelayCommand(_ =>
            {
                if (string.IsNullOrWhiteSpace(NewLaunchName)) { NewLaunchName = "我的启动项"; }
                IsAddLaunchPageOpen = false;
                IsLaunchConfigPageOpen = true;
                ConfigPageRequested?.Invoke();
            });
            // 类型卡片切换（命令 / 世界模板）
            SetNewLaunchModeCommand = new RelayCommand(param =>
            {
                string mode = param as string;
                if (!string.IsNullOrEmpty(mode)) NewLaunchMode = mode;
            });

            // ===== 原版创建世界界面命令 =====
            SetWorldTabCommand = new RelayCommand(param => { if (param is string t) NewWorldTab = t; });
            OpenDataPackPickerCommand = new RelayCommand(_ =>
            {
                // 每次打开都重新扫描 .CG/DataPacks（用户可能刚放入新包）
                var scan = DataPackService.ScanDataPacks();
                var chosenNames = SelectedDataPacks.Select(p => p.Name).ToHashSet();
                AvailableDataPacks.Clear();
                foreach (var p in scan.Where(p => !chosenNames.Contains(p.Name))) AvailableDataPacks.Add(p);
                IsDataPackPickerOpen = true;
            });
            CloseDataPackPickerCommand = new RelayCommand(_ => IsDataPackPickerOpen = false);
            OpenBiomePickerCommand = new RelayCommand(_ => IsBiomePickerOpen = true);
            CloseBiomePickerCommand = new RelayCommand(_ => IsBiomePickerOpen = false);
            AddDataPackCommand = new RelayCommand(_ =>
            {
                if (SelectedAvailablePack == null) return;
                if (!SelectedDataPacks.Contains(SelectedAvailablePack))
                    SelectedDataPacks.Add(SelectedAvailablePack);
                AvailableDataPacks.Remove(SelectedAvailablePack);
                SelectedAvailablePack = null;
            });
            RemoveDataPackCommand = new RelayCommand(_ =>
            {
                if (SelectedChosenPack == null) return;
                if (!AvailableDataPacks.Contains(SelectedChosenPack))
                    AvailableDataPacks.Add(SelectedChosenPack);
                SelectedDataPacks.Remove(SelectedChosenPack);
                SelectedChosenPack = null;
            });
            SelectBiomeCommand = new RelayCommand(param =>
            {
                if (param is string biome) { NewWorldBiome = biome; IsBiomePickerOpen = false; }
            });
            // 群系单选勾选：勾一个自动取消其他；锁定状态下不允许改
            ToggleBiomeCheckCommand = new RelayCommand(param =>
            {
                if (BiomesLocked) return; // 置灰时不生效
                var item = param as BiomeOptionItem;
                if (item == null) return;
                bool newState = !item.IsChecked;
                foreach (var b in BiomeOptionList) b.IsChecked = false; // 单选：先全清
                item.IsChecked = newState;
                NewWorldBiome = newState ? item.Name : "";
            });
            SetGameModeCommand = new RelayCommand(param => { if (param is string m) NewWorldGameMode = m; });
            SetDifficultyCommand = new RelayCommand(param => { if (param is string d) NewWorldDifficulty = d; });
            CycleGameModeCommand = new RelayCommand(_ =>
            {
                var a = GameModeOptions; int i = Array.IndexOf(a, NewWorldGameMode);
                NewWorldGameMode = a[(i + 1) % a.Length];
            });
            CycleDifficultyCommand = new RelayCommand(_ =>
            {
                var a = DifficultyOptions; int i = Array.IndexOf(a, NewWorldDifficulty);
                NewWorldDifficulty = a[(i + 1) % a.Length];
            });
            SetWorldTypeDirectCommand = new RelayCommand(param => { if (param is string t) NewWorldType = t; });
            CycleWorldTypeCommand = new RelayCommand(_ =>
            {
                var a = WorldTypeOptions; int i = Array.IndexOf(a, NewWorldType);
                NewWorldType = a[(i + 1) % a.Length];
            });

            // 【2026-12-17】构建单选卡片列表（CheckCardGrid 数据驱动）
            void BuildCards(ObservableCollection<CheckCardItem> target, string[] values, string[] iconKeys, ICommand sel)
            {
                target.Clear();
                for (int i = 0; i < values.Length; i++)
                    target.Add(new CheckCardItem
                    {
                        Name = values[i],
                        Value = values[i],
                        IconKey = iconKeys != null ? iconKeys[i] : values[i],
                        SelectionCommand = sel
                    });
            }
            BuildCards(GameModeCards, new[] { "生存", "创造", "冒险", "旁观" }, null, SetGameModeCommand);
            BuildCards(DifficultyCards, new[] { "和平", "简单", "普通", "困难" }, null, SetDifficultyCommand);
            BuildCards(WorldTypeCards,
                new[] { "默认", "超平坦", "巨型生物群系", "单一生物群系（自定义）", "调试模式" },
                new[] { "默认", "超平坦", "巨型生物群系", "单一生物群系", "调试模式" },
                SetWorldTypeDirectCommand);
            ToggleAllowCommandsCommand = new RelayCommand(_ => NewWorldAllowCommands = !NewWorldAllowCommands);
            ToggleStructuresCommand = new RelayCommand(_ => NewWorldStructures = !NewWorldStructures);
            ToggleBonusChestCommand = new RelayCommand(_ => NewWorldBonusChest = !NewWorldBonusChest);
            ToggleExperimentalCommand = new RelayCommand(_ => NewWorldExperimental = !NewWorldExperimental);
            OpenGameRulesCommand = new RelayCommand(_ =>
            {
                if (Application.Current.MainWindow is MainWindow mw) mw.ShowToastError("游戏规则将在创建后的世界中通过 /gamerule 调整");
            });
            // 创建按钮（效果1）：直接创建，不再二次弹窗
            SaveNewLaunchOptionCommand = new RelayCommand(_ =>
            {
                if (NewLaunchMode == "command" && string.IsNullOrWhiteSpace(NewLaunchCommand))
                {
                    if (Application.Current.MainWindow is MainWindow mw) mw.ShowToastError("请先输入启动命令");
                    return;
                }
                string name = (NewLaunchName ?? "").Trim();
                if (string.IsNullOrEmpty(name)) name = "我的启动项";
                if (name.Length > 16) name = name.Substring(0, 16);

                string modeVal = NewWorldGameMode == "创造" ? "creative" : NewWorldGameMode == "冒险" ? "adventure"
                               : NewWorldGameMode == "旁观" ? "spectator" : "survival";
                string diffVal = NewWorldDifficulty == "和平" ? "peaceful" : NewWorldDifficulty == "简单" ? "easy"
                               : NewWorldDifficulty == "困难" ? "hard" : "normal";
                // 世界类型中文→内部值
                string worldTypeVal = NewWorldType == "超平坦" ? "flat" : NewWorldType == "巨型生物群系" ? "large_biomes"
                                    : NewWorldType == "单一生物群系（自定义）" ? "single" : NewWorldType == "调试模式" ? "debug" : "noise";
                // 群系中文→minecraft:ID
                string biomeVal = "";
                // 【2026-12-06】群系只在"单一生物群系"类型时生效；其他类型即使有勾选项也不写入
                if (IsSingleBiome && !string.IsNullOrWhiteSpace(NewWorldBiome))
                    biomeVal = BiomeMap.TryGetValue(NewWorldBiome.Trim(), out var id) ? id : NewWorldBiome.Trim();
                var opt = new CraftGate.Models.CustomLaunchOption
                {
                    Id = "custom_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                    Name = name,
                    Mode = NewLaunchMode,
                    Command = (NewLaunchMode == "command" && NewLaunchUseBaseTemplate
                                ? DefaultLaunchCommandPrefix + " " : "")
                              + (NewLaunchCommand?.Trim() ?? ""),
                    WorldSeed = NewWorldSeed?.Trim() ?? "",
                    GameMode = modeVal,
                    Difficulty = diffVal,
                    Biome = biomeVal,
                    WorldType = worldTypeVal,
                    BonusChest = NewWorldBonusChest,
                    Hardcore = NewWorldHardcore,
                    GenerateStructures = NewWorldStructures,
                    AllowCommands = NewWorldAllowCommands,
                    Experimental = NewWorldExperimental,
                    DataPacks = string.Join(",", AllDataPacks.Where(p => p.IsChecked).Select(p => p.Name))
                };
                var customs = ConfigManager.Settings.CustomLaunchOptions;
                if (customs == null) { customs = new List<CraftGate.Models.CustomLaunchOption>(); ConfigManager.Settings.CustomLaunchOptions = customs; }
                customs.Add(opt);
                ConfigManager.Settings.LaunchOptionStates[opt.Id] = true; // 默认显示
                ConfigManager.Save();
                CustomLaunchOptionsStore.Save(customs); // 独立JSON文件存储

                LoadLaunchManageItems(); // 刷新列表
                IsLaunchNameModalOpen = false;
                IsAddLaunchPageOpen = false;
                IsLaunchConfigPageOpen = false;
                ConfigPageClosed?.Invoke(); // 保存后返回设置页列表
                if (Application.Current.MainWindow is MainWindow mwOk)
                    mwOk.ShowToastSuccess($"已添加启动项：{name}");
            });

            // 检查更新：调 GitHub Releases，结果用 Toast 反馈
            ToggleUpdateMenuCommand = new RelayCommand(_ => IsUpdateMenuOpen = !IsUpdateMenuOpen);
            SetUpdateModeCommand = new RelayCommand(param =>
            {
                string mode = param as string;
                if (string.IsNullOrEmpty(mode)) return;
                if (mode == "True") mode = "Auto";   // 兼容旧参数
                if (mode == "False") mode = "Paused";
                if (mode != "Auto" && mode != "NotifyOnly" && mode != "ForceOnly" && mode != "Paused") return;

                UpdateMode = mode;
                IsUpdateMenuOpen = false;
                string label = UpdateStatusText;
                if (Application.Current.MainWindow is MainWindow mwMode)
                    mwMode.ShowToastSuccess("更新模式：" + label);
            });

            // 【立即更新游戏配置文件】手动触发一次，用当前选中的版本+账户目录
            RunConfigUpdateNowCommand = new RelayCommand(_ =>
            {
                try
                {
                    string logText = CraftGate.Services.ConfigUpdateService.ClearCaches(null);
                    OnPropertyChanged(nameof(ConfigUpdateStatusText));
                    if (Application.Current.MainWindow is MainWindow mwDone)
                        mwDone.ShowToastSuccess("本地缓存已清理");
                    if (!string.IsNullOrEmpty(logText))
                        System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_configupdate.log"),
                            DateTime.Now + "\n" + logText + "\n\n");
                }
                catch (Exception ex)
                {
                    if (Application.Current.MainWindow is MainWindow mwErr)
                        mwErr.ShowToast("缓存清理失败", ex.Message, isDownload: true);
                }
            });

            ToggleConfigMenuCommand = new RelayCommand(_ => IsConfigMenuOpen = !IsConfigMenuOpen);
            SetConfigIntervalCommand = new RelayCommand(param =>
            {
                string v = param as string;
                if (string.IsNullOrEmpty(v)) return;
                ConfigIntervalDisplay = v;
                IsConfigMenuOpen = false;
                if (Application.Current.MainWindow is MainWindow mwCfg)
                    mwCfg.ShowToastSuccess("缓存更新间隔：" + ConfigUpdateStatusText);
            });

            CheckUpdateCommand = new RelayCommand(async _ =>
            {
                if (IsCheckingUpdate) return;
                IsCheckingUpdate = true;
                UpdateCheckProgress = 30;
                try
                {
                    var r = await UpdateService.CheckAsync();
                    UpdateCheckProgress = 100;
                    if (!r.Success)
                    {
                        if (Application.Current.MainWindow is MainWindow mwErr)
                            mwErr.ShowToastError("检查更新失败：" + (r.Error ?? "未知错误"));
                        return;
                    }
                    if (r.HasUpdate)
                    {
                        if (Application.Current.MainWindow is MainWindow mwNew)
                            mwNew.ShowUpdateDialog(r);
                    }
                    else
                    {
                        if (Application.Current.MainWindow is MainWindow mwOk)
                            mwOk.ShowToastSuccess($"已是最新版本 v{UpdateService.CurrentVersion}");
                    }
                }
                finally { IsCheckingUpdate = false; UpdateCheckProgress = 0; }
            });

            // 打开账户/游戏数据文件夹
            OpenAccountFolderCommand = new RelayCommand(_ => OpenFolder(GetAccountVersionDir()));
            OpenSavesFolderCommand = new RelayCommand(_ => OpenFolder(Path.Combine(GetAccountVersionDir(), "saves")));
            OpenModsFolderCommand = new RelayCommand(_ => OpenFolder(Path.Combine(GetAccountVersionDir(), "mods")));
            OpenConfigFolderCommand = new RelayCommand(_ => OpenFolder(Path.Combine(GetAccountVersionDir(), "config")));
            OpenGameRootFolderCommand = new RelayCommand(_ => OpenFolder(PathManager.GameDir));

            SelectImageCommand = new RelayCommand(_ => SelectBackgroundImage());
            SelectMaterialCommand = new RelayCommand(param =>
            {
                if (param is string value) BackgroundMaterial = value;
            });

            ConfirmCloseIsolationCommand = new RelayCommand(_ => ConfirmCloseIsolation());
            CancelCloseIsolationCommand = new RelayCommand(_ => IsVersionSelectOpen = false);
            SelectVersionCommand = new RelayCommand(p => { if (p is string v) SelectVersion(v); });

            SyncMaterialSelection(_backgroundMaterial);
        }

        private void SyncMaterialSelection(string value)
        {
            foreach (var option in MaterialOptions)
                option.IsSelected = option.Value == value;
        }

        private void ApplyMaterialToWindow(string material)
        {
            if (Application.Current.MainWindow is MainWindow mainWin)
            {
                mainWin.ApplyBackgroundMaterial(material);
            }
        }

        /// <summary>
        /// 找当前账户"最近使用"的版本隔离目录：扫描 versions/*/accounts/{id}，取最后写入的那个。
        /// 没启用版本隔离时退回 .minecraft/accounts/{id}。
        /// </summary>
        private string GetAccountVersionDir()
        {
            string accId = CraftGate.Services.AccountService.CurrentAccount?.Id;
            if (string.IsNullOrEmpty(accId)) return PathManager.GameDir;

            string best = null;
            DateTime bestTime = DateTime.MinValue;
            try
            {
                if (Directory.Exists(PathManager.VersionsDir))
                {
                    foreach (var verDir in Directory.GetDirectories(PathManager.VersionsDir))
                    {
                        string accDir = Path.Combine(verDir, "accounts", accId);
                        if (!Directory.Exists(accDir)) continue;
                        var t = Directory.GetLastWriteTime(accDir);
                        if (t > bestTime) { bestTime = t; best = accDir; }
                    }
                }
            }
            catch { }
            return best ?? Path.Combine(PathManager.GameDir, "accounts", accId);
        }

        private void OpenFolder(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
                    Directory.CreateDirectory(path);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                if (Application.Current.MainWindow is MainWindow mw)
                    mw.ShowToastError("打开文件夹失败：" + ex.Message);
            }
        }

        private void SelectBackgroundImage()
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择背景图片",
                Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.webp|所有文件|*.*",
                CheckFileExists = true
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                // 复制到配置目录，避免原图被移动/删除后失效
                string dir = Path.Combine(PathManager.ConfigDir, "Background");
                Directory.CreateDirectory(dir);
                string ext = Path.GetExtension(dialog.FileName);
                string dest = Path.Combine(dir, "background" + ext);
                File.Copy(dialog.FileName, dest, true);

                _backgroundImagePath = dest;
                ConfigManager.Settings.BackgroundImagePath = dest;
                ConfigManager.Save();
                OnPropertyChanged(nameof(BackgroundImagePath));

                // 选完图片自动切换到"图片"材质。
                // 注意：即便当前值已经是 Image，也必须强制刷新图片层（setter 在值未变时会短路），
                // 否则会出现"选了图片不生效、要切到别的效果再切回来才行"的问题。
                if (_backgroundMaterial == "Image")
                {
                    if (Application.Current.MainWindow is MainWindow currentWin)
                        currentWin.ApplyBackgroundMaterial("Image");
                }
                else
                {
                    BackgroundMaterial = "Image";
                }
            }
            catch (Exception ex)
            {
                if (Application.Current.MainWindow is MainWindow mainWin)
                    mainWin.ShowToastError("设置图片背景失败：" + ex.Message);
            }
        }

        private void SaveSettings()
        {
            ConfigManager.Settings.UseMirror = UseMirror;
            ConfigManager.Settings.DownloadThreads = DownloadThreads;
            ConfigManager.Settings.MaxMemoryMB = MaxMemoryMB;
            ConfigManager.Settings.EnableVersionIsolation = EnableVersionIsolation;
            ConfigManager.Settings.UseAccentColor = UseAccentColor; // 2026-12-05补：强调色持久化
            ConfigManager.Save();
        }
    }
}