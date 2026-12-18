using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CraftGate.Services
{
    /// <summary>
    /// 微软正版登录 —— 授权码流（PKCE + 本地回调），照抄 HMCL 的实现。
    /// 流程：本地起 127.0.0.1:29111~29115 回调服务 → 打开浏览器授权页
    ///      → 浏览器带 code 回调本地 → 用 code + code_verifier 换 token
    ///      → Xbox → XSTS → Minecraft → profile。
    /// 相比设备码流，这个不用用户手输验证码，且这个 Client ID 走授权码流实测可用。
    /// </summary>
    public static class MicrosoftAuthCodeService
    {
        // HMCL 抓到的 Client ID（已过 Mojang 白名单），授权码流端点
        private const string ClientId = "6a3728d6-27a3-4180-99bb-479895b8f88e";
        private const string AuthorizeUrl = "https://login.live.com/oauth20_authorize.srf";
        private const string TokenUrl = "https://login.live.com/oauth20_token.srf";
        private const string Scope = "XboxLive.signin offline_access";
        private static readonly int[] Ports = { 29111, 29112, 29113, 29114, 29115 };

        private static readonly HttpClient _http = new HttpClient();
        private static string AccountFile => Path.Combine(PathManager.DataDir, "account_ms.json");

        private class CachedSession : MicrosoftLoginService.MicrosoftSession
        {
            public DateTime SavedAt { get; set; }
        }

        /// <summary>发起授权码登录。statusCallback 用于更新 UI 提示。</summary>
        public static async Task<MicrosoftLoginService.MicrosoftSession> LoginAsync(
            Action<string> statusCallback, CancellationToken ct)
        {
            // 1) 生成 PKCE verifier / challenge 和 state
            string codeVerifier = Base64Url(RandomBytes(64));
            string codeChallenge = Base64Url(SHA256.Create().ComputeHash(Encoding.ASCII.GetBytes(codeVerifier)));
            string state = Base64Url(RandomBytes(32));

            // 2) 起本地回调服务，拿到一个可用端口
            int port = -1;
            for (int i = 0; i < Ports.Length; i++)
            {
                try
                {
                    var probe = new TcpListener(IPAddress.Loopback, Ports[i]);
                    probe.Start();
                    probe.Stop();
                    port = Ports[i];
                    break;
                }
                catch { /* 端口被占，试下一个 */ }
            }
            if (port < 0) throw new InvalidOperationException("找不到可用的本地回调端口（29111-29115 都被占用）。请关掉 HMCL/PCL 等启动器后重试。");

            string redirectUri = string.Format("http://localhost:{0}/auth-response", port);
            statusCallback?.Invoke("正在打开浏览器，请在网页中登录微软账号...");

            // 3) 先启动监听，再打开浏览器（避免浏览器回调太快漏掉）
            Task<string> codeTask = WaitForCallbackAsync(port, state, ct);
            string authorizeUrl = AuthorizeUrl
                + "?client_id=" + Uri.EscapeDataString(ClientId)
                + "&response_type=code"
                + "&redirect_uri=" + Uri.EscapeDataString(redirectUri)
                + "&scope=" + Uri.EscapeDataString(Scope)
                + "&prompt=select_account"
                + "&code_challenge=" + Uri.EscapeDataString(codeChallenge)
                + "&state=" + Uri.EscapeDataString(state)
                + "&code_challenge_method=S256";

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(authorizeUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法打开浏览器，请手动复制这个网址到浏览器：" + authorizeUrl + "（" + ex.Message + "）");
            }

            statusCallback?.Invoke("等待浏览器授权完成...");
            string code = await codeTask.ConfigureAwait(false);
            if (string.IsNullOrEmpty(code)) throw new InvalidOperationException("没有拿到授权码，请重试。");

            // 4) code -> token
            statusCallback?.Invoke("正在换取登录令牌...");
            var form = new FormUrlEncodedContent(new[]
            {
                new System.Collections.Generic.KeyValuePair<string,string>("client_id", ClientId),
                new System.Collections.Generic.KeyValuePair<string,string>("code", code),
                new System.Collections.Generic.KeyValuePair<string,string>("grant_type", "authorization_code"),
                new System.Collections.Generic.KeyValuePair<string,string>("code_verifier", codeVerifier),
                new System.Collections.Generic.KeyValuePair<string,string>("redirect_uri", redirectUri),
                new System.Collections.Generic.KeyValuePair<string,string>("scope", Scope)
            });
            var resp = await _http.PostAsync(TokenUrl, form).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException("换取令牌失败：" + Trunc(body));
            var tokenObj = JObject.Parse(body);
            string msToken = tokenObj["access_token"]?.ToString();
            if (string.IsNullOrEmpty(msToken)) throw new InvalidOperationException("微软没返回 access_token：" + Trunc(body));

            // 5) 后续链路与设备码流一致
            statusCallback?.Invoke("正在验证 Xbox 账号...");
            var xsts = await AuthenticateXboxAsync(msToken).ConfigureAwait(false);
            statusCallback?.Invoke("正在获取 Minecraft 令牌...");
            string mcToken = await GetMinecraftTokenAsync(xsts.Uhs, xsts.Token).ConfigureAwait(false);
            statusCallback?.Invoke("正在确认游戏所有权...");
            var profile = await GetProfileAsync(mcToken).ConfigureAwait(false);

            var session = new MicrosoftLoginService.MicrosoftSession
            {
                Username = profile["name"]?.ToString(),
                AccessToken = mcToken,
                Uuid = profile["id"]?.ToString(),
                UserType = "msa"
            };

            Directory.CreateDirectory(PathManager.DataDir);
            var cached = new CachedSession
            {
                Username = session.Username, AccessToken = mcToken, Uuid = session.Uuid,
                UserType = "msa", SavedAt = DateTime.Now
            };
            File.WriteAllText(AccountFile, JsonConvert.SerializeObject(cached, Formatting.Indented));
            return session;
        }

        /// <summary>在指定端口等浏览器回调，校验 state，返回 code。用 TcpListener 自己解析 HTTP，绕开 http.sys 的 URL ACL 权限问题。</summary>
        private static async Task<string> WaitForCallbackAsync(int port, string expectedState, CancellationToken ct)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            var tcs = new TaskCompletionSource<string>();
            CancellationTokenRegistration reg = default;

            try
            {
                reg = ct.Register(() =>
                {
                    tcs.TrySetCanceled();
                    try { listener.Stop(); } catch { }
                });

                while (!tcs.Task.IsCompleted)
                {
                    TcpClient client;
                    try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                    catch (ObjectDisposedException) { break; }
                    catch (SocketException) { break; }

                    using (client)
                    {
                        try
                        {
                            client.ReceiveTimeout = 5000;
                            var stream = client.GetStream();
                            var buf = new byte[8192];
                            var sb = new StringBuilder();
                            while (sb.ToString().IndexOf("\r\n\r\n") < 0)
                            {
                                int n = await stream.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                                if (n <= 0) break;
                                sb.Append(Encoding.ASCII.GetString(buf, 0, n));
                            }
                            string requestLine = sb.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None)[0];
                            // GET /auth-response?code=xxx&state=yyy HTTP/1.1
                            var parts = requestLine.Split(' ');
                            if (parts.Length >= 2 && parts[1].StartsWith("/auth-response?", StringComparison.OrdinalIgnoreCase))
                            {
                                var query = ParseQuery(parts[1].Substring(parts[1].IndexOf('?') + 1));
                                string code = query.ContainsKey("code") ? query["code"] : null;
                                string gotState = query.ContainsKey("state") ? query["state"] : null;
                                if (code != null && string.Equals(gotState, expectedState, StringComparison.Ordinal))
                                    tcs.TrySetResult(code);
                                else
                                    tcs.TrySetException(new InvalidOperationException("授权回调校验失败（state 不匹配或缺少 code），请重试。"));
                            }

                            string page = "<html><head><meta charset=\"utf-8\"><title>CraftGate</title></head>"
                                + "<body style=\"font-family:sans-serif;text-align:center;padding:60px;background:#1E2025;color:#eee\">"
                                + "<h2 style=\"color:#3DDC84\">登录成功</h2><p>可以关闭这个页面，回到 CraftGate 了。</p></body></html>";
                            string header = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + Encoding.UTF8.GetByteCount(page) + "\r\nConnection: close\r\n\r\n";
                            byte[] outBytes = Encoding.UTF8.GetBytes(header + page);
                            await stream.WriteAsync(outBytes, 0, outBytes.Length).ConfigureAwait(false);
                            await stream.FlushAsync().ConfigureAwait(false);
                        }
                        catch { /* 单个连接出错就跳过 */ }
                    }
                }
                return await tcs.Task.ConfigureAwait(false);
            }
            finally
            {
                reg.Dispose();
                try { listener.Stop(); } catch { }
            }
        }

        private static System.Collections.Generic.Dictionary<string, string> ParseQuery(string q)
        {
            var d = new System.Collections.Generic.Dictionary<string, string>();
            foreach (var pair in q.Split('&'))
            {
                int i = pair.IndexOf('=');
                if (i < 0) continue;
                string k = Uri.UnescapeDataString(pair.Substring(0, i).Replace('+', ' '));
                string v = Uri.UnescapeDataString(pair.Substring(i + 1).Replace('+', ' '));
                d[k] = v;
            }
            return d;
        }

        private static byte[] RandomBytes(int n)
        {
            var b = new byte[n];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            return b;
        }

        private static string Base64Url(byte[] data) =>
            Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private class XstsResult { public string Uhs { get; set; } public string Token { get; set; } }

        private static async Task<XstsResult> AuthenticateXboxAsync(string msToken)
        {
            // 【2026-12-18 修复】授权码流从 login.live.com 拿到的是 RPS token，
            // 必须用 HMCL 同款的 RPS 格式（AuthMethod=RPS + RpsTicket="d="+token），
            // 旧的 Identities 格式只适用于 microsoftonline.com 的 token，会报"Xbox 认证失败"。
            var body = new JObject
            {
                ["Properties"] = new JObject
                {
                    ["AuthMethod"] = "RPS",
                    ["SiteName"] = "user.auth.xboxlive.com",
                    ["RpsTicket"] = "d=" + msToken
                },
                ["RelyingParty"] = "http://auth.xboxlive.com",
                ["TokenType"] = "JWT"
            };
            var req = new HttpRequestMessage(HttpMethod.Post, "https://user.auth.xboxlive.com/user/authenticate")
            { Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json") };
            req.Headers.Add("x-xbl-contract-version", "1");
            var resp = await _http.SendAsync(req).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException("Xbox 认证失败: " + Trunc(text));
            string userToken = JObject.Parse(text)["Token"]?.ToString();

            // XSTS 也用 HMCL 同款：SandboxId（不是 Sandbox）
            var body2 = new JObject
            {
                ["Properties"] = new JObject
                {
                    ["SandboxId"] = "RETAIL",
                    ["UserTokens"] = new JArray { userToken }
                },
                ["RelyingParty"] = "rp://api.minecraftservices.com/",
                ["TokenType"] = "JWT"
            };
            var req2 = new HttpRequestMessage(HttpMethod.Post, "https://xsts.auth.xboxlive.com/xsts/authorize")
            { Content = new StringContent(body2.ToString(Formatting.None), Encoding.UTF8, "application/json") };
            req2.Headers.Add("x-xbl-contract-version", "1");
            var resp2 = await _http.SendAsync(req2).ConfigureAwait(false);
            string text2 = await resp2.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp2.IsSuccessStatusCode)
            {
                long errCode = 0;
                try { errCode = JObject.Parse(text2)["XErr"]?.Value<long>() ?? 0; } catch { }
                if (errCode == 2148916233L) throw new InvalidOperationException("这个微软账号还没有 Xbox 账号，请先在 xbox.com 创建。");
                throw new InvalidOperationException("XSTS 认证失败: " + Trunc(text2));
            }
            var o = JObject.Parse(text2);
            return new XstsResult
            {
                Uhs = o["DisplayClaims"]?["xui"]?[0]?["uhs"]?.ToString(),
                Token = o["Token"]?.ToString()
            };
        }

        private static async Task<string> GetMinecraftTokenAsync(string uhs, string xstsToken)
        {
            var j = new JObject { ["identityToken"] = string.Format("XBL3.0 x={0};{1}", uhs, xstsToken) };
            var resp = await _http.PostAsync("https://api.minecraftservices.com/authentication/login_with_xbox",
                new StringContent(j.ToString(Formatting.None), Encoding.UTF8, "application/json")).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException("Minecraft 认证失败: " + Trunc(text));
            return JObject.Parse(text)["access_token"]?.ToString();
        }

        private static async Task<JObject> GetProfileAsync(string mcToken)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mcToken);
            var resp = await _http.SendAsync(req).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException("该账号未拥有 Minecraft Java 版，或 Client ID 未通过 Mojang 白名单审核。");
            return JObject.Parse(text);
        }

        private static string Trunc(string s) => s.Length > 160 ? s.Substring(0, 160) + "..." : s;
    }
}
