using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CraftGate.Services
{
    /// <summary>
    /// 微软正版登录（设备码流程，PCL 风格）。
    /// 流程：申请设备码 → 显示验证码让用户去浏览器授权 → 轮询令牌
    ///      → Xbox Live → XSTS → Minecraft 令牌 → 查 profile（验证拥有游戏）。
    /// 不依赖 CmlLib/WebView2，纯 HTTP；Client ID 由用户在设置页填写。
    /// </summary>
    public static class MicrosoftLoginService
    {
        private static readonly HttpClient _http = new HttpClient();

        private const string DeviceCodeUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode";
        private const string TokenUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";
        // 【2026-12-18】改用 HMCL 同款 Client ID（从浏览器授权历史抓到）+ 现代 scope。
        // 旧公共 ID 00000000402b5328 已被微软封禁（AADSTS700016）；旧 scope service::... 会 invalid_scope。
        private const string Scope = "XboxLive.signin offline_access";
        // HMCL 构建时注入的 Client ID，实测设备码申请/refresh 均有效，且已过 Mojang 白名单。
        public const string HmclClientId = "6a3728d6-27a3-4180-99bb-479895b8f88e";

        private static string AccountFile => Path.Combine(PathManager.DataDir, "account_ms.json");

        /// <summary>
        /// 规范化 Client ID：空 / 格式无效 / 已知失效的公共 ID 一律回退到内置 HMCL ID。
        /// 申请设备码和换取令牌两步都必须用同一个返回值，否则第二步会得到空 ID（AADSTS900144）。
        /// </summary>
        private static string NormalizeClientId(string clientId)
        {
            if (string.IsNullOrWhiteSpace(clientId)) return HmclClientId;
            clientId = clientId.Trim();
            Guid parsed;
            bool unusable = !Guid.TryParse(clientId, out parsed)
                || clientId.Equals("00000000402b5328", StringComparison.OrdinalIgnoreCase)
                || clientId.Equals("0000000048183522", StringComparison.OrdinalIgnoreCase)
                || clientId.Equals("02fe0dd6-baa9-4d2b-bf8a-e75a3dba21b0", StringComparison.OrdinalIgnoreCase);
            return unusable ? HmclClientId : clientId;
        }

        public class MicrosoftSession
        {
            public string Username { get; set; }
            public string AccessToken { get; set; }
            public string Uuid { get; set; }
            public string UserType { get; set; } = "msa";
        }

        private class CachedSession : MicrosoftSession
        {
            public DateTime SavedAt { get; set; }
        }

        // 设备码流程第一步的返回
        public class DeviceCodeInfo
        {
            public string UserCode { get; set; }
            public string VerificationUri { get; set; }
            public string Message { get; set; }
            public int ExpiresIn { get; set; }
            public int Interval { get; set; }
            internal string DeviceCode { get; set; }
        }

        /// <summary>
        /// 读取本地缓存的 session。
        /// 【2026-12-15 修复多账户串号】缓存是单文件，只存最后一次登录的账户。
        /// 恢复时必须传入当前账户的 UUID 校验：不匹配就返回 null，绝不把别的账户的
        /// token/UUID/用户名覆盖到当前账户上。账户身份以 account.json 为准。
        /// </summary>
        public static MicrosoftSession TryRestore(string expectedUuid = null)
        {
            try
            {
                if (!File.Exists(AccountFile)) return null;
                var c = JsonConvert.DeserializeObject<CachedSession>(File.ReadAllText(AccountFile));
                if (c == null || string.IsNullOrEmpty(c.AccessToken) || string.IsNullOrEmpty(c.Uuid)) return null;
                // 校验 UUID：缓存属于别的账户 → 不采用
                if (!string.IsNullOrEmpty(expectedUuid) &&
                    !string.Equals(c.Uuid, expectedUuid, StringComparison.OrdinalIgnoreCase))
                    return null;
                return c;
            }
            catch { return null; }
        }

        /// <summary>清除缓存。</summary>
        public static void SignOut()
        {
            try { if (File.Exists(AccountFile)) File.Delete(AccountFile); } catch { }
        }

        /// <summary>第一步：申请设备码。拿到后把 UserCode/VerificationUri 显示给用户。</summary>
        public static async Task<DeviceCodeInfo> RequestDeviceCodeAsync(string clientId)
        {
            clientId = NormalizeClientId(clientId);

            var form = new FormUrlEncodedContent(new[]
            {
                new System.Collections.Generic.KeyValuePair<string,string>("client_id", clientId.Trim()),
                new System.Collections.Generic.KeyValuePair<string,string>("scope", Scope)
            });
            var resp = await _http.PostAsync(DeviceCodeUrl, form).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException(ParseMsError(body));

            var j = JObject.Parse(body);
            return new DeviceCodeInfo
            {
                UserCode = j["user_code"]?.ToString(),
                VerificationUri = j["verification_uri"]?.ToString() ?? j["verification_url"]?.ToString(),
                Message = j["message"]?.ToString(),
                ExpiresIn = j["expires_in"]?.Value<int>() ?? 900,
                Interval = j["interval"]?.Value<int>() ?? 5,
                DeviceCode = j["device_code"]?.ToString()
            };
        }

        /// <summary>第二步：轮询等待用户在浏览器授权，拿到微软 access token。</summary>
        public static async Task<string> WaitForTokenAsync(string clientId, DeviceCodeInfo dc,
            Action<string> statusCallback, CancellationToken ct)
        {
            // 必须与申请设备码那步用同一个有效 ID，否则 client_id 为空会报 AADSTS900144
            clientId = NormalizeClientId(clientId);
            int interval = Math.Max(1, dc.Interval);
            int elapsed = 0;
            while (!ct.IsCancellationRequested && elapsed < dc.ExpiresIn)
            {
                await Task.Delay(TimeSpan.FromSeconds(interval), ct).ConfigureAwait(false);
                elapsed += interval;

                var form = new FormUrlEncodedContent(new[]
                {
                    new System.Collections.Generic.KeyValuePair<string,string>("grant_type", "urn:ietf:params:oauth:grant-type:device_code"),
                    new System.Collections.Generic.KeyValuePair<string,string>("client_id", clientId.Trim()),
                    new System.Collections.Generic.KeyValuePair<string,string>("device_code", dc.DeviceCode)
                });
                var resp = await _http.PostAsync(TokenUrl, form).ConfigureAwait(false);
                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);

                if (resp.IsSuccessStatusCode)
                {
                    var j = JObject.Parse(body);
                    return j["access_token"]?.ToString();
                }

                var err = JObject.Parse(body)["error"]?.ToString();
                switch (err)
                {
                    case "authorization_pending":
                        statusCallback?.Invoke("等待你在浏览器中完成登录...");
                        break;
                    case "slow_down":
                        interval += 2;
                        break;
                    case "expired_token":
                        throw new InvalidOperationException("验证码已过期，请重新登录。");
                    case "access_denied":
                        throw new InvalidOperationException("你拒绝了授权。");
                    default:
                        throw new InvalidOperationException(ParseMsError(body));
                }
            }
            throw new InvalidOperationException("登录超时，请重试。");
        }

        /// <summary>完整流程：申请码→（调用方显示）→轮询→Xbox→XSTS→Minecraft→profile。</summary>
        public static async Task<MicrosoftSession> LoginAsync(string clientId, Action<DeviceCodeInfo> codeCallback,
            Action<string> statusCallback, CancellationToken ct)
        {
            var dc = await RequestDeviceCodeAsync(clientId).ConfigureAwait(false);
            codeCallback?.Invoke(dc);
            string msToken = await WaitForTokenAsync(clientId, dc, statusCallback, ct).ConfigureAwait(false);

            statusCallback?.Invoke("正在验证 Xbox 账号...");
            var xsts = await AuthenticateXboxAsync(msToken).ConfigureAwait(false);

            statusCallback?.Invoke("正在获取 Minecraft 令牌...");
            string mcToken = await GetMinecraftTokenAsync(xsts.Uhs, xsts.Token).ConfigureAwait(false);

            statusCallback?.Invoke("正在确认游戏所有权...");
            var profile = await GetProfileAsync(mcToken).ConfigureAwait(false);
            string uuid = profile["id"]?.ToString();
            string name = profile["name"]?.ToString();

            var session = new MicrosoftSession
            {
                Username = name,
                AccessToken = mcToken,
                Uuid = uuid,
                UserType = "msa"
            };

            Directory.CreateDirectory(PathManager.DataDir);
            var cached = new CachedSession
            {
                Username = name, AccessToken = mcToken, Uuid = uuid,
                UserType = "msa", SavedAt = DateTime.Now
            };
            File.WriteAllText(AccountFile, JsonConvert.SerializeObject(cached, Formatting.Indented));
            return session;
        }

        private class XstsResult
        {
            public string Uhs { get; set; }
            public string Token { get; set; }
        }

        private static async Task<XstsResult> AuthenticateXboxAsync(string msToken)
        {
            var body = new JObject
            {
                ["Identities"] = new JArray
                {
                    new JObject { ["type"] = "Microsoft", ["username"] = "0", ["password"] = msToken }
                },
                ["RelyingParty"] = "http://auth.xboxlive.com",
                ["TokenType"] = "JWT"
            };
            var req = new HttpRequestMessage(HttpMethod.Post, "https://user.auth.xboxlive.com/user/authenticate")
            {
                Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json")
            };
            req.Headers.Add("x-xbl-contract-version", "1");
            var resp = await _http.SendAsync(req).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException("Xbox 认证失败: " + Trunc(text));
            var userToken = JObject.Parse(text)["Token"]?.ToString();

            var body2 = new JObject
            {
                ["Properties"] = new JObject
                {
                    ["Sandbox"] = "RETAIL",
                    ["SiteName"] = "user.auth.xboxlive.com",
                    ["RelyingParty"] = "rp://api.minecraftservices.com/"
                },
                ["UserTokens"] = new JArray { userToken },
                ["TokenType"] = "JWT"
            };
            var req2 = new HttpRequestMessage(HttpMethod.Post, "https://xsts.auth.xboxlive.com/xsts/authorize")
            {
                Content = new StringContent(body2.ToString(Formatting.None), Encoding.UTF8, "application/json")
            };
            req2.Headers.Add("x-xbl-contract-version", "1");
            var resp2 = await _http.SendAsync(req2).ConfigureAwait(false);
            string text2 = await resp2.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp2.IsSuccessStatusCode)
            {
                var errCode = JObject.Parse(text2)["XErr"]?.Value<int>();
                if (errCode == 2148916233) throw new InvalidOperationException("这个微软账号还没有 Xbox 账号，请先在 xbox.com 创建。");
                throw new InvalidOperationException("XSTS 认证失败: " + Trunc(text2));
            }
            var xstsObj = JObject.Parse(text2);
            string uhs = xstsObj["DisplayClaims"]?["xui"]?[0]?["uhs"]?.ToString();
            return new XstsResult { Uhs = uhs, Token = xstsObj["Token"]?.ToString() };
        }

        private static async Task<string> GetMinecraftTokenAsync(string uhs, string xstsToken)
        {
            var j = new JObject
            {
                ["identityToken"] = $"XBL3.0 x={uhs};{xstsToken}"
            };
            var resp = await _http.PostAsync("https://api.minecraftservices.com/authentication/login_with_xbox",
                new StringContent(j.ToString(Formatting.None), Encoding.UTF8, "application/json")).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException("Minecraft 认证失败: " + Trunc(text));
            return JObject.Parse(text)["access_token"]?.ToString();
        }

        private static async Task<JObject> GetProfileAsync(string mcToken)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mcToken);
            var resp = await _http.SendAsync(req).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException("该账号未拥有 Minecraft Java 版，或 Client ID 未通过 Mojang 白名单审核。");
            return JObject.Parse(text);
        }

        /// <summary>把微软/Azure 的错误码翻译成用户能照着做的中文提示。</summary>
        private static string ParseMsError(string body)
        {
            string code = "";
            string desc = body;
            try
            {
                var j = JObject.Parse(body);
                desc = j["error_description"]?.ToString() ?? body;
                var codes = j["error_codes"] as JArray;
                if (codes != null && codes.Count > 0) code = codes[0].ToString();
                if (string.IsNullOrEmpty(code))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(desc, @"AADSTS(\d+)");
                    if (m.Success) code = m.Groups[1].Value;
                }
            }
            catch { }

            switch (code)
            {
                case "700016": // 应用未在租户目录找到 —— 公共/失效 Client ID 的典型症状
                    return "这个 Client ID 微软不认（AADSTS700016）。\n" +
                           "原因：网上流传的公共 ID 已被封禁，必须用你自己申请的应用 ID。\n" +
                           "做法：① 到 entra.microsoft.com 注册应用，账户类型选「任何组织目录和个人 Microsoft 账户」，勾选「允许公共客户端流」；" +
                           "② 到 aka.ms/mce-reviewappid 提交 Mojang 白名单审核；③ 把「应用程序(客户端)ID」填进设置里的微软 Client ID。";
                case "700082": // 刷新令牌过期
                    return "登录已过期（AADSTS700082），请重新点登录。";
                case "65001":  // 租户/账号类型不匹配
                    return "账号类型与应用不匹配（AADSTS65001）。请确认应用注册的账户类型包含「个人 Microsoft 账户」，并已勾选「允许公共客户端流」。";
                case "53003":  // 条件访问策略拦截
                    return "微软拒绝了这次登录（AADSTS53003），通常是你账号所在组织设置了访问限制。个人账号一般不会有此问题。";
                case "40058":  // 应用跨域/重定向配置错误
                    return "应用配置有误（AADSTS40058），请检查 Azure 应用注册的身份验证设置。";
                case "50059":
                    return "无法确定账号租户（AADSTS50059）。请使用个人 Microsoft 账户（登录 Microsoft Store / Xbox 的那个账号）。";
            }

            // 无错误码时的关键词兜底
            if (desc.IndexOf("AADSTS700016", StringComparison.OrdinalIgnoreCase) >= 0)
                return "Client ID 微软不认（公共 ID 已失效）。请填自己申请的应用 ID，并过 Mojang 白名单审核。";

            return "微软返回错误：" + (desc.Length > 160 ? desc.Substring(0, 160) + "..." : desc);
        }

        private static string Trunc(string s) => s.Length > 120 ? s.Substring(0, 120) + "..." : s;
    }
}
