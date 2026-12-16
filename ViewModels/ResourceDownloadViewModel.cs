using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using CraftGate.Models;
using CraftGate.Services;
using CraftGate.Core.Game;

namespace CraftGate.ViewModels
{
    public class ResourceDownloadViewModel : ViewModelBase
    {
        // 只认 release 稳定版（version_type 缺失时按版本号兜底）
        private static bool IsStableVersion(ModrinthVersion v)
        {
            if (v == null) return false;
            if (!string.IsNullOrEmpty(v.VersionType))
                return v.VersionType.Equals("release", StringComparison.OrdinalIgnoreCase);
            var n = (v.VersionNumber ?? "").ToLowerInvariant();
            return !n.Contains("beta") && !n.Contains("alpha") && !n.Contains("-rc") && !n.Contains("preview");
        }

        // 本地已安装版本信息：目录名 + 解析出的 MC 版本 + 加载器
        private class InstalledVersionInfo
        {
            public string DirName { get; set; }
            public string McVersion { get; set; }
            public string Loader { get; set; }
        }

        private string _searchText = "";
        private string _selectedType = "mod";
        private string _currentInstanceVersion = ""; // 当前启动实例完整版本(如26.3-fabric-0.20.1)，无loader资源装这里
        private string _versionPageFilter = ""; // 版本选择弹窗内的MC版本筛选
        // 【本次下载目标】来自用户实际点击的版本项的GameVersions/Loaders，
        // 主模组和依赖都按这个版本+加载器找已装目录，不按各自版本猜。
        private string _downloadTargetMc = "";
        private string _downloadTargetLoader = "";
        // 【保存到文件夹】用户手动指定的保存根目录（覆盖自动匹配），空=自动
        private string _downloadFolderOverride = "";
        private List<ModrinthVersion> _versionPageAllVersions = new List<ModrinthVersion>(); // 当前资源全部版本(用于筛选重建)
        private bool _isLoading;
        private bool _isLoadingMore;
        private string _statusText = "正在加载热门资源...";

        private string _currentMcVersion = "1.21.10";
        private string _currentLoader = ""; // 👈 新增：当前加载器

        private bool _isVersionSelectVisible;
        private bool _isDependencyPopupVisible;

        private ModrinthProject _selectedProjectForDownload;
        private string _lastInstallDir;   // 最近一次下载的安装目录，用于完成后提示用户装到哪了
        private HashSet<string> _installedModNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>扫描当前账户所有版本目录下已安装的 mod 文件名（含账户隔离目录）。每次进版本页都重扫，避免缓存导致识别不准。</summary>
        private void RefreshInstalledMods()
        {
            _installedModNames.Clear();
            try
            {
                string accountId = CraftGate.Services.AccountService.CurrentAccount?.Id;
                if (string.IsNullOrEmpty(accountId)) return;

                // 【随版本隔离开关动态扫描】
                // 开启隔离：mods 在 versions/{版本}/accounts/{账户}/mods
                // 关闭隔离：mods 在 .minecraft/accounts/{账户}/mods（迁移后的位置）
                var scanDirs = new System.Collections.Generic.List<string>();
                if (ConfigManager.Settings.EnableVersionIsolation)
                {
                    // 【2026-12-15修复#4】只扫描【当前实例】的mods目录，不再遍历所有版本。
                    // 之前遍历全部版本目录 → 1.21.1装的mod在26.2实例也被判"已安装"→默认不勾选→
                    // 目标目录其实没有该mod，启动崩溃。
                    string currentDir = FindDirForVersion(_currentMcVersion, _currentLoader);
                    if (!string.IsNullOrEmpty(currentDir))
                        scanDirs.Add(Path.Combine(PathManager.GetVersionDir(currentDir), "accounts", accountId, "mods"));
                    else if (Directory.Exists(PathManager.VersionsDir))
                        foreach (var verDir in Directory.GetDirectories(PathManager.VersionsDir))
                            scanDirs.Add(Path.Combine(verDir, "accounts", accountId, "mods"));
                }
                else
                {
                    scanDirs.Add(Path.Combine(PathManager.GameDir, "accounts", accountId, "mods"));
                }
                foreach (string mods in scanDirs)
                {
                    if (!Directory.Exists(mods)) continue;
                    foreach (var f in Directory.GetFiles(mods, "*.jar"))
                        _installedModNames.Add(NormalizeModName(Path.GetFileNameWithoutExtension(f)));
                }
            }
            catch { }
        }

        /// <summary>把 mod 文件名归一化为可比较的标识：去掉版本号/loader 前缀等，只留 mod 主名。</summary>
        private static string NormalizeModName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return "";
            var s = fileName.ToLowerInvariant();
            // 去掉常见 loader 前缀与版本号尾部，例如 iris-fabric-1.9.6+mc1.21.8 -> iris
            foreach (var loader in new[] { "-fabric-", "-forge-", "-neoforge-", "-quilt-" })
            {
                int i = s.IndexOf(loader);
                if (i > 0) { s = s.Substring(0, i); break; }
            }
            // 去掉 -数字 及之后
            var m = System.Text.RegularExpressions.Regex.Match(s, @"-\d");
            if (m.Success) s = s.Substring(0, m.Index);
            return s.Trim('-', '_', ' ');
        }
        private string _popupTitle;
        private bool _isLoadingVersions;

        private int _currentOffset = 0;
        private const int PageLimit = 50;
        private CancellationTokenSource _searchCts;
        private static readonly HttpClient _imageClient = new HttpClient();
        private static SemaphoreSlim _translateSemaphore = new SemaphoreSlim(3);
        private static SemaphoreSlim _iconSemaphore = new SemaphoreSlim(4); // 图标并发限流，避免瞬间几十个请求导致界面"太忙"

        static ResourceDownloadViewModel()
        {
            _imageClient.DefaultRequestHeaders.Add("User-Agent", "CraftGate/1.0 (contact@craftgate.com)");
            _imageClient.Timeout = TimeSpan.FromSeconds(15);
        }

        public string SearchText { get => _searchText; set => Set(ref _searchText, value); }
        public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }
        public bool IsLoadingMore { get => _isLoadingMore; set => Set(ref _isLoadingMore, value); }
        public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
        public string PopupTitle { get => _popupTitle; set => Set(ref _popupTitle, value); }

        public bool IsVersionSelectVisible { get => _isVersionSelectVisible; set => Set(ref _isVersionSelectVisible, value); }
        public bool IsDependencyPopupVisible { get => _isDependencyPopupVisible; set => Set(ref _isDependencyPopupVisible, value); }
        public bool IsLoadingVersions { get => _isLoadingVersions; set => Set(ref _isLoadingVersions, value); }

        public ObservableCollection<ModrinthProject> Results { get; } = new ObservableCollection<ModrinthProject>();
        public ObservableCollection<VersionGroup> GroupedVersions { get; } = new ObservableCollection<VersionGroup>();
        // 版本选择界面分两块：兼容（支持本地已安装 MC 版本）/ 其他
        public ObservableCollection<VersionGroup> CompatibleGroups { get; } = new ObservableCollection<VersionGroup>();
        public ObservableCollection<VersionGroup> OtherGroups { get; } = new ObservableCollection<VersionGroup>();
        public ObservableCollection<DependencyDisplayItem> DownloadConfirmationList { get; } = new ObservableCollection<DependencyDisplayItem>();

        public ICommand SearchCommand { get; }
        public ICommand LoadMoreCommand { get; }
        public ICommand FilterCommand { get; }
        public ICommand VersionFilterCommand { get; }
        public ICommand ShowVersionPageCommand { get; }
        public ICommand CloseVersionPageCommand { get; }
        public ICommand PrepareDownloadCommand { get; }
        public ICommand ConfirmDependenciesCommand { get; }
        public ICommand CloseDependencyPopupCommand { get; }
        public ICommand ToggleAllDependenciesCommand { get; }
        public ICommand SaveToFolderCommand { get; }

        public ResourceDownloadViewModel()
        {
            SearchCommand = new RelayCommand(_ => _ = SearchAsync());
            LoadMoreCommand = new RelayCommand(_ => _ = LoadMoreAsync());
            FilterCommand = new RelayCommand(type =>
            {
                if (type != null) { _selectedType = type.ToString(); _ = SearchAsync(); }
            });
            // MC版本筛选：在版本选择弹窗内过滤版本组，不重新搜索
            VersionFilterCommand = new RelayCommand(mcVer =>
            {
                string v = mcVer?.ToString() ?? "";
                _versionPageFilter = v;
                StatusText = string.IsNullOrEmpty(v) ? "显示全部MC版本" : $"仅显示 MC {v} 的版本";
                RebuildVersionGroups();
            });

            ShowVersionPageCommand = new RelayCommand(param => _ = ShowVersionPageAsyncSafely(param as ModrinthProject));
            CloseVersionPageCommand = new RelayCommand(_ => IsVersionSelectVisible = false);
            PrepareDownloadCommand = new RelayCommand(async param => await RunSafely(() => PrepareDownloadAsync(param as ModrinthVersion)));
            ConfirmDependenciesCommand = new RelayCommand(async _ => await RunSafely(ExecuteDownloadAsync));
            CloseDependencyPopupCommand = new RelayCommand(_ =>
            {
                IsDependencyPopupVisible = false;
                _downloadFolderOverride = ""; // 关闭时清空手动指定，下次重新自动匹配
            });

            // 【保存到文件夹】弹 Win11 风格文件夹选择器，覆盖本次下载的保存根目录
            SaveToFolderCommand = new RelayCommand(_ =>
            {
                string picked = CraftGate.Helpers.ModernFolderDialog.ShowDialog(
                    "选择保存文件夹（下载的模组将存到这里）", PathManager.GameDir);
                if (string.IsNullOrEmpty(picked)) return;
                _downloadFolderOverride = picked;
                // 刷新确认列表里显示的路径
                foreach (var item in DownloadConfirmationList)
                    item.TargetPath = GetTargetDir(item.ProjectInfo, item.VersionInfo);
                StatusText = $"保存位置已改为: {picked}";
            });

            ToggleAllDependenciesCommand = new RelayCommand(_ =>
            {
                bool allSelected = DownloadConfirmationList.All(d => d.IsSelected);
                foreach (var dep in DownloadConfirmationList) dep.IsSelected = !allSelected;
            });

            // 窗口不可见时不发起自动搜索，恢复可见时补跑（省网络/CPU）
            VisibilityService.RunWhenVisible(() => _ = SearchAsync());
        }

        // 下载流程诊断日志：写到 Logs/download_debug.log，卡住时看最后一行即可定位
        private static void DbgLog(string msg)
        {
            string line = $"[{DateTime.Now:HH:mm:ss.fff}] {msg}{Environment.NewLine}";
            // 双保险：程序目录 + 系统临时目录，总有一处可写
            try
            {
                Directory.CreateDirectory(PathManager.LogsDir);
                File.AppendAllText(Path.Combine(PathManager.LogsDir, "download_debug.log"), line);
            }
            catch { }
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "craftgate_download_debug.log"), line);
            }
            catch { }
        }

        // 统一包裹异步命令：任何异常都写进状态栏并提示，避免"无声卡住"
        private async Task RunSafely(Func<Task> action)
        {
            try { await action().ConfigureAwait(true); }
            catch (Exception ex)
            {
                DbgLog("【异常】" + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace);
                StatusText = "操作失败: " + ex.Message;
                if (Application.Current.MainWindow is MainWindow mw)
                    mw.ShowToastError("操作失败: " + ex.Message);
            }
        }

        private Task ShowVersionPageAsyncSafely(ModrinthProject project)
        {
            return RunSafely(() => ShowVersionPageAsync(project));
        }

        // 👇 核心修复：用正则分离纯版本号和加载器
        public void SetMcVersion(string rawVersion)
        {
            if (string.IsNullOrEmpty(rawVersion) || rawVersion == "无可用版本") return;

            // 保存完整实例版本（如 26.3-fabric-0.20.1）：无loader资源(光影/数据包/资源包)要装到当前实例目录
            _currentInstanceVersion = rawVersion;

            // 用兼容服务统一解析版本号和加载器（含 NeoForge 识别）
            ModCompatibilityService.ParseVersionId(rawVersion, out string mcVer, out string loader);
            _currentMcVersion = mcVer;
            _currentLoader = loader;

            string loaderText = string.IsNullOrEmpty(_currentLoader) ? "原版" : _currentLoader;
            StatusText = $"已切换筛选: MC {_currentMcVersion} ({loaderText})";

            VisibilityService.RunWhenVisible(() => _ = SearchAsync());
        }

        private async Task SearchAsync()
        {
            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;

            IsLoading = true;
            _currentOffset = 0;
            Results.Clear();
            StatusText = "正在处理搜索请求...";

            string query = SearchText.Trim();
            if (!string.IsNullOrEmpty(query))
            {
                string translatedQuery = await ModrinthService.TranslateToEnglishViaMCModAsync(query);
                if (translatedQuery != query)
                {
                    StatusText = $"已识别“{query}”为“{translatedQuery}”，正在搜索...";
                    query = translatedQuery;
                    await Task.Delay(300);
                }
            }

            await FetchNextPageAsync(query, token, isFirstPage: true);
            IsLoading = false;
        }

        private async Task LoadMoreAsync()
        {
            if (IsLoading || IsLoadingMore) return;

            IsLoadingMore = true;
            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;

            string query = SearchText.Trim();
            string translatedQuery = await ModrinthService.TranslateToEnglishViaMCModAsync(query);
            if (translatedQuery != query) query = translatedQuery;

            await FetchNextPageAsync(query, token, isFirstPage: false);
            IsLoadingMore = false;
        }

        private async Task FetchNextPageAsync(string query, CancellationToken token, bool isFirstPage)
        {
            // 👇 传入 loader 参数（搜索已放宽，这里本地计算兼容性并排序）
            var hits = await ModrinthService.SearchAsync(query, _selectedType, _currentMcVersion, _currentLoader, _currentOffset, PageLimit, token);

            // 计算每个结果对当前环境的兼容性，兼容的排在前面
            foreach (var hit in hits)
            {
                hit.IsCompatible = ModCompatibilityService.IsVersionCompatible(
                    hit.GameVersions, hit.Loaders, _currentMcVersion, _currentLoader);
            }
            hits = hits.OrderByDescending(h => h.IsCompatible).ToList();

            if (token.IsCancellationRequested || hits == null || hits.Count == 0)
            {
                if (hits != null && hits.Count == 0 && !token.IsCancellationRequested)
                {
                    if (isFirstPage) StatusText = $"没有找到匹配 MC {_currentMcVersion} 的资源，请尝试清空搜索框或切换版本。";
                    else StatusText = "已经到底啦，没有更多结果了。";
                }
                return;
            }

            _currentOffset += hits.Count;

            for (int i = 0; i < hits.Count; i++)
            {
                if (token.IsCancellationRequested) break;

                var hit = hits[i];
                Application.Current.Dispatcher.Invoke(() => { Results.Add(hit); });

                _ = LoadIconAsync(hit);
                _ = AutoTranslateAsync(hit);

                if (i > 0 && i % 5 == 0)
                {
                    StatusText = $"已加载 {Results.Count} 个结果...";
                    await Task.Delay(50, token);
                }
            }

            if (!token.IsCancellationRequested)
            {
                StatusText = $"已加载 {Results.Count} 个结果。";
            }
        }

        private async Task AutoTranslateAsync(ModrinthProject project)
        {
            if (project == null) return;

            // ① 模组名：先同步查词库，命中则立即显示中文（无网络延迟）
            string instantName = ModTranslationService.TranslateInstant(project.Title);
            if (instantName != project.Title)
            {
                Application.Current.Dispatcher.Invoke(() => project.DisplayName = instantName);
            }

            await _translateSemaphore.WaitAsync();
            try
            {
                // ② 模组名：词库未命中则在线补漏
                if (string.Equals(project.DisplayName, project.Title, StringComparison.OrdinalIgnoreCase))
                {
                    string nameZh = await ModTranslationService.TranslateAsync(project.Title);
                    if (!string.IsNullOrEmpty(nameZh) && nameZh != project.Title)
                    {
                        Application.Current.Dispatcher.Invoke(() => project.DisplayName = nameZh);
                    }
                }

                // ③ 简介翻译（原有逻辑）
                if (!project.IsTranslated && !string.IsNullOrEmpty(project.Description))
                {
                    string translated = await ModrinthService.TranslateToChineseAsync(project.Description);
                    if (!string.IsNullOrEmpty(translated) && translated != project.Description)
                    {
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            project.Description = translated;
                            project.IsTranslated = true;
                        });
                    }
                }
            }
            catch { }
            finally { _translateSemaphore.Release(); }
        }

        private async Task LoadIconAsync(ModrinthProject project)
        {
            if (string.IsNullOrEmpty(project.IconUrl)) return;
            await _iconSemaphore.WaitAsync();
            try
            {
                var bytes = await _imageClient.GetByteArrayAsync(project.IconUrl);
                using (var stream = new MemoryStream(bytes))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 80;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    Application.Current.Dispatcher.Invoke(() => { project.IconImage = bitmap; });
                }
            }
            catch { }
            finally { _iconSemaphore.Release(); }
        }

        /// <summary>扫描本地已安装的游戏版本。前置：必须有模组加载器，纯原版不纳入。</summary>
        private static List<InstalledVersionInfo> GetInstalledMcVersions()
        {
            var list = new List<InstalledVersionInfo>();
            try
            {
                if (Directory.Exists(PathManager.VersionsDir))
                {
                    foreach (var dir in Directory.GetDirectories(PathManager.VersionsDir))
                    {
                        string v = Path.GetFileName(dir);
                        if (!File.Exists(Path.Combine(dir, $"{v}.json"))) continue;
                        ModCompatibilityService.ParseVersionId(v, out string mc, out string loader);
                        // 前置条件：必须有模组加载器（原版装不了 mod，不参与兼容判定）
                        if (string.IsNullOrEmpty(loader)) continue;
                        list.Add(new InstalledVersionInfo { DirName = v, McVersion = mc, Loader = loader });
                    }
                }
            }
            catch { }
            return list;
        }

        /// <summary>找到与指定 MC 版本+加载器匹配的真实已装版本目录名；找不到返回 null。</summary>
        private static string FindInstalledDir(string mcVersion, string loader)
        {
            var installed = GetInstalledMcVersions();
            // 优先：MC 版本相同 + 加载器兼容
            var exact = installed.FirstOrDefault(i =>
                string.Equals(i.McVersion, mcVersion, StringComparison.OrdinalIgnoreCase) &&
                ModCompatibilityService.IsLoaderCompatible(loader, i.Loader));
            if (exact != null) return exact.DirName;
            // 回退：仅 MC 版本相同（loader 目录名可能不带后缀）
            var loose = installed.FirstOrDefault(i =>
                string.Equals(i.McVersion, mcVersion, StringComparison.OrdinalIgnoreCase));
            return loose?.DirName;
        }

        /// <summary>
        /// 扫描所有已装版本目录（含不带 loader 后缀的），用于下载目标定位。
        /// 注意：游戏启动用的 gameDir = versions/&lt;versionId&gt;，与是否有 loader 无关，
        /// 所以下载/扫描必须看全部目录——不能套用"兼容判定"的 loader 前置过滤。
        /// </summary>
        private static List<InstalledVersionInfo> GetAllInstalledDirs()
        {
            var list = new List<InstalledVersionInfo>();
            try
            {
                if (Directory.Exists(PathManager.VersionsDir))
                {
                    foreach (var dir in Directory.GetDirectories(PathManager.VersionsDir))
                    {
                        string v = Path.GetFileName(dir);
                        if (!File.Exists(Path.Combine(dir, $"{v}.json"))) continue;
                        ModCompatibilityService.ParseVersionId(v, out string mc, out string loader);
                        list.Add(new InstalledVersionInfo { DirName = v, McVersion = mc, Loader = loader });
                    }
                }
            }
            catch { }
            return list;
        }

        /// <summary>
        /// 根据具体模组版本自带的 game_versions/loaders，找到应安装到的已装版本目录。
        /// 每个版本各自判定——主 mod 与依赖可能是不同加载器/版本，装到不同目录。
        /// 优先级：MC版本+加载器都兼容 > MC版本相同 > 当前筛选环境兜底。
        /// </summary>
        /// <summary>统一计算某资源的下载落点（游戏目录内按类型分子目录），确认弹窗和真正下载都调它</summary>
        private string GetTargetDir(ModrinthProject project, ModrinthVersion version)
        {
            if (project.ProjectType == "modpack")
                return Path.Combine(PathManager.LauncherDir, "Downloads", "Modpacks");

            // 【2026-12-06】资源包→实例的 resourcepacks/，数据包→.minecraft/datapacks/（两个独立目录）
            string ownTypeForRoot = NormalizeType(project.ProjectType);
            if (ownTypeForRoot == "datapack" && string.IsNullOrEmpty(_downloadFolderOverride))
                return PathManager.DataPacksDir;

            // 【保存到文件夹】用户手动指定了根目录 → 直接用它 + 类型子目录
            if (!string.IsNullOrEmpty(_downloadFolderOverride))
            {
                string typeOverride = string.IsNullOrEmpty(_selectedType) ? project.ProjectType : _selectedType;
                string subOverride = "mods";
                if (typeOverride == "shader") subOverride = "shaderpacks";
                else if (typeOverride == "datapack") subOverride = "datapacks";
                else if (typeOverride == "resourcepack") subOverride = "resourcepacks";
                return Path.Combine(_downloadFolderOverride, subOverride);
            }

            // 【安装目录锁定当前实例】2026-12-04修复：
            // 之前优先用"用户点击版本的MC版本"(如26.1.2)，但当前实例是26.1，
            // 前缀匹配失败后弹文件夹选择器，用户误选26.1目录→装进不兼容的模组→Fabric崩溃。
            // 主模组和依赖统一装到"当前正在查看的实例"，不再按各自game_version乱找目录。
            string wantedMc = !string.IsNullOrEmpty(_currentMcVersion) ? _currentMcVersion
                            : !string.IsNullOrEmpty(_versionPageFilter) ? _versionPageFilter
                            : !string.IsNullOrEmpty(_downloadTargetMc) ? _downloadTargetMc : "";
            string wantedLoader = !string.IsNullOrEmpty(_currentLoader) ? _currentLoader
                                : !string.IsNullOrEmpty(_downloadTargetLoader) ? _downloadTargetLoader : "";

            string versionForDir = null;
            if (ConfigManager.Settings.EnableVersionIsolation)
                versionForDir = FindDirForVersion(wantedMc, wantedLoader);
            else
                // 【2026-12-15修复#14】关闭版本隔离时，mods 装在 .minecraft/accounts/{账户}/mods，
                // 与版本无关。之前 versionForDir 恒 null → 无条件弹文件夹选择器，不自动装到账户目录。
                // 传一个占位版本即可（GetAccountGameDir 关隔离时忽略该参数）。
                versionForDir = "global";

            // 找不到匹配版本目录 → 返回null，让调用方弹文件夹选择器让用户自己选
            if (string.IsNullOrEmpty(versionForDir)) return null;

            string gameDir = PathManager.GetCurrentAccountGameDir(versionForDir);

            // 【决定子目录】2026-12-04修复：资源自身类型优先，tab兜底。
            // 之前一律按_selectedType(tab)，导致JJThunder这种"Modrinth注册为datapack"
            // 的资源若从mod tab搜到，被当成mod放进mods/→游戏里没反应。
            // 规则：资源自身是 datapack/shader/resourcepack/modpack 这类明确类型 → 用它；
            //       自身是 mod(通用)时 → 听tab的(Terralith从数据包tab下载就放datapacks/)。
            string own = NormalizeType(project.ProjectType);
            string tab = NormalizeType(_selectedType);
            bool ownSpecific = own == "datapack" || own == "shader" || own == "resourcepack" || own == "modpack";
            string type = ownSpecific ? own : (string.IsNullOrEmpty(tab) ? "mod" : tab);
            // 【2026-12-06】数据包→.minecraft/datapacks；资源包→实例resourcepacks（两个独立目录）
            if (type == "datapack") return PathManager.DataPacksDir;

            string sub = "mods";
            if (type == "shader") sub = "shaderpacks";
            else if (type == "resourcepack") sub = "resourcepacks";
            else if (type == "modpack") return Path.Combine(PathManager.LauncherDir, "Downloads", "Modpacks");

            return Path.Combine(gameDir, sub);
        }

        private string FindDirForVersion(string wantedMc, string wantedLoader)
        {
            var installed = GetAllInstalledDirs();
            if (installed.Count == 0) return null;

            // 【按用户选的MC版本找目录】wantedMc 如 "26.1"/"26.3"，用前缀匹配(26.1 匹配 26.1.2)
            Func<string, bool> verMatch = g => string.IsNullOrEmpty(wantedMc)
                || string.Equals(g, wantedMc, StringComparison.OrdinalIgnoreCase)
                || g.StartsWith(wantedMc + ".", StringComparison.OrdinalIgnoreCase);
            Func<string, bool> loaderMatch = l => string.IsNullOrEmpty(wantedLoader)
                || ModCompatibilityService.IsLoaderCompatible(l, wantedLoader);

            // 1) 用户选的MC版本 + 加载器都匹配的已装目录（优先，装到实例目录）
            var exact = installed.Where(i =>
                verMatch(i.McVersion) && !string.IsNullOrEmpty(i.Loader) && loaderMatch(i.Loader))
                .OrderByDescending(i => i.McVersion, Comparer<string>.Create(ModCompatibilityService.CompareVersion))
                .ToList();
            if (exact.Count > 0) return exact.First().DirName;

            // 2) 用户选的MC版本匹配、但loader不完全一致：仍优先装到该版本目录（不跨版本）
            var sameMc = installed.Where(i => verMatch(i.McVersion))
                .OrderByDescending(i => !string.IsNullOrEmpty(i.Loader))
                .ThenByDescending(i => i.McVersion, Comparer<string>.Create(ModCompatibilityService.CompareVersion))
                .ToList();
            if (sameMc.Count > 0) return sameMc.First().DirName;

            // 3) 没找到匹配用户版本 → 返回null，调用方弹文件夹选择器
            return null;
        }

        private async Task ShowVersionPageAsync(ModrinthProject project)
        {
            if (project == null) return;
            _selectedProjectForDownload = project;
            RefreshInstalledMods();   // 每次点进版本页都重新扫描已装模组，避免重复识别
            // 标题用中文译名（词库命中即时返回，否则沿用英文名）
            string displayName = ModTranslationService.TranslateInstant(project.Title);
            PopupTitle = $"选择 {displayName} 的下载版本";

            IsVersionSelectVisible = true;
            IsLoadingVersions = true;
            GroupedVersions.Clear();
            CompatibleGroups.Clear();
            OtherGroups.Clear();
            var installedVersions = GetInstalledMcVersions();

            try
            {
                var allVersions = await ModrinthService.GetVersionsAsync(project.ProjectId, null, null);

                _versionPageAllVersions = allVersions;
                _versionPageFilter = ""; // 每次进版本页重置筛选
                if (allVersions.Count == 0)
                {
                    StatusText = "该资源没有可用的下载版本。";
                }
                else
                {
                    RebuildVersionGroups();
                }
            }
            catch (Exception)
            {
                StatusText = "获取版本列表失败，请重试。";
            }

            IsLoadingVersions = false;
        }

        /// <summary>按 _versionPageFilter 重建版本选择弹窗的兼容/其他版本组</summary>
        private void RebuildVersionGroups()
        {
            CompatibleGroups.Clear();
            OtherGroups.Clear();
            var allVersions = _versionPageAllVersions;
            var installedVersions = GetInstalledMcVersions();
            if (allVersions == null || allVersions.Count == 0) return;

            // 【多版本展开】一个模组版本支持多个MC版本时，展开进每一个版本组
            var versionByGame = new Dictionary<string, List<ModrinthVersion>>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in allVersions.Where(v => v.GameVersions != null && v.GameVersions.Count > 0))
            {
                foreach (string gv in v.GameVersions.Distinct())
                {
                    // 版本筛选：按主版本匹配(26.3 匹配 26.3.x；1.21 匹配 1.21.x)
                    if (!string.IsNullOrEmpty(_versionPageFilter) && !VersionMatches(gv, _versionPageFilter)) continue;
                    if (!versionByGame.TryGetValue(gv, out var bucket))
                        versionByGame[gv] = bucket = new List<ModrinthVersion>();
                    bucket.Add(v);
                }
            }

            var sortedKeys = versionByGame.Keys.OrderByDescending(k => ParseVersion(k)).ToList();
            foreach (string gv in sortedKeys)
            {
                var bucket = versionByGame[gv];
                var versionGroup = new VersionGroup
                {
                    GameVersion = gv,
                    IsExpanded = (gv == _currentMcVersion) || (!string.IsNullOrEmpty(_versionPageFilter))
                };
                foreach (var v in bucket.OrderByDescending(v => v.VersionNumber))
                    versionGroup.Versions.Add(v);

                bool compatible = bucket.Any(v =>
                    installedVersions.Any(inst =>
                        ModCompatibilityService.IsVersionCompatible(
                            v.GameVersions, v.Loaders, inst.McVersion, inst.Loader)));
                (compatible ? CompatibleGroups : OtherGroups).Add(versionGroup);
            }
            StatusText = $"显示 {sortedKeys.Count} 个MC版本组：兼容 {CompatibleGroups.Count} / 其他 {OtherGroups.Count}。";
        }

        /// <summary>版本匹配：精确或主版本前缀(1.21 匹配 1.21.4)</summary>
        private static bool VersionMatches(string gameVersion, string filter)
        {
            if (string.IsNullOrEmpty(filter)) return true;
            if (string.Equals(gameVersion, filter, StringComparison.OrdinalIgnoreCase)) return true;
            return gameVersion.StartsWith(filter + ".", StringComparison.OrdinalIgnoreCase);
        }

        // 类型规范化：Modrinth的project_type可能是"shader"/"resourcepack"/"datapack"/"mod"/"modpack"
        private static string NormalizeType(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Trim().ToLowerInvariant();
            if (s.Contains("shader")) return "shader";
            if (s.Contains("datapack") || s == "data_pack") return "datapack";
            if (s.Contains("resourcepack") || s == "resource_pack") return "resourcepack";
            if (s.Contains("modpack")) return "modpack";
            if (s.Contains("mod")) return "mod";
            return s;
        }

        private Version ParseVersion(string version)
        {
            try
            {
                var match = Regex.Match(version, @"(\d+)(\.\d+)*");
                if (match.Success) return Version.Parse(match.Value);
            }
            catch { }
            return new Version(0, 0);
        }

        // 分析单个依赖（供并行调用）；返回 null 表示该依赖无需/无法下载
        // 【2026-12-15修复#15】依赖分析失败原因（网络/API错误），用于向用户提示"有依赖未识别"，
        // 避免必需依赖被静默丢弃导致只装主mod崩溃。
        private readonly System.Collections.Generic.List<string> _dependencyErrors = new System.Collections.Generic.List<string>();

        private async Task<DependencyDisplayItem> AnalyzeDependencyAsync(ModrinthDependency dep)
        {
            try
            {
                string depProjectId = dep.ProjectId;
                if (string.IsNullOrEmpty(depProjectId) && !string.IsNullOrEmpty(dep.VersionId))
                {
                    depProjectId = await ModrinthService.GetProjectIdByVersionIdAsync(dep.VersionId);
                    dep.ProjectId = depProjectId;
                }
                if (string.IsNullOrEmpty(depProjectId)) return null;

                var projInfo = await ModrinthService.GetProjectInfoAsync(depProjectId);
                if (projInfo == null) return null;
                if (projInfo.ProjectId == _selectedProjectForDownload.ProjectId) return null;

                var depVersions = await ModrinthService.GetVersionsAsync(depProjectId, null, null);
                var installed = GetInstalledMcVersions();
                // 优先 release 稳定版，避免自动装到beta造成 mod 间不兼容
                var stableDeps = depVersions.Where(v => IsStableVersion(v)).ToList();
                var pool = stableDeps.Count > 0 ? stableDeps : depVersions;
                var bestVersion = pool.FirstOrDefault(v =>
                        installed.Any(inst =>
                            ModCompatibilityService.IsVersionCompatible(
                                v.GameVersions, v.Loaders, inst.McVersion, inst.Loader)))
                    ?? pool.FirstOrDefault(v =>
                        ModCompatibilityService.IsVersionCompatible(
                            v.GameVersions, v.Loaders, _currentMcVersion, _currentLoader))
                    ?? pool.FirstOrDefault();
                if (bestVersion == null) return null;

                projInfo.DisplayName = ModTranslationService.TranslateInstant(projInfo.Title);
                _ = LoadIconAsync(projInfo);
                return new DependencyDisplayItem
                {
                    ProjectInfo = projInfo,
                    VersionInfo = bestVersion,
                    IsSelected = true,
                    IsMainMod = false,
                    TargetPath = GetTargetDir(projInfo, bestVersion)
                };
            }
            catch (Exception depEx)
            {
                // 【2026-12-15修复#15】记录失败原因，不再静默吞掉必需依赖的解析错误
                string label = !string.IsNullOrEmpty(dep.ProjectId) ? dep.ProjectId : dep.VersionId;
                lock (_dependencyErrors)
                    _dependencyErrors.Add($"{label}: {depEx.Message}");
                DbgLog($"  [依赖分析失败] {label}: {depEx.Message}");
                return null;
            }
        }

        private async Task PrepareDownloadAsync(ModrinthVersion version)
        {
            DbgLog("=== PrepareDownloadAsync 开始 ===");
            if (version == null || _selectedProjectForDownload == null) { DbgLog("  参数为空,返回"); return; }
            DownloadConfirmationList.Clear();
            StatusText = "正在分析下载内容...";

            // 【捕捉用户点击的版本项】从它声明的 game_versions/loaders 解析出本次下载目标，
            // 主模组和所有依赖都按这个版本+加载器找已装目录。
            _downloadTargetMc = version.GameVersions?.FirstOrDefault() ?? "";
            _downloadTargetLoader = version.Loaders?.FirstOrDefault() ?? "";
            DbgLog($"  用户选中版本目标: MC={_downloadTargetMc} loader={_downloadTargetLoader} ver={version.VersionNumber}");

            // 【兼容性硬校验】2026-12-04：点击的版本若不支持当前实例MC版本，明确警告并阻止，
            // 避免把26.1.2的模组误装进26.1实例导致Fabric启动崩溃。
            // 注意：game_versions 里只要精确包含当前实例版本才算兼容（26.1.2 ≠ 26.1）。
            if (!string.IsNullOrEmpty(_currentMcVersion) && version.GameVersions != null && version.GameVersions.Count > 0)
            {
                bool supportsCurrent = version.GameVersions.Any(gv =>
                    string.Equals(gv, _currentMcVersion, StringComparison.OrdinalIgnoreCase));
                if (!supportsCurrent)
                {
                    string versions = string.Join(", ", version.GameVersions.Take(8));
                    StatusText = $"⚠ 该版本 ({version.VersionNumber}) 不支持当前实例 MC {_currentMcVersion}（它支持: {versions}）。请切换实例或选择兼容版本，强行安装会导致启动崩溃。";
                    DbgLog($"  [阻止] 版本不支持当前实例: {version.VersionNumber} 支持[{versions}] 当前={_currentMcVersion}");
                    return; // 不加入下载列表，阻止误装
                }
            }

            // 已安装则默认不勾选（隐藏勾选框、标记已下载）
            bool mainInstalled = _installedModNames.Contains(NormalizeModName(_selectedProjectForDownload.Title));
            DownloadConfirmationList.Add(new DependencyDisplayItem
            {
                ProjectInfo = _selectedProjectForDownload,
                VersionInfo = version,
                IsSelected = !mainInstalled,
                IsInstalled = mainInstalled,
                IsMainMod = true,
                TargetPath = GetTargetDir(_selectedProjectForDownload, version)
            });

            if (_selectedProjectForDownload.ProjectType != "modpack")
            {
                if (version.Dependencies != null && version.Dependencies.Count > 0)
                {
                    // 去重 + 并行分析：所有依赖同时发请求（配合本地缓存），
                    // 避免串行 await 导致多个依赖累积等待数秒、表现为"卡住"。
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        _selectedProjectForDownload.ProjectId
                    };
                    var requiredDeps = version.Dependencies
                        .Where(d => d.DependencyType == "required")
                        .Where(d => !string.IsNullOrEmpty(d.ProjectId) || !string.IsNullOrEmpty(d.VersionId))
                        .Where(d => seen.Add(!string.IsNullOrEmpty(d.ProjectId) ? d.ProjectId : d.VersionId))
                        .ToList();

                    lock (_dependencyErrors) _dependencyErrors.Clear();
                    var depTasks = requiredDeps.Select(dep => AnalyzeDependencyAsync(dep)).ToList();
                    DbgLog($"  依赖数 {depTasks.Count}, 开始并发分析...");
                    var depResults = await Task.WhenAll(depTasks);
                    DbgLog($"  依赖分析完成");
                    // 【2026-12-15修复#15】有依赖解析失败要明确提示，避免只装主mod缺依赖崩溃
                    lock (_dependencyErrors)
                    {
                        if (_dependencyErrors.Count > 0)
                        {
                            string detail = string.Join("；", _dependencyErrors.Take(3));
                            StatusText = $"⚠ 有 {_dependencyErrors.Count} 个必需依赖未能识别（{detail}）。强行安装主模组可能因缺依赖崩溃，请检查网络后重试。";
                            DbgLog($"  [警告] 依赖分析失败 {_dependencyErrors.Count} 个");
                        }
                    }

                    // 二次去重：按 ProjectId（显示名可能相同但 id 不同 → 重复识别），并标记已安装
                    var addedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        _selectedProjectForDownload.ProjectId
                    };
                    foreach (var depItem in depResults)
                    {
                        if (depItem == null) continue;
                        string pid = depItem.ProjectInfo?.ProjectId;
                        if (!string.IsNullOrEmpty(pid) && !addedIds.Add(pid)) continue;  // 同一 mod 只出现一次
                        depItem.IsInstalled = _installedModNames.Contains(
                            NormalizeModName(depItem.ProjectInfo?.Title ?? depItem.ProjectInfo?.DisplayName ?? ""));
                        if (depItem.IsInstalled) depItem.IsSelected = false;
                        DownloadConfirmationList.Add(depItem);
                    }
                }
            }

            DbgLog($"=== PrepareDownloadAsync 结束, 项数 {DownloadConfirmationList.Count} ===");
            IsDependencyPopupVisible = true;
            StatusText = $"请确认下载内容（共 {DownloadConfirmationList.Count} 个文件）。";
        }

        private async Task ExecuteDownloadAsync()
        {
            DbgLog("=== ExecuteDownloadAsync 开始 ===");
            IsDependencyPopupVisible = false;
            IsVersionSelectVisible = false;

            var itemsToDownload = DownloadConfirmationList.Where(d => d.IsSelected).ToList();
            if (itemsToDownload.Count == 0) return;

            // 自动识别版本：按每个下载项的MC版本落到对应游戏目录，不弹文件夹选择框。
            int totalCount = itemsToDownload.Count;
            int successCount = 0;

            if (totalCount == 0) return;

            // 统一总进度：解析阶段 + 所有文件的下载阶段融合成一个单调递增的百分比。
            // 解析准备占前 10%，其余 90% 按文件数均摊（含每个文件内部下载进度）。
            const double prepareShare = 10.0;
            const double downloadShare = 90.0;
            double overallP = 0;
            if (Application.Current.MainWindow is MainWindow mainWin)
            {
                mainWin.ShowToast("下载任务", $"正在解析 {totalCount} 个文件...", isDownload: true);
                mainWin.UpdateToast(0, "正在解析下载内容...");
            }

            // 【没匹配到已装版本时】弹一次现代文件夹选择器，让用户自己选保存位置
            string fallbackBaseDir = null;
            if (itemsToDownload.Any(d => string.IsNullOrEmpty(GetTargetDir(d.ProjectInfo, d.VersionInfo))))
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    fallbackBaseDir = CraftGate.Helpers.ModernFolderDialog.ShowDialog(
                        "未找到匹配的游戏版本，请选择保存文件夹",
                        PathManager.GameDir);
                });
                if (string.IsNullOrEmpty(fallbackBaseDir))
                {
                    DbgLog("已取消下载（未选择保存文件夹）");
                    StatusText = "已取消下载";
                    return;
                }
                DbgLog("用户选择保存文件夹: " + fallbackBaseDir);
            }

            int fileIndex = 0;
            foreach (var item in itemsToDownload)
            {
                var project = item.ProjectInfo;
                var mainVersion = item.VersionInfo;
                DbgLog($"处理项: {project?.Title} type={project?.ProjectType} ver={mainVersion?.VersionNumber}");

                // 统一落点计算（和确认弹窗显示的路径完全一致）；没匹配到则用用户选的文件夹+类型子目录
                string targetDir = GetTargetDir(project, mainVersion);
                if (string.IsNullOrEmpty(targetDir))
                {
                    string sub = "mods";
                    if (project.ProjectType == "shader") sub = "shaderpacks";
                    else if (project.ProjectType == "datapack") sub = "datapacks";
                    else if (project.ProjectType == "resourcepack") sub = "resourcepacks";
                    else if (project.ProjectType == "modpack") sub = "Modpacks";
                    targetDir = Path.Combine(fallbackBaseDir, sub);
                }
                Directory.CreateDirectory(targetDir);

                var mainFile = mainVersion.Files.FirstOrDefault(f => f.Primary) ?? mainVersion.Files.FirstOrDefault();
                if (mainFile == null) { DbgLog("  无文件,跳过"); continue; }

                _lastInstallDir = targetDir;
                DbgLog($"  开始下载 -> {targetDir}");
                StatusText = $"正在下载: {project.Title}...";

                // 解析完文件信息：先给该文件的基础进度
                overallP = prepareShare + fileIndex * downloadShare / Math.Max(1, totalCount);
                Application.Current.Dispatcher.Invoke(() =>
                {
                    if (Application.Current.MainWindow is MainWindow mw0)
                        mw0.UpdateToast((int)overallP, $"解析完成，准备下载 {project.Title}...");
                });

                // 详情弹窗分类：shader→光影类，mod→模组类，其他→其他配件
                string dlCategory = project.ProjectType == "shader" ? "光影类"
                                    : project.ProjectType == "mod" ? "模组类" : "其他配件";
                bool success = await ModrinthService.DownloadFileAsync(mainFile.Url, targetDir, mainFile.Filename, p =>
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        // 总进度 = 10%（解析） + 当前文件在总量中的占比 * 该文件内部进度
                        double pct = prepareShare + (fileIndex + p / 100.0) * downloadShare / Math.Max(1, totalCount);
                        pct = Math.Min(99, pct);
                        StatusText = $"下载 {project.Title} 中... 总进度 {pct:F0}%";
                        if (Application.Current.MainWindow is MainWindow mw)
                            mw.UpdateToast((int)pct, $"下载 {project.Title}... 总进度 {pct:F0}%");
                    });
                }, dlCategory);
                fileIndex++;
                overallP = prepareShare + fileIndex * downloadShare / Math.Max(1, totalCount);

                DbgLog($"  下载结果 success={success}");
                if (success) successCount++;

                if (success && project.ProjectType == "modpack")
                {
                    string mrpackPath = Path.Combine(targetDir, mainFile.Filename);
                    string newVersionName = project.Title.Replace(" ", "_") + "_" + mainVersion.VersionNumber;

                    if (Application.Current.MainWindow is MainWindow mwInstall)
                        mwInstall.ShowToast("整合包安装", $"正在解压并安装 {project.Title}...");

                    await ModpackInstaller.InstallModpackAsync(mrpackPath, newVersionName, (msg, p) =>
                    {
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            StatusText = msg;
                            // 整合包安装进度也并入总进度，不回退
                            double pct = overallP + p / 100.0 * (downloadShare / Math.Max(1, totalCount));
                            if (Application.Current.MainWindow is MainWindow mw)
                                mw.UpdateToast((int)Math.Min(99, pct), msg);
                        });
                    });
                }
            }

            DbgLog($"=== ExecuteDownloadAsync 结束 success={successCount}/{totalCount} ===");
            if (successCount == totalCount)
            {
                if (Application.Current.MainWindow is MainWindow mwDone)
                    mwDone.UpdateToast(100, "全部完成");
                StatusText = $"全部 {totalCount} 个文件处理完成！";
                if (Application.Current.MainWindow is MainWindow mw)
                {
                    string dirHint = string.IsNullOrEmpty(_lastInstallDir) ? "" : $"\n安装位置: {_lastInstallDir}";
                    mw.ShowToastSuccess($"全部操作已完成！{dirHint}");
                }
            }
            else
            {
                StatusText = $"处理结束，成功 {successCount} / {totalCount}。";
                if (Application.Current.MainWindow is MainWindow mw)
                    mw.ShowToastError($"部分文件操作失败！");
            }
        }
    }
}