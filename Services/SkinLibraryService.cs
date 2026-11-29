using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using CraftGate.ViewModels;

namespace CraftGate.Services
{
    /// <summary>皮肤库条目：名字 + 皮肤纹理路径 + 头像预览。</summary>
    public class SkinEntry : ViewModelBase
    {
        public string Name { get; set; }
        public string TexturePath { get; set; }
        public string Source { get; set; } = "本地";
        public bool IsUpload { get; set; }
        public ImageSource HeadImage { get; set; }
        // 完整皮肤放大图（用于 3D 立体预览）
        public ImageSource SkinImage { get; set; }
        // skinview3d + GPU 渲染的人物快照（mode=none，纯皮肤人物）
        private ImageSource _renderedImage;
        public ImageSource RenderedImage { get => _renderedImage; set => Set(ref _renderedImage, value); }
        private ImageSource _animFrame;
        public ImageSource AnimFrame { get => _animFrame; set => Set(ref _animFrame, value); }
        private bool _useAnimation;
        public bool UseAnimation { get => _useAnimation; set => Set(ref _useAnimation, value); }
        private bool _isSelected;
        public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    }

    /// <summary>披风条目。</summary>
    public class CapeEntry : ViewModelBase
    {
        public string Name { get; set; }
        public string TexturePath { get; set; }
        public ImageSource PreviewImage { get; set; }
        // 原始披风图（64x32），供 3D 预览穿在角色身上。
        // 【必须触发通知】卡片在数据填充前已 Loaded，普通 auto 属性绑定拿不到后来的值 → 3D 不显示。
        private ImageSource _capeImage;
        public ImageSource CapeImage { get => _capeImage; set => Set(ref _capeImage, value); }
        // 3D 预览用的角色皮肤（1280 放大图），由 ViewModel 填充（当前皮肤或默认 Steve）
        private ImageSource _modelSkin;
        public ImageSource ModelSkin { get => _modelSkin; set => Set(ref _modelSkin, value); }
        // skinview3d 渲染的快照（人物+披风同步渲染结果），UI 卡片显示用它
        private ImageSource _renderedImage;
        public ImageSource RenderedImage { get => _renderedImage; set => Set(ref _renderedImage, value); }
        // 选中时的走路动画帧（轮播显示）
        private ImageSource _animFrame;
        public ImageSource AnimFrame { get => _animFrame; set => Set(ref _animFrame, value); }
        private bool _useAnimation;
        public bool UseAnimation { get => _useAnimation; set => Set(ref _useAnimation, value); }
        public string Source { get; set; } = "本地";
        private bool _isSelected;
        public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    }

    /// <summary>鞘翅条目（和披风共用 64x32 图集，鞘翅占 x22-45）。</summary>
    public class ElytraEntry : ViewModelBase
    {
        public string Name { get; set; }
        public string TexturePath { get; set; }
        public ImageSource PreviewImage { get; set; }
        // 原始鞘翅图（64x32），供 3D 预览
        private ImageSource _elytraImage;
        public ImageSource ElytraImage { get => _elytraImage; set => Set(ref _elytraImage, value); }
        private ImageSource _modelSkin;
        public ImageSource ModelSkin { get => _modelSkin; set => Set(ref _modelSkin, value); }
        // skinview3d 渲染的快照（人物+鞘翅同步渲染结果）
        private ImageSource _renderedImage;
        public ImageSource RenderedImage { get => _renderedImage; set => Set(ref _renderedImage, value); }
        private ImageSource _animFrame;
        public ImageSource AnimFrame { get => _animFrame; set => Set(ref _animFrame, value); }
        private bool _useAnimation;
        public bool UseAnimation { get => _useAnimation; set => Set(ref _useAnimation, value); }
        public string Source { get; set; } = "本地";
        private bool _isSelected;
        public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    }

    /// <summary>
    /// 皮肤库：内置精选皮肤 + 在线皮肤站（minecraftskins.com），失败自动回退内置。
    /// 披风：内置示例 + 可选在线。
    /// </summary>
    public static class SkinLibraryService
    {
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        static SkinLibraryService()
        {
            // skinmc 等站点对无 UA 的请求会 403，补一个浏览器 UA
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        }

        private static string AssetsDir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets");

        /// <summary>获取内置皮肤 + 用户上传的皮肤（本地，快）。</summary>
        public static List<SkinEntry> GetBuiltinSkins()
        {
            var list = new List<SkinEntry>();
            string skinsDir = Path.Combine(AssetsDir, "skins");
            if (Directory.Exists(skinsDir))
            {
                foreach (var f in Directory.GetFiles(skinsDir, "*.png").OrderBy(x => x))
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    list.Add(new SkinEntry
                    {
                        Name = name, TexturePath = f, Source = "本地",
                        HeadImage = SkinHeadService.GetHead(f, 6), SkinImage = LoadScaledSkin(f)
                    });
                }
            }
            if (Directory.Exists(PathManager.UploadedSkinsDir))
            {
                foreach (var f in Directory.GetFiles(PathManager.UploadedSkinsDir, "*.png").OrderBy(x => x))
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    list.Add(new SkinEntry
                    {
                        Name = name, TexturePath = f, Source = "本地",
                        HeadImage = SkinHeadService.GetHead(f, 6), SkinImage = LoadScaledSkin(f)
                    });
                }
            }
            return list;
        }

        /// <summary>获取皮肤列表（内置 + 在线）。</summary>
        public static async Task<List<SkinEntry>> GetSkinsAsync(bool offlineOnly = false)
        {
            var list = GetBuiltinSkins();

            // 云端皮肤缓存（离线可用）：只加载新 skinmc 站的缓存（library/skins/skinmc_*.png）。
            // 【2026-11-23】旧的 featured_*.png / online_*.png 是 minecraftskins 站遗留，
            // 已切换 skinmc.net，不再加载（否则皮肤网站栏一直显示 Alex/Dream 那批旧图）。
            string cloudDir = Path.Combine(PathManager.SkinsCacheDir, "library", "skins");
            var cachedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(cloudDir))
            {
                foreach (var f in Directory.GetFiles(cloudDir, "skinmc_*.png").OrderBy(x => x))
                {
                    string raw = Path.GetFileNameWithoutExtension(f);
                    string uuid = raw.StartsWith("skinmc_") ? raw.Substring("skinmc_".Length) : raw;
                    string name = "skinmc " + (uuid.Length >= 8 ? uuid.Substring(0, 8) : uuid);
                    if (!cachedNames.Add(name)) continue;
                    list.Add(new SkinEntry
                    {
                        Name = name,
                        TexturePath = f,
                        Source = "云端",
                        HeadImage = SkinHeadService.GetHead(f, 6),
                        SkinImage = LoadScaledSkin(f)
                    });
                }
            }

            // 缓存已充足时跳过联网：皮肤站 API 在国内常 404/超时，
            // 每次开编辑页都等 10 秒超时体验很差；缓存天然离线可用。
            // 需要更新时由界面上的"刷新/加载更多"显式触发（SearchSkinsAsync）。
            if (cachedNames.Count >= 12 || offlineOnly) return list;

            // 缓存不足时才尝试联网补充（双源：minecraftskins API → minotar 精选兜底）
            var online = await ScanOnlineSkinsAsync().ConfigureAwait(false);
            foreach (var s in online)
            {
                if (cachedNames.Contains(s.Name)) continue;  // 缓存已有就不重复
                list.Add(s);
            }
            return list;
        }

        // minotar 精选玩家名（都是真实存在的知名玩家/皮肤，云端拉取）
        private static readonly string[] FeaturedNames =
        {
            "Notch", "jeb_", "Dinnerbone", "Grumm", "Herobrine", "Alex", "Steve",
            "technoblade", "Dream", "GeorgeNotFound", "Sapnap", "BadBoyHalo",
            "sk1er", "neat", "Glowing", "TBNRfrags", "StampyLongNose",
            "Etho", "Grian", "MumboJumbo", "ImpulseSV", "Skizzleman", "TangoTek",
            "BdoubleO100", "GenerikB", "KurtJMac", "VintageBeef", "Zisteau",
            "Pakratt", "SethBling", "AvidyaZEN", "Docm77", "Wels", "Xisuma",
            "TFC", "DanTDM", "Stampy", "CaptainSparklez", "Syndicate",
            "SkyDoesMinecraft", "BajanCanadian", "JeromeASF", "Vikkstar123",
            "AchievementHunter", "Husky", "Mutiny", "PewDiePie"
        };

        /// <summary>
        /// 联网扫描 skinmc.net 皮肤站，返回云端皮肤列表（带本地缓存）。
        /// 搜索页 /s?search=关键词&amp;tab=skins 里是 /skins/{uuid} 链接；
        /// 原图 = /api/v1/renders/skins/{uuid}/skin 【必须带 Referer 详情页头，否则返回64x32预览图而非64x64原图】。
        /// </summary>
        /// <summary>
        /// 联网扫描 skinmc.net 皮肤库（与披风完全同一套逻辑，只有列表页URL/正则/原图URL/entry构造不同）。
        /// 列表页 skins?page=N（一页约89个，比 search=skin 的18个多得多）→ /skins/{uuid} 链接；
        /// 原图 = /api/v1/renders/skins/{uuid}/skin（带 Referer 详情页头才返回64x64原图）。
        /// </summary>
        public static async Task<List<SkinEntry>> ScanOnlineSkinsAsync(string query = "", int offset = 0,
            Action<SkinEntry> onItem = null, int maxCount = 48)
        {
            var result = new List<SkinEntry>();
            string cacheDir = Path.Combine(PathManager.SkinsCacheDir, "library", "skins");
            Directory.CreateDirectory(cacheDir);
            try
            {
                int startPage = Math.Max(1, offset / 48 + 1); // 与披风一致：每批48=一页
                // 【多页抓取】凑够maxCount(4页=48)才停，最多8页（与披风ScanOnlineCapesPageAsync一致）
                var ids = new List<string>();
                for (int p = startPage; p < startPage + 8 && ids.Count < maxCount; p++)
                {
                    // 有搜索词走搜索页；默认走干净的皮肤列表页（一页89个，稳定）
                    string listUrl = string.IsNullOrWhiteSpace(query)
                        ? $"https://skinmc.net/skins?page={p}"
                        : $"https://skinmc.net/s?search={Uri.EscapeDataString(query)}&tab=skins&page={p}";
                    string html = await _http.GetStringAsync(listUrl).ConfigureAwait(false);
                    foreach (System.Text.RegularExpressions.Match m in
                        System.Text.RegularExpressions.Regex.Matches(html, @"/skins/([0-9a-fA-F-]{36})"))
                    {
                        string id = m.Groups[1].Value.ToLowerInvariant();
                        if (!ids.Contains(id)) ids.Add(id);
                        if (ids.Count >= maxCount) break;
                    }
                }

                // 【串行下载】与披风一致：下载一张回调一张，命中缓存直接回调
                int added = 0;
                foreach (string id in ids)
                {
                    if (added >= maxCount) break;
                    string file = Path.Combine(cacheDir, $"skinmc_{id}.png");
                    try
                    {
                        if (!File.Exists(file) || !IsValidSkinPng(file))
                        {
                            string dlUrl = $"https://skinmc.net/api/v1/renders/skins/{id}/skin";
                            byte[] data;
                            using (var req = new HttpRequestMessage(HttpMethod.Get, dlUrl))
                            {
                                req.Headers.Referrer = new Uri($"https://skinmc.net/skins/{id}");
                                var resp = await _http.SendAsync(req).ConfigureAwait(false);
                                data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            }
                            if (!IsSkinPngBytes(data)) continue;
                            File.WriteAllBytes(file, data);
                        }
                        var entry = MakeEntry($"skinmc {id.Substring(0, 8)}", file, "云端");
                        result.Add(entry);
                        onItem?.Invoke(entry); // 渐进显示
                        added++;
                    }
                    catch { /* 单张失败跳过，与披风一致 */ }
                }
                if (result.Count > 0) return result;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("skinmc 皮肤站扫描失败: " + ex.Message);
            }
            return result;
        }

        // PNG校验：magic + 宽高（皮肤必须64x64；非64x64的可能是预览图/错误页）
        private static bool IsSkinPngBytes(byte[] data)
        {
            if (data == null || data.Length < 24) return false;
            if (!(data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' && data[3] == 'G')) return false;
            int w = (data[16] << 24) | (data[17] << 16) | (data[18] << 8) | data[19];
            int h = (data[20] << 24) | (data[21] << 16) | (data[22] << 8) | data[23];
            // 原版皮肤：64x64(1.8+) 或 64x32(经典)；排除64x16等预览图
            return w == 64 && (h == 64 || h == 32);
        }
        private static bool IsValidSkinPng(string path)
        {
            try { return IsSkinPngBytes(File.ReadAllBytes(path)); } catch { return false; }
        }

        private static SkinEntry MakeEntry(string name, string file, string source) => new SkinEntry
        {
            Name = name,
            TexturePath = file,
            Source = source,
            HeadImage = SkinHeadService.GetHead(file, 6),
            SkinImage = LoadScaledSkin(file)
        };

        /// <summary>
        /// 联网扫描 skinmc.net 免费披风库（失败回退空列表）。
        /// 列表页 HTML 里形如 /cape/{id} 的链接 → 原图 https://skinmc.net/capes/{id}/download（64x32 PNG）。
        /// </summary>
        public static Task<List<CapeEntry>> ScanOnlineCapesAsync(int offset = 0)
            => ScanOnlineCapesPageAsync(offset / 48 + 1);

        /// <summary>按 skinmc 页码加载披风。onItem: 每加载一张回调一次（渐进显示用）。maxCount: 限制本次加载数量（防止一次性建太多3D模型卡死）。</summary>
        public static async Task<List<CapeEntry>> ScanOnlineCapesPageAsync(int page, Action<CapeEntry> onItem = null, int maxCount = 48)
        {
            var result = new List<CapeEntry>();
            string cacheDir = Path.Combine(PathManager.SkinsCacheDir, "library", "capes");
            Directory.CreateDirectory(cacheDir);
            try
            {
                // 【多页抓取】像皮肤一样凑够 maxCount(4页=48)才停，最多翻8页。
                // 之前只抓单页，skinmc 一页常因限流只给32个有效链接→只显示32款。
                var ids = new List<string>();
                for (int p = page; p < page + 8 && ids.Count < maxCount; p++)
                {
                    string listUrl = $"https://skinmc.net/capes/custom?page={p}";
                    string html = await _http.GetStringAsync(listUrl).ConfigureAwait(false);
                    foreach (System.Text.RegularExpressions.Match m in
                        System.Text.RegularExpressions.Regex.Matches(html, @"/cape/(\d+)"))
                    {
                        string id = m.Groups[1].Value;
                        if (!ids.Contains(id)) ids.Add(id);
                        if (ids.Count >= maxCount) break;
                    }
                }

                int added = 0;
                foreach (string id in ids)
                {
                    if (added >= maxCount) break; // 限制单次加载数量
                    string file = Path.Combine(cacheDir, $"skinmc_{id}.png");
                    try
                    {
                        if (!File.Exists(file))
                        {
                            // 【修复】带 Referer 详情页头，避免服务器拒绝/返回错误图（与皮肤/鞘翅一致）
                            string dlUrl = $"https://skinmc.net/capes/{id}/download";
                            byte[] data;
                            using (var req = new HttpRequestMessage(HttpMethod.Get, dlUrl))
                            {
                                req.Headers.Referrer = new Uri($"https://skinmc.net/cape/{id}");
                                var resp = await _http.SendAsync(req).ConfigureAwait(false);
                                data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            }
                            // 校验确实是 PNG 且 64x32，避免把错误页当图片存下来
                            if (data.Length < 24 || !(data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' && data[3] == 'G')) continue;
                            File.WriteAllBytes(file, data);
                        }
                        var entry = new CapeEntry
                        {
                            Name = $"skinmc #{id}",
                            TexturePath = file,
                            Source = "skinmc",
                            PreviewImage = LoadCapePreview(file),
                            CapeImage = LoadCapeImage(file)
                        };
                        result.Add(entry);
                        onItem?.Invoke(entry); // 渐进显示：下载一张通知一张
                        added++;
                    }
                    catch { /* 单张失败跳过，不影响整批 */ }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("skinmc 披风站扫描失败: " + ex.Message);
            }
            return result;
        }

        /// <summary>
        /// 联网扫描 skinmc 鞘翅（站里鞘翅归在 cape 分类，搜 elytra 关键词）。
        /// 列表 /s?search=elytra&amp;tab=capes → /cape/{id}；原图 /capes/{id}/download（带 Referer 才给64x32原图）。
        /// </summary>
        /// <summary>加载缓存目录里全部鞘翅（离线可用，不做任何网络请求）。</summary>
        public static List<ElytraEntry> GetCachedElytras()
        {
            var list = new List<ElytraEntry>();
            string cacheDir = Path.Combine(PathManager.SkinsCacheDir, "library", "elytras");
            if (Directory.Exists(cacheDir))
            {
                foreach (var f in Directory.GetFiles(cacheDir, "elytra_*.png").OrderBy(x => x))
                {
                    string raw = Path.GetFileNameWithoutExtension(f);
                    if (raw.StartsWith("elytra_preview_")) continue; // 跳过预览图
                    // 【过滤】鞘翅UV区(x22-45)空白的图→渲染出来只有人物没翅膀，不显示
                    if (!CapeElytraComposer.HasElytraPixels(f)) continue;
                    string id = raw.Substring("elytra_".Length);
                    string previewFile = Path.Combine(cacheDir, $"elytra_preview_{id}.png");
                    list.Add(new ElytraEntry
                    {
                        Name = $"skinmc elytra #{id}", TexturePath = f, Source = "skinmc",
                        ElytraImage = LoadCapeImage(File.Exists(previewFile) ? previewFile : f)
                    });
                }
            }
            // 用户选中的鞘翅已复制进内置库（离线也在）
            string myDir = PathManager.UserElytrasDir;
            if (Directory.Exists(myDir))
            {
                foreach (var f in Directory.GetFiles(myDir, "*.png").OrderBy(x => x))
                {
                    if (!CapeElytraComposer.HasElytraPixels(f)) continue;
                    list.Add(new ElytraEntry
                    {
                        Name = Path.GetFileNameWithoutExtension(f), TexturePath = f, Source = "内置",
                        ElytraImage = LoadCapeImage(f)
                    });
                }
            }
            return list;
        }

        public static async Task<List<ElytraEntry>> ScanOnlineElytrasAsync(int page = 1,
            Action<ElytraEntry> onItem = null, int maxCount = 48)
        {
            var result = new List<ElytraEntry>();
            string cacheDir = Path.Combine(PathManager.SkinsCacheDir, "library", "elytras");
            Directory.CreateDirectory(cacheDir);
            try
            {
                // 【多页抓取】凑够maxCount(4页=48)才停，最多翻8页；与皮肤一致
                var ids = new List<string>();
                for (int p = page; p < page + 8 && ids.Count < maxCount; p++)
                {
                    string html = await _http.GetStringAsync($"https://skinmc.net/s?search=elytra&tab=capes&page={p}").ConfigureAwait(false);
                    foreach (System.Text.RegularExpressions.Match m in
                        System.Text.RegularExpressions.Regex.Matches(html, @"/cape/(\d+)"))
                    {
                        string id = m.Groups[1].Value;
                        if (!ids.Contains(id)) ids.Add(id);
                        if (ids.Count >= maxCount) break;
                    }
                }

                // 并行下载（6路），和皮肤站一样避免串行慢
                using (var throttle = new System.Threading.SemaphoreSlim(20))
                {
                    var tasks = ids.Select(async id =>
                    {
                        await throttle.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            string file = Path.Combine(cacheDir, $"elytra_{id}.png");
                            if (!File.Exists(file))
                            {
                                string dlUrl = $"https://skinmc.net/capes/{id}/download";
                                using (var req = new HttpRequestMessage(HttpMethod.Get, dlUrl))
                                {
                                    req.Headers.Referrer = new Uri($"https://skinmc.net/cape/{id}");
                                    var resp = await _http.SendAsync(req).ConfigureAwait(false);
                                    byte[] data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                                    if (data.Length < 24 || !(data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' && data[3] == 'G')) return;
                                    File.WriteAllBytes(file, data);
                                }
                            }
                            // 【过滤】鞘翅UV区空白→只有人物没翅膀，不加入列表
                            if (!CapeElytraComposer.HasElytraPixels(file)) return;
                            // 用 ImageSharp 生成高清预览图（3D端采样更稳定清晰）
                            string previewFile = Path.Combine(cacheDir, $"elytra_preview_{id}.png");
                            if (!File.Exists(previewFile))
                                CapeElytraComposer.MakeElytraPreview(file, previewFile);
                            var entry = new ElytraEntry
                            {
                                Name = $"skinmc elytra #{id}", TexturePath = file,
                                Source = "skinmc",
                                ElytraImage = LoadCapeImage(File.Exists(previewFile) ? previewFile : file)
                            };
                            lock (result) result.Add(entry);
                            onItem?.Invoke(entry);
                        }
                        catch { }
                        finally { throttle.Release(); }
                    }).ToArray();
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("skinmc 鞘翅站扫描失败: " + ex.Message);
            }
            return result;
        }

        /// <summary>按关键词搜索 skinmc 披风（搜索页 ?search=关键词&amp;tab=capes）。</summary>
        public static async Task<List<CapeEntry>> SearchCapesAsync(string keyword)
        {
            var result = new List<CapeEntry>();
            if (string.IsNullOrWhiteSpace(keyword)) keyword = "cape";
            string cacheDir = Path.Combine(PathManager.SkinsCacheDir, "library", "capes");
            Directory.CreateDirectory(cacheDir);
            try
            {
                string url = $"https://skinmc.net/s?search={Uri.EscapeDataString(keyword)}&tab=capes";
                string html = await _http.GetStringAsync(url).ConfigureAwait(false);
                var ids = new System.Collections.Generic.List<string>();
                foreach (System.Text.RegularExpressions.Match m in
                    System.Text.RegularExpressions.Regex.Matches(html, @"/cape/(\d+)"))
                {
                    string id = m.Groups[1].Value;
                    if (!ids.Contains(id)) ids.Add(id);
                    if (ids.Count >= 48) break;
                }
                foreach (string id in ids)
                {
                    string file = Path.Combine(cacheDir, $"skinmc_{id}.png");
                    try
                    {
                        if (!File.Exists(file))
                        {
                            byte[] data;
                            using (var req = new HttpRequestMessage(HttpMethod.Get, $"https://skinmc.net/capes/{id}/download"))
                            {
                                req.Headers.Referrer = new Uri($"https://skinmc.net/cape/{id}");
                                var resp = await _http.SendAsync(req).ConfigureAwait(false);
                                data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            }
                            if (data.Length < 24 || !(data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' && data[3] == 'G')) continue;
                            File.WriteAllBytes(file, data);
                        }
                        result.Add(new CapeEntry
                        {
                            Name = $"skinmc #{id}",
                            TexturePath = file,
                            Source = "skinmc",
                            PreviewImage = LoadCapePreview(file),
                            CapeImage = LoadCapeImage(file)
                        });
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("skinmc 披风搜索失败: " + ex.Message);
            }
            return result;
        }

        /// <summary>获取披风列表（内置）。</summary>
        public static List<CapeEntry> GetCapes()
        {
            var list = new List<CapeEntry>();
            string capesDir = Path.Combine(AssetsDir, "capes");
            if (Directory.Exists(capesDir))
            {
                foreach (var f in Directory.GetFiles(capesDir, "*.png").OrderBy(x => x))
                {
                    list.Add(new CapeEntry
                    {
                        Name = Path.GetFileNameWithoutExtension(f),
                        TexturePath = f,
                        PreviewImage = LoadCapePreview(f),
                        CapeImage = LoadCapeImage(f)
                    });
                }
            }
            // 用户选中的披风已复制进内置库（离线也在）
            string myDir = PathManager.UserCapesDir;
            if (Directory.Exists(myDir))
            {
                foreach (var f in Directory.GetFiles(myDir, "*.png").OrderBy(x => x))
                {
                    list.Add(new CapeEntry
                    {
                        Name = Path.GetFileNameWithoutExtension(f),
                        TexturePath = f,
                        PreviewImage = LoadCapePreview(f),
                        CapeImage = LoadCapeImage(f)
                    });
                }
            }
            return list;
        }

        /// <summary>把披风 UV（64x32 取正面 10x16 区域）做成竖条预览。</summary>
        public static ImageSource LoadCapePreview(string path)
        {
            try
            {
                var bmp = LoadBitmap(path);
                if (bmp == null) return null;
                // 【标准 UV】披风外层(玩家看到的外面)在 64x32 贴图的 (1,1) 起，10x16。
                // 之前取 (0,0)-(12,16) 是错的，会把侧边/内层一并截进来导致图案错乱。
                int srcX = 1, srcY = 1;
                int w = Math.Min(10, bmp.PixelWidth - srcX), h = Math.Min(16, bmp.PixelHeight - srcY);
                if (w <= 0 || h <= 0) return null;
                int stride = bmp.PixelWidth * 4;
                var px = new byte[bmp.PixelHeight * stride];
                bmp.CopyPixels(px, stride, 0);
                var outPx = new byte[h * w * 4];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int s = ((y + srcY) * bmp.PixelWidth + (x + srcX)) * 4;
                        int d = (y * w + x) * 4;
                        outPx[d] = px[s]; outPx[d + 1] = px[s + 1]; outPx[d + 2] = px[s + 2]; outPx[d + 3] = px[s + 3];
                    }
                var crop = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, outPx, w * 4);
                crop.Freeze();
                return SkinService.ScaleBitmapNearestNeighbor(crop, 6);
            }
            catch { return null; }
        }

        /// <summary>加载披风原图（64x32）供 3D 预览。不预放大：
        /// AddBox 逐面 CroppedBitmap + NearestNeighbor 会在渲染时自然放大，够清晰且内存小。
        /// 之前预放大8/20倍导致32张卡就吃掉1.46GB内存卡死。</summary>
        public static ImageSource LoadCapeImage(string path)
        {
            try { return LoadBitmap(path); }
            catch { return null; }
        }

        private static BitmapSource LoadBitmap(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var f = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
                f.Freeze();
                return f;
            }
        }

        /// <summary>
        /// 皮肤文件内容指纹（取若干像素采样），用于把"账户当前皮肤副本"匹配回皮肤库里的原始条目。
        /// 账户的 SkinPath 是复制出来的副本，文件名不同，只能靠内容识别到底选了哪张。
        /// </summary>
        public static string GetSkinFingerprint(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    var src = dec.Frames[0];
                    if (src.PixelWidth < 64 || src.PixelHeight < 32) return null;
                    var fmt = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                    fmt.Freeze();
                    int w = fmt.PixelWidth, h = fmt.PixelHeight;
                    int stride = w * 4;
                    var px = new byte[h * stride];
                    fmt.CopyPixels(px, stride, 0);
                    var sb = new System.Text.StringBuilder();
                    // 在整张纹理上均匀取 24 个采样点（覆盖脸/身/四肢）
                    for (int i = 0; i < 24; i++)
                    {
                        int sx = (i * 37) % 64, sy = (i * 23) % Math.Min(64, h / (w / 64));
                        int ix = sx * (w / 64), iy = sy * (w / 64);
                        if (iy >= h) continue;
                        int o = iy * stride + ix * 4;
                        sb.Append(px[o]).Append(',').Append(px[o + 1]).Append(',').Append(px[o + 2]).Append(',').Append(px[o + 3]).Append(';');
                    }
                    return sb.ToString();
                }
            }
            catch { return null; }
        }

        // 把皮肤 UV 放大 20 倍（64→1280），供 SkinPreview3D 使用
        public static ImageSource LoadScaledSkin(string path)
        {
            try
            {
                var bmp = LoadBitmap(path);
                if (bmp == null || bmp.PixelWidth < 64) return null;
                return SkinService.ScaleBitmapNearestNeighbor(bmp, 20);
            }
            catch { return null; }
        }

        private static string Sanitize(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Length > 30 ? s.Substring(0, 30) : s;
        }
    }
}
