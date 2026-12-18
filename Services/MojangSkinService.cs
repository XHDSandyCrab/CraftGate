using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CraftGate.Services
{
    /// <summary>
    /// 正版账户外观同步到 Minecraft 官方（minecraftservices.com），
    /// 这样皮肤在官方启动器和其它启动器里都生效。
    /// 官方能力边界（查证 Minecraft Wiki / Mojang API）：
    ///  - 皮肤：POST /minecraft/profile/skins 上传（multipart: variant + file），全启动器可见。
    ///  - 披风：无上传接口，只能从账号已拥有的里选（PUT /minecraft/profile/capes/active）。
    ///  - 鞘翅：官方无接口，跟随披风，只能本地资源包。
    ///  - 名称：微软账号绑定，官方 API 报"不可更改"，只允许本地改（且要查重）。
    /// </summary>
    public static class MojangSkinService
    {
        private static readonly HttpClient _http = new HttpClient();
        private const string ProfileApi = "https://api.minecraftservices.com/minecraft/profile";

        /// <summary>上传皮肤到官方。variant: classic(Steve 宽)/slim(Alex 瘦)。成功返回 true。</summary>
        public static async Task<bool> UploadSkinAsync(string accessToken, string skinPath, bool slim, Action<string> log)
        {
            if (string.IsNullOrWhiteSpace(accessToken))
                throw new InvalidOperationException("正版令牌为空，请重新登录正版账号。");
            if (string.IsNullOrEmpty(skinPath) || !File.Exists(skinPath))
                throw new InvalidOperationException("皮肤文件不存在：" + skinPath);

            // 校验 PNG 尺寸：官方只接受 64x64 或 64x32
            try
            {
                var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(
                    new FileStream(skinPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
                    System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                int w = dec.Frames[0].PixelWidth, h = dec.Frames[0].PixelHeight;
                if (!((w == 64 && h == 64) || (w == 64 && h == 32)))
                    throw new InvalidOperationException($"皮肤尺寸必须是 64×64 或 64×32（当前 {w}×{h}）。");
                log?.Invoke($"[官方皮肤] 图片校验通过 {w}×{h}，上传中...");
            }
            catch (InvalidOperationException) { throw; }
            catch (Exception ex) { throw new InvalidOperationException("皮肤图片读取失败：" + ex.Message); }

            try
            {
                using (var form = new MultipartFormDataContent())
                {
                    form.Add(new StringContent(slim ? "slim" : "classic"), "variant");
                    var bytes = File.ReadAllBytes(skinPath);
                    var fileContent = new ByteArrayContent(bytes);
                    fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                    form.Add(fileContent, "file", "skin.png");

                    var req = new HttpRequestMessage(HttpMethod.Post, ProfileApi + "/skins")
                    {
                        Content = form
                    };
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                    var resp = await _http.SendAsync(req).ConfigureAwait(false);
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        throw new InvalidOperationException(ParseUploadError(resp.StatusCode, body));
                    log?.Invoke("[官方皮肤] 上传成功，官方启动器/其它启动器均已生效。");
                    return true;
                }
            }
            catch (InvalidOperationException) { throw; }
            catch (Exception ex) { throw new InvalidOperationException("上传皮肤到官方失败：" + ex.Message); }
        }

        /// <summary>获取账号已拥有的披风列表（id + alias），用于"同步官方披风"。</summary>
        public static async Task<JArray> GetOwnedCapesAsync(string accessToken)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, ProfileApi);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            var resp = await _http.SendAsync(req).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException("读取官方披风列表失败：" + Trunc(body));
            return JObject.Parse(body)["capes"] as JArray ?? new JArray();
        }

        /// <summary>启用账号已拥有的某件披风（官方全启动器可见）。capeId=null 表示隐藏披风。</summary>
        public static async Task<bool> SetActiveCapeAsync(string accessToken, string capeId)
        {
            var req = new HttpRequestMessage(
                string.IsNullOrEmpty(capeId) ? HttpMethod.Delete : HttpMethod.Put,
                ProfileApi + "/capes/active");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            if (!string.IsNullOrEmpty(capeId))
                req.Content = new StringContent(new JObject { ["capeId"] = capeId }.ToString(Newtonsoft.Json.Formatting.None),
                    System.Text.Encoding.UTF8, "application/json");
            var resp = await _http.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                throw new InvalidOperationException("设置官方披风失败：" + Trunc(body));
            }
            return true;
        }

        private static string ParseUploadError(System.Net.HttpStatusCode code, string body)
        {
            if (code == System.Net.HttpStatusCode.Unauthorized)
                return "正版令牌已过期，请到账户页重新登录正版账号后再上传皮肤。";
            if (code == System.Net.HttpStatusCode.Forbidden)
                return "官方拒绝上传（令牌无权限或客户端 ID 未过白名单），请重新登录正版后再试。";
            return "官方返回错误 " + (int)code + "：" + Trunc(body);
        }

        private static string Trunc(string s) => string.IsNullOrEmpty(s) ? "" : (s.Length > 200 ? s.Substring(0, 200) + "..." : s);
    }
}
