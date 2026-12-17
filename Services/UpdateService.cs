using System;
using System.Reflection;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CraftGate.Services
{
    /// <summary>
    /// 检查更新服务：读取 GitHub Releases 最新版本号，与当前程序版本比较。
    /// 只做"检查 + 提示"，不自动下载替换（避免自更新覆盖正在运行的 exe 引发问题）。
    /// </summary>
    public static class UpdateService
    {
        // 内置默认仓库；用户可在设置里用 UpdateRepo 覆盖（格式 owner/repo）
        public const string DefaultRepo = "XHDSandyCrab/CraftGate";

        private static string Repo
        {
            get
            {
                string configured = ConfigManager.Settings?.UpdateRepo;
                return string.IsNullOrWhiteSpace(configured) ? DefaultRepo : configured.Trim();
            }
        }
        public static string RepoDisplay => Repo;
        private static string ReleaseApi => $"https://api.github.com/repos/{Repo}/releases/latest";

        /// <summary>当前程序版本（读 AssemblyVersion）。Revision 非 0 时保留第四段，形如 0.0.2.1 → "0.0.2.1"；否则显示三段。</summary>
        public static string CurrentVersion
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                if (v == null) return "1.0.0";
                // 【修复】Revision>0 时必须保留第四段，否则 0.0.2.1 被读成 0.0.2，永远比 Release tag 小 → 无限提示更新
                return v.Revision > 0
                    ? $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}"
                    : $"{v.Major}.{v.Minor}.{v.Build}";
            }
        }

        public class UpdateResult
        {
            public bool Success;          // 是否成功获取（网络/解析）
            public bool HasUpdate;        // 是否有新版本
            public string LatestVersion;  // 最新版本号
            public string ReleaseUrl;     // 发布页地址
            public string ReleaseNotes;   // 更新日志（GitHub Release body）
            public bool IsMandatory;      // 是否强制更新（日志含 [强制更新]/MUST_UPDATE 标记时，不显示关闭叉叉）
            public string DownloadUrl;    // exe 附件直链（Release assets）
            public string AssetName;      // 附件文件名
            public long AssetSize;        // 附件字节数
            public string Error;          // 失败原因
        }

        /// <summary>异步检查更新。延迟由调用方控制，本方法只发一个请求。</summary>
        public static async Task<UpdateResult> CheckAsync()
        {
            var result = new UpdateResult();
            try
            {
                // 2026-12-04修复：检查更新必须实时请求，不能用缓存。
                // 之前缓存1天导致：Release刚发布后用户点检查更新，读到的还是昨天"无新版本"的旧缓存，
                // 明明有v0.0.2.2却显示"已是最新版本v0.0.2.1"。用户主动检查=期望最新结果。
                string json = await HttpService.GetStringAsync(ReleaseApi);
                if (string.IsNullOrWhiteSpace(json))
                {
                    result.Error = "无法连接更新服务器";
                    return result;
                }

                var obj = JObject.Parse(json);
                string tag = obj["tag_name"]?.ToString();
                string latest = NormalizeVersion(tag);
                result.LatestVersion = string.IsNullOrEmpty(latest) ? tag : latest;
                result.ReleaseUrl = obj["html_url"]?.ToString();
                // 【2026-12-17】更新日志读取策略：
                // 优先读 Release 附件里的 changelog.md（正文以后改放"人话"给普通用户看）；
                // 读不到/下载失败则回退读 Release 正文 body —— 兼容老版本发布(正文仍是日志)。
                // 这样本次发布正文照旧放日志(老启动器能看)，以后把日志挪进 changelog.md、正文换成人话，
                // 新启动器自动认附件，无缝过渡。
                string bodyNotes = obj["body"]?.ToString() ?? "";
                result.ReleaseNotes = bodyNotes;
                string changelogUrl = null;
                // 解析 Release 附件：找 exe（下载用）+ changelog.md（更新日志用）
                if (obj["assets"] is JArray assets)
                {
                    foreach (var asset in assets)
                    {
                        string name = asset["name"]?.ToString() ?? "";
                        if (name.Equals("changelog.md", StringComparison.OrdinalIgnoreCase)
                            || name.Equals("更新日志.md", StringComparison.OrdinalIgnoreCase))
                        {
                            changelogUrl = asset["browser_download_url"]?.ToString();
                        }
                        else if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            result.AssetName = name;
                            result.AssetSize = asset["size"]?.Value<long>() ?? 0;
                            result.DownloadUrl = asset["browser_download_url"]?.ToString();
                        }
                    }
                }
                // 优先用 changelog.md 覆盖日志；任何失败都保留正文 fallback
                if (!string.IsNullOrEmpty(changelogUrl))
                {
                    try
                    {
                        // 用缓存版：changelog URL 含 tag、每次发布都不同，缓存 key 天然隔离，
                        // 且避免每次"检查更新"都去 GitHub 拉一次正文拖慢响应。
                        string md = await HttpService.GetStringCachedAsync(changelogUrl, 1);
                        if (!string.IsNullOrWhiteSpace(md))
                            result.ReleaseNotes = md;
                    }
                    catch { /* 下载失败→保留 body */ }
                }
                // 更新日志里含 [强制更新] 或 MUST_UPDATE 即视为必须更新 → 弹窗不显示关闭叉叉
                // 放到最后判断，确保 changelog.md 里的标记也生效
                result.IsMandatory = System.Text.RegularExpressions.Regex.IsMatch(
                    result.ReleaseNotes, @"(\[强制更新\]|\[必须更新\]|MUST_UPDATE)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (string.IsNullOrEmpty(latest))
                {
                    result.Error = "更新信息格式异常";
                    return result;
                }

                result.Success = true;
                result.HasUpdate = Compare(latest, CurrentVersion) > 0;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            return result;
        }

        /// <summary>规范化版本号：去掉 v 前缀与预发布后缀，只留 x.y.z。</summary>
        private static string NormalizeVersion(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            string v = tag.Trim().TrimStart('v', 'V');
            int dash = v.IndexOf('-');
            if (dash >= 0) v = v.Substring(0, dash);
            // 只保留数字和点
            var sb = new System.Text.StringBuilder();
            bool dot = false;
            foreach (char c in v)
            {
                if (char.IsDigit(c)) { sb.Append(c); dot = false; }
                else if (c == '.' && !dot) { sb.Append(c); dot = true; }
            }
            return sb.Length > 0 ? sb.ToString() : null;
        }

        /// <summary>版本比较：a>b 返回正数，相等 0，a&lt;b 负数。按段逐位比较。</summary>
        private static int Compare(string a, string b)
        {
            var pa = a.Split('.');
            var pb = b.Split('.');
            int n = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < n; i++)
            {
                int ia = i < pa.Length && int.TryParse(pa[i], out var x) ? x : 0;
                int ib = i < pb.Length && int.TryParse(pb[i], out var y) ? y : 0;
                if (ia != ib) return ia.CompareTo(ib);
            }
            return 0;
        }
    }
}
