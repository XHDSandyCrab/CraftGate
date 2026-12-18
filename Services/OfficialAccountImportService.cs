using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CraftGate.Services
{
    /// <summary>
    /// 【2026-12-18】从官方启动器（含 Microsoft Store 版）导入已登录的微软账号。
    /// 原理：官方启动器把 Xbox token 缓存在 Windows 凭据管理器的 MCLMS|&lt;uuid&gt; 条目里，
    /// 读出后走标准 XSTS → Minecraft token → profile 链路即可，无需 Client ID / Mojang 白名单。
    /// 缺点：token 会过期（约 1~2 周），过期后需在官方启动器重新登录一次再导入。
    /// </summary>
    public static class OfficialAccountImportService
    {
        private static readonly HttpClient _http = new HttpClient();

        public class ImportResult
        {
            public bool Success { get; set; }
            public string Username { get; set; }
            public string Uuid { get; set; }
            public string AccessToken { get; set; }
            public string Message { get; set; }
        }

        // ===== Windows 凭据管理器 (Credential Manager) P/Invoke =====
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CREDENTIAL
        {
            public uint Flags;
            public uint Type;
            public IntPtr TargetName;
            public IntPtr Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            public IntPtr TargetAlias;
            public IntPtr UserName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(string target, uint type, uint reserved, out IntPtr credential);

        [DllImport("advapi32.dll")]
        private static extern void CredFree(IntPtr buffer);

        private const uint CRED_TYPE_GENERIC = 1;

        private static byte[] ReadCredential(string target)
        {
            IntPtr ptr;
            if (!CredRead(target, CRED_TYPE_GENERIC, 0, out ptr)) return null;
            try
            {
                var cred = (CREDENTIAL)Marshal.PtrToStructure(ptr, typeof(CREDENTIAL));
                var blob = new byte[cred.CredentialBlobSize];
                if (cred.CredentialBlobSize > 0)
                    Marshal.Copy(cred.CredentialBlob, blob, 0, (int)cred.CredentialBlobSize);
                return blob;
            }
            finally { CredFree(ptr); }
        }

        /// <summary>列出凭据管理器里所有 MCLMS|... 的账号 target。</summary>
        /// 【2026-12-18 修】买正版后官方重建了凭据：账号 JSON 里的 UUID 是旧的(0ca31501...)，
        /// 但凭据 key 用的是新的微软账号 ID(a229a402...)，按 JSON 拼名字读不到。
        /// 改为直接枚举凭据管理器所有 MCLMS| 条目，哪个有 Xbox token 就用哪个，不依赖账号文件。
        private static System.Collections.Generic.List<string> FindOfficialAccountTargets()
        {
            var result = new System.Collections.Generic.List<string>();
            IntPtr pCredArray = IntPtr.Zero;
            try
            {
                uint count = 0;
                if (CredEnumerate(null, 0, out count, out pCredArray))
                {
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr pCred = Marshal.ReadIntPtr(pCredArray, i * IntPtr.Size);
                        if (pCred == IntPtr.Zero) continue;
                        var cred = (CREDENTIAL)Marshal.PtrToStructure(pCred, typeof(CREDENTIAL));
                        if (cred.TargetName == IntPtr.Zero) continue;
                        string target = Marshal.PtrToStringUni(cred.TargetName);
                        // 只要 Xbox user token 的裸 MCLMS|<id>（排除 |AzureToken / |MCToken 等后缀）
                        if (target != null && target.StartsWith("MCLMS|", StringComparison.OrdinalIgnoreCase)
                            && !target.Contains("|AzureToken") && !target.Contains("|MCToken")
                            && target.LastIndexOf('|') == 5 /* 只有开头一个竖线 */)
                            result.Add(target);
                    }
                }
            }
            catch { }
            finally
            {
                if (pCredArray != IntPtr.Zero) CredFree(pCredArray);
            }
            // 兜底：账号文件里的 UUID 也加进来（旧版官方启动器结构）
            try
            {
                foreach (var file in new[] { "launcher_accounts_microsoft_store.json", "launcher_accounts.json" })
                {
                    string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", file);
                    if (!File.Exists(path)) continue;
                    var accounts = JObject.Parse(File.ReadAllText(path))["accounts"] as JObject;
                    if (accounts == null) continue;
                    foreach (var prop in accounts.Properties())
                    {
                        string t = "MCLMS|" + prop.Name;
                        if (!result.Contains(t)) result.Add(t);
                    }
                }
            }
            catch { }
            return result;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredEnumerate(string filter, uint flags, out uint count, out IntPtr credentials);

        /// <summary>从凭据 blob 中提取 Xbox Live JWT（blob 头部是固定 GUID+flags，JWT 以 eyJ 开头）。</summary>
        private static string ExtractXboxToken(byte[] blob)
        {
            if (blob == null) return null;
            string text = Encoding.UTF8.GetString(blob);
            int i = text.IndexOf("eyJ", StringComparison.Ordinal);
            if (i < 0) return null;
            string jwt = text.Substring(i).Trim('\0').Trim();
            int end = jwt.IndexOfAny(new[] { '\0', ' ', '\r', '\n' });
            if (end > 0) jwt = jwt.Substring(0, end);
            // 合法性粗检：必须三段式
            if (jwt.Split('.').Length != 3) return null;
            return jwt;
        }

        private static long GetJwtExp(string jwt)
        {
            try
            {
                var p = jwt.Split('.')[1];
                p = p.Replace('-', '+').Replace('_', '/');
                p += new string('=', (4 - p.Length % 4) % 4);
                var d = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(p)));
                return d["exp"]?.Value<long>() ?? 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// 导入官方账号。xuid/token 来自凭据管理器，无需 Client ID。
        /// 返回可直接写入 OfflineAccount 的正版凭证。
        /// </summary>
        public static async Task<ImportResult> ImportAsync(Action<string> statusCallback = null)
        {
            try
            {
                statusCallback?.Invoke("正在查找官方启动器账号...");
                var targets = FindOfficialAccountTargets();
                if (targets.Count == 0)
                    return Fail("没找到官方启动器账号。请先用官方启动器（或 Microsoft Store 版 Minecraft）登录一次你的微软账号。");

                string xboxToken = null;
                foreach (var t in targets)
                {
                    var blob = ReadCredential(t);
                    var token = ExtractXboxToken(blob);
                    if (token != null) { xboxToken = token; break; }
                }
                if (xboxToken == null)
                    return Fail("找到了官方账号，但读不到登录凭据。请在官方启动器里退出再重新登录一次。");

                long exp = GetJwtExp(xboxToken);
                if (exp > 0 && exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                    return Fail("官方启动器的登录凭据已过期。\n请打开官方启动器（或 Microsoft Store 版 Minecraft），退出账号后重新登录一次，再回来点导入。");

                statusCallback?.Invoke("正在验证 Xbox 账号...");
                string xstsToken, uhs;
                try
                {
                    var body = new JObject
                    {
                        ["Properties"] = new JObject
                        {
                            ["Sandbox"] = "RETAIL",
                            ["SiteName"] = "user.auth.xboxlive.com",
                            ["RelyingParty"] = "rp://api.minecraftservices.com/"
                        },
                        ["UserTokens"] = new JArray { xboxToken },
                        ["TokenType"] = "JWT"
                    };
                    var req = new HttpRequestMessage(HttpMethod.Post, "https://xsts.auth.xboxlive.com/xsts/authorize")
                    {
                        Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json")
                    };
                    req.Headers.Add("x-xbl-contract-version", "1");
                    var resp = await _http.SendAsync(req).ConfigureAwait(false);
                    string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        return Fail("Xbox 验证失败（" + (int)resp.StatusCode + "）。凭据可能已失效，请在官方启动器重新登录后再试。" + (text.Length > 100 ? " " + text.Substring(0, 100) : ""));
                    var xo = JObject.Parse(text);
                    xstsToken = xo["Token"]?.ToString();
                    uhs = xo["DisplayClaims"]?["xui"]?[0]?["uhs"]?.ToString();
                    if (string.IsNullOrEmpty(xstsToken) || string.IsNullOrEmpty(uhs))
                        return Fail("Xbox 验证返回数据不完整，请重试。");
                }
                catch (Exception ex) { return Fail("Xbox 验证出错：" + ex.Message); }

                statusCallback?.Invoke("正在获取 Minecraft 令牌...");
                string mcToken;
                try
                {
                    var j = new JObject { ["identityToken"] = $"XBL3.0 x={uhs};{xstsToken}" };
                    var resp = await _http.PostAsync("https://api.minecraftservices.com/authentication/login_with_xbox",
                        new StringContent(j.ToString(Formatting.None), Encoding.UTF8, "application/json")).ConfigureAwait(false);
                    string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        return Fail("获取 Minecraft 令牌失败（" + (int)resp.StatusCode + "）：" + (text.Length > 150 ? text.Substring(0, 150) : text));
                    mcToken = JObject.Parse(text)["access_token"]?.ToString();
                    if (string.IsNullOrEmpty(mcToken)) return Fail("Minecraft 令牌为空，请重试。");
                }
                catch (Exception ex) { return Fail("获取 Minecraft 令牌出错：" + ex.Message); }

                statusCallback?.Invoke("正在读取游戏档案...");
                string uuid, name;
                try
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
                    req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mcToken);
                    var resp = await _http.SendAsync(req).ConfigureAwait(false);
                    string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        return Fail("读取游戏档案失败（" + (int)resp.StatusCode + "）。请确认这个微软账号拥有 Minecraft Java 版。" + (text.Length > 120 ? " " + text.Substring(0, 120) : ""));
                    var p = JObject.Parse(text);
                    uuid = p["id"]?.ToString();
                    name = p["name"]?.ToString();
                    if (string.IsNullOrEmpty(uuid) || string.IsNullOrEmpty(name))
                        return Fail("游戏档案不完整，这个账号可能没有正版 Java 版。");
                }
                catch (Exception ex) { return Fail("读取游戏档案出错：" + ex.Message); }

                return new ImportResult
                {
                    Success = true,
                    Username = name,
                    Uuid = uuid,
                    AccessToken = mcToken,
                    Message = "导入成功：" + name
                };
            }
            catch (Exception ex)
            {
                return Fail("导入失败：" + ex.Message);
            }
        }

        private static ImportResult Fail(string msg) => new ImportResult { Success = false, Message = msg };
    }
}
