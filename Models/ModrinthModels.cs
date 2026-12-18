using CraftGate.ViewModels;
using Newtonsoft.Json;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Media;

namespace CraftGate.Models
{
    public class ModrinthSearchResponse
    {
        [JsonProperty("hits")] public List<ModrinthProject> Hits { get; set; }
    }

    public class ModrinthProject : ViewModelBase
    {
        [JsonProperty("project_id")] public string ProjectId { get; set; }
        [JsonProperty("title")] public string Title { get; set; }

        // 显示名：优先中文译名（词库命中即时返回，未命中由 ViewModel 异步补漏），否则英文原名
        private string _displayName;
        [JsonIgnore]
        public string DisplayName
        {
            get => string.IsNullOrEmpty(_displayName) ? (Title ?? "") : _displayName;
            set => Set(ref _displayName, value);
        }

        private string _description;
        [JsonProperty("description")]
        public string Description
        {
            get => _description;
            set => Set(ref _description, value);
        }

        [JsonProperty("icon_url")] public string IconUrl { get; set; }
        [JsonProperty("downloads")] public long Downloads { get; set; }
        [JsonProperty("follows")] public long Follows { get; set; } // 点赞/关注数
        [JsonProperty("author")] public string Author { get; set; }
        [JsonProperty("project_type")] public string ProjectType { get; set; }

        // 搜索结果兼容性信息：search hit 字段是 versions/categories，版本详情 API 才用 game_versions/loaders
        [JsonProperty("versions")] public List<string> GameVersions { get; set; }
        [JsonProperty("categories")] public List<string> Loaders { get; set; }

        // ===== 卡片信息栏展示用（平铺在作者栏下方，前面配图标） =====
        // search 的 categories 混了加载器和分类（如 fabric, library），只筛出加载器名
        private static readonly string[] KnownLoaders = { "fabric", "forge", "neoforge", "quilt", "bukkit", "sponge", "velocity", "bungeecord", "paper", "purpur" };
        [JsonIgnore]
        public string LoadersText
        {
            get
            {
                if (Loaders == null || Loaders.Count == 0) return "";
                // 若全是已知加载器（版本详情的 loaders 字段），直接用；否则从 categories 里筛
                var ls = Loaders.Where(c => KnownLoaders.Contains(c, System.StringComparer.OrdinalIgnoreCase)).ToList();
                return ls.Count == 0 ? "" : string.Join(", ", ls);
            }
        }
        [JsonIgnore]
        public string VersionRangeText
        {
            get
            {
                if (GameVersions == null || GameVersions.Count == 0) return "";
                // 只取正式版号（x.y / x.y.z / 26.x），去掉 snapshot/pre/rc 等，避免范围显示成乱码
                var stable = GameVersions.Where(v => !v.Contains("-") && !v.Contains("w")).ToList();
                if (stable.Count == 0) stable = GameVersions;
                var ordered = stable.OrderBy(v => v, System.StringComparer.OrdinalIgnoreCase).ToList();
                return ordered.Count == 1 ? ordered[0] : $"{ordered[0]} - {ordered[ordered.Count - 1]}";
            }
        }
        [JsonIgnore]
        public string DownloadsText => FormatCount(Downloads);
        [JsonIgnore]
        public string FollowsText => FormatCount(Follows);
        private static string FormatCount(long n)
            => n >= 1000000 ? $"{n / 1000000.0:F1}M" : n >= 1000 ? $"{n / 1000.0:F1}K" : n.ToString();

        // 是否兼容当前环境（由 VM 在加载后计算填充，用于排序与标注）
        [JsonIgnore] public bool IsCompatible { get; set; }

        private ImageSource _iconImage;
        [JsonIgnore]
        public ImageSource IconImage
        {
            get => _iconImage;
            set => Set(ref _iconImage, value);
        }

        [JsonIgnore] public string OriginalDescription { get; set; }
        [JsonIgnore] public bool IsTranslated { get; set; }
    }

    public class ModrinthVersion
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("project_id")] public string ProjectId { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("version_number")] public string VersionNumber { get; set; }
        // release / beta / alpha —— 自动选版时只用 release，避免装到不兼容的beta版
        [JsonProperty("version_type")] public string VersionType { get; set; }
        [JsonProperty("game_versions")] public List<string> GameVersions { get; set; }
        [JsonProperty("loaders")] public List<string> Loaders { get; set; }
        [JsonProperty("files")] public List<ModrinthFile> Files { get; set; }
        [JsonProperty("dependencies")] public List<ModrinthDependency> Dependencies { get; set; }
    }

    public class ModrinthFile
    {
        [JsonProperty("url")] public string Url { get; set; }
        [JsonProperty("filename")] public string Filename { get; set; }
        [JsonProperty("primary")] public bool Primary { get; set; }
    }

    public class ModrinthDependency
    {
        [JsonProperty("version_id")] public string VersionId { get; set; }
        [JsonProperty("project_id")] public string ProjectId { get; set; }
        [JsonProperty("dependency_type")] public string DependencyType { get; set; }
    }

    public class DependencyDisplayItem : ViewModelBase
    {
        public ModrinthProject ProjectInfo { get; set; }
        public ModrinthVersion VersionInfo { get; set; }
        public bool IsMainMod { get; set; } = false;
        private string _targetPath;
        public string TargetPath // 下载将保存到的完整目录（确认弹窗显示，方便验收）
        {
            get => _targetPath;
            set => Set(ref _targetPath, value);
        }

        private bool _isSelected = true;
        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value);
        }

        // 已安装到当前账户：隐藏勾选框、显示"已下载"标记、默认不选中
        private bool _isInstalled;
        public bool IsInstalled
        {
            get => _isInstalled;
            set => Set(ref _isInstalled, value);
        }
    }

    // 👇 新增：按游戏版本分组的模型
    public class VersionGroup : ViewModelBase
    {
        public string GameVersion { get; set; }

        private bool _isExpanded;
        public bool IsExpanded
        {
            get => _isExpanded;
            set => Set(ref _isExpanded, value);
        }

        public ObservableCollection<ModrinthVersion> Versions { get; } = new ObservableCollection<ModrinthVersion>();
    }
}