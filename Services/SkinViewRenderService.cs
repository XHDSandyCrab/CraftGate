using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;

namespace CraftGate.Services
{
    /// <summary>
    /// 基于 skinview3d(Three.js) 的皮肤/披风/鞘翅渲染服务。
    /// 单 WebView2 = 单 WebGL 上下文；渲染请求串行入队；结果通过 postMessage+requestId 回传。
    /// 注意：WebView2 1.0.3719 的 ExecuteScriptAsync 不支持 await Promise(async 函数返回 {})，
    ///       所以渲染结果必须走 WebMessage 回调。
    /// </summary>
    public static class SkinViewRenderService
    {
        private static WebView2 _webView;
        private static bool _initialized;
        private static readonly SemaphoreSlim _renderLock = new SemaphoreSlim(1, 1);
        private static readonly ConcurrentDictionary<int, TaskCompletionSource<List<string>>> _pending =
            new ConcurrentDictionary<int, TaskCompletionSource<List<string>>>();
        private static int _nextRequestId = 1;
        private static string _webAssetsDir;

        private static readonly ConcurrentDictionary<string, BitmapImage> _cache =
            new ConcurrentDictionary<string, BitmapImage>();

        public static async Task InitAsync(WebView2 webView)
        {
            if (_initialized) return;
            try
            {
                Application.Current.Dispatcher.VerifyAccess();
                _webAssetsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WebAssets");
                Directory.CreateDirectory(_webAssetsDir);
                CopyResourceIfMissing("skinview3d.bundle.js");
                CopyResourceIfMissing("skinview.html");

                _webView = webView;
                if (_webView == null) { Log("Init失败：webView=null"); return; }

                var userData = Path.Combine(PathManager.ConfigDir, "WebView2");
                Directory.CreateDirectory(userData);
                // 【GPU硬件加速】皮肤/披风/鞘翅的WebGL渲染全部走这里。
                // 只开温和参数：不强制 --use-angle（那会让部分机器渲染异常），
                // enable-gpu + ignore-gpu-blocklist 确保GPU生效、老显卡不被Chromium黑名单禁用。
                var options = new CoreWebView2EnvironmentOptions
                {
                    AdditionalBrowserArguments = "--enable-gpu --ignore-gpu-blocklist --enable-webgl --disable-gpu-sandbox"
                };
                var env = await CoreWebView2Environment.CreateAsync(null, userData, options);
                await _webView.EnsureCoreWebView2Async(env);

                _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "craftgate.local", _webAssetsDir, CoreWebView2HostResourceAccessKind.Allow);

                // 统一消息处理：渲染结果带 id 回传，唤醒对应等待者
                _webView.CoreWebView2.WebMessageReceived += (s, e) =>
                {
                    try
                    {
                        string msg = e.WebMessageAsJson;
                        if (string.IsNullOrEmpty(msg)) return;
                        // 简单消息：ready / rendered / error:xxx
                        if (msg == "\"ready\"" || msg == "\"rendered\"" || msg.StartsWith("\"error:"))
                        {
                            Log("webmsg: " + msg);
                            return;
                        }
                        // 渲染结果：msg可能被JSON二次编码("{\"id\":...}")，先解成字符串再解析对象
                        string inner = msg;
                        if (msg.TrimStart().StartsWith("\""))
                        {
                            try { inner = JsonConvert.DeserializeObject<string>(msg); } catch { }
                        }
                        var obj = JsonConvert.DeserializeObject<RenderResult>(inner);
                        if (obj == null) return;
                        if (_pending.TryRemove(obj.id, out var tcs))
                            tcs.TrySetResult(obj.images ?? new List<string>());
                    }
                    catch (Exception ex) { Log("消息解析失败: " + ex.Message); }
                };

                _webView.Source = new Uri("https://craftgate.local/skinview.html");
                _webView.NavigationCompleted += async (s, e) =>
                {
                    if (!e.IsSuccess) return;
                    await _webView.ExecuteScriptAsync("window.init()");
                };

                _initialized = true;
                Log("初始化成功");

                // 延迟：等Chromium子窗口创建后透明化(WS_EX_LAYERED alpha=0)，并自检
                _ = Task.Run(async () =>
                {
                    await Task.Delay(2500);
                    await RunOnUI(() =>
                    {
                        int n = CraftGate.Helpers.WebView2HwndHelper.Hide(Application.Current.MainWindow);
                        Log("HWND透明化: " + n + " 个窗口");
                    });
                    // 自检：渲染一张真实图，确认透明化后WebGL仍工作
                    string t = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "skins", "Steve.png");
                    var img = await RenderInternalAsync(null, t, "none");
                    Log("透明化后自检: " + (img != null ? "OK" : "失败"));
                });
            }
            catch (Exception ex)
            {
                Log("初始化失败: " + ex.Message);
                _initialized = false;
            }
        }

        private class RenderResult { public int id { get; set; } public List<string> images { get; set; } }

        private static async Task RunOnUI(Action a)
        {
            if (Application.Current.Dispatcher.CheckAccess()) a();
            else await Application.Current.Dispatcher.InvokeAsync(a);
        }

        private static void Log(string msg)
        {
            try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "CraftGate_skinview.log"), $"{DateTime.Now:HH:mm:ss} {msg}\n"); }
            catch { }
        }

        private static void CopyResourceIfMissing(string fileName)
        {
            string dest = Path.Combine(_webAssetsDir, fileName);
            if (File.Exists(dest)) return;
            string src = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WebAssets", fileName);
            if (File.Exists(src) && !string.Equals(src, dest, StringComparison.OrdinalIgnoreCase))
                File.Copy(src, dest, true);
        }

        /// <summary>单张渲染（供外部/自检用）。</summary>
        public static async Task<BitmapImage> RenderAsync(string skinPath, string capePath, string mode)
            => await RenderInternalAsync(skinPath, capePath, mode);

        private static async Task<BitmapImage> RenderInternalAsync(string skinPath, string capePath, string mode)
        {
            string key = $"{skinPath}|{capePath}|{mode}";
            if (_cache.TryGetValue(key, out var cached)) return cached;
            var list = await RenderBatchInternalAsync(new[] { (key, skinPath, capePath, mode) });
            return list.Count > 0 ? list[0] : null;
        }

        /// <summary>
        /// 批量渲染：一次 JS 调用渲染多张，皮肤只load一次。结果走 WebMessage 回传（requestId 匹配）。
        /// </summary>
        public static async Task RenderBatchAsync(IReadOnlyList<(string key, string skinPath, string capePath, string mode)> items)
            => await RenderBatchInternalAsync(items);

        private static async Task<List<BitmapImage>> RenderBatchInternalAsync(
            IReadOnlyList<(string key, string skinPath, string capePath, string mode)> items)
        {
            var resultImages = new List<BitmapImage>();
            if (!_initialized || _webView == null || items == null || items.Count == 0) return resultImages;

            await _renderLock.WaitAsync();
            try
            {
                // 过滤已缓存
                var jobs = new List<(string key, string skin, string cape, string mode)>();
                foreach (var it in items)
                    if (!_cache.ContainsKey(it.key)) jobs.Add(it);
                if (jobs.Count == 0) return resultImages;

                int id = Interlocked.Increment(ref _nextRequestId);
                var tcs = new TaskCompletionSource<List<string>>();
                _pending[id] = tcs;

                var sb = new System.Text.StringBuilder("[");
                foreach (var it in jobs)
                {
                    string skinUrl = ToDataUrl(it.skin) ?? "";
                    string capeUrl = ToDataUrl(it.cape) ?? "";
                    sb.Append("{skin:").Append(JsStr(skinUrl))
                      .Append(",cape:").Append(JsStr(capeUrl))
                      .Append(",mode:").Append(JsStr(it.mode ?? "none")).Append("},");
                }
                sb.Append("]");

                await RunOnUI(() => _webView.ExecuteScriptAsync($"window.renderBatch({id},{sb})"));

                // 等待渲染结果（最多 15 秒，批量慢一些）
                var timeout = Task.Delay(15000);
                var done = await Task.WhenAny(tcs.Task, timeout) == tcs.Task;
                if (!done) { Log("批量渲染超时"); _pending.TryRemove(id, out _); return resultImages; }

                var dataUrls = await tcs.Task;
                Log("批量渲染返回: " + dataUrls.Count + " 张");

                int idx = 0;
                foreach (var it in jobs)
                {
                    if (idx >= dataUrls.Count) break;
                    string du = dataUrls[idx++];
                    if (string.IsNullOrEmpty(du) || !du.StartsWith("data:image/png;base64,")) continue;
                    try
                    {
                        string b64 = du.Substring("data:image/png;base64,".Length);
                        var img = new BitmapImage();
                        img.BeginInit();
                        img.CacheOption = BitmapCacheOption.OnLoad;
                        img.StreamSource = new MemoryStream(Convert.FromBase64String(b64));
                        img.EndInit();
                        img.Freeze();
                        _cache[it.key] = img;
                        resultImages.Add(img);
                    }
                    catch { }
                }
            }
            catch (Exception ex) { Log("批量渲染失败: " + ex.Message); }
            finally { _renderLock.Release(); }
            return resultImages;
        }

        /// <summary>渲染一帧官方Idle动画（frame=0..frameCount-1），供选中卡片轮播。结果走WebMessage回传。</summary>
        public static async Task<BitmapImage> RenderAnimFrameAsync(string skinPath, string capePath, string mode, int frame, int frameCount = 16)
        {
            if (!_initialized || _webView == null) return null;
            await _renderLock.WaitAsync();
            try
            {
                int id = Interlocked.Increment(ref _nextRequestId);
                var tcs = new TaskCompletionSource<List<string>>();
                _pending[id] = tcs;
                string skinUrl = ToDataUrl(skinPath) ?? "";
                string capeUrl = ToDataUrl(capePath) ?? "";
                await RunOnUI(() => _webView.ExecuteScriptAsync(
                    $"window.renderAnimFrame({id},{JsStr(skinUrl)},{JsStr(capeUrl)},{JsStr(mode ?? "none")},{frame},{frameCount})"));
                var timeout = Task.Delay(8000);
                if (await Task.WhenAny(tcs.Task, timeout) != tcs.Task) { _pending.TryRemove(id, out _); return null; }
                var urls = await tcs.Task;
                if (urls.Count == 0 || string.IsNullOrEmpty(urls[0])) { Log("动画帧" + frame + ": 空"); return null; }
                string du = urls[0];
                if (!du.StartsWith("data:image/png;base64,")) return null;
                string b64 = du.Substring("data:image/png;base64,".Length);
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.StreamSource = new MemoryStream(Convert.FromBase64String(b64));
                img.EndInit();
                img.Freeze();
                return img;
            }
            catch (Exception ex) { Log("动画帧渲染失败: " + ex.Message); return null; }
            finally { _renderLock.Release(); }
        }

        private static string ToDataUrl(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                string mime = path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                              path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : "image/png";
                return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
            }
            catch { return null; }
        }

        private static string JsStr(string s)
        {
            if (s == null) return "null";
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        public static bool TryGet(string key, out BitmapImage img) => _cache.TryGetValue(key, out img);
        public static void ClearCache() => _cache.Clear();
    }
}
