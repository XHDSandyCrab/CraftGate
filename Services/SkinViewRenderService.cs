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

namespace CraftGate.Services
{
    /// <summary>
    /// 基于 skinview3d(Three.js) 的皮肤/披风/鞘翅渲染服务。
    /// 单 WebView2 实例 = 单 WebGL 上下文，避免多实例内存爆炸；
    /// 渲染请求串行入队处理（渲染个数同步），渲染完导出 PNG 快照缓存。
    /// </summary>
    public static class SkinViewRenderService
    {
        private static WebView2 _webView;
        private static bool _initialized;
        private static readonly SemaphoreSlim _renderLock = new SemaphoreSlim(1, 1);
        private static TaskCompletionSource<bool> _renderSignal;
        private static string _webAssetsDir;

        // 快照缓存：key = skin路径|cape路径|mode
        private static readonly ConcurrentDictionary<string, BitmapImage> _cache =
            new ConcurrentDictionary<string, BitmapImage>();

        /// <summary>在 UI 线程初始化 WebView2 渲染引擎（用 MainWindow 里的宿主控件）。
        /// 注意：WebView2 必须保持在主窗口内且可见(100x100)，移出屏幕/缩到1x1都会让
        /// Chromium 暂停 WebGL 渲染导致快照失败。左上角小块由深色HTML背景减轻视觉冲击。</summary>
        public static async Task InitAsync(WebView2 webView)
        {
            if (_initialized) return;
            try
            {
                Application.Current.Dispatcher.VerifyAccess();

                _webAssetsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WebAssets");
                Directory.CreateDirectory(_webAssetsDir);

                // 确保 bundle 和 html 存在（开发目录没有就拷贝）
                CopyResourceIfMissing("skinview3d.bundle.js");
                CopyResourceIfMissing("skinview.html");

                _webView = webView;
                if (_webView == null) { Log("Init失败：webView=null"); return; }

                var userData = Path.Combine(PathManager.ConfigDir, "WebView2");
                Directory.CreateDirectory(userData);
                var env = await CoreWebView2Environment.CreateAsync(null, userData);
                await _webView.EnsureCoreWebView2Async(env);

                // 虚拟路径映射，让 HTML 能离线加载 bundle.js
                _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "craftgate.local", _webAssetsDir, CoreWebView2HostResourceAccessKind.Allow);

                _webView.CoreWebView2.WebMessageReceived += (s, e) =>
                {
                    string msg = e.WebMessageAsJson?.Trim('"') ?? "";
                    if (msg == "rendered" || msg.StartsWith("error:"))
                    {
                        var tcs = _renderSignal;
                        if (tcs != null && !tcs.Task.IsCompleted) tcs.TrySetResult(true);
                    }
                };

                _webView.Source = new Uri("https://craftgate.local/skinview.html");
                _webView.NavigationCompleted += async (s, e) =>
                {
                    if (!e.IsSuccess) return;
                    var initResult = await _webView.ExecuteScriptAsync("window.init()");
                    Log("window.init() => " + initResult);
                };

                _initialized = true;
                Log("初始化成功");
            }
            catch (Exception ex)
            {
                Log("初始化失败: " + ex.Message);
                System.Diagnostics.Debug.WriteLine("skinview3d 渲染服务初始化失败: " + ex.Message);
                _initialized = false;
            }
        }

        private static void Log(string msg)
        {
            try
            {
                string p = Path.Combine(Path.GetTempPath(), "CraftGate_skinview.log");
                File.AppendAllText(p, $"{DateTime.Now:HH:mm:ss} {msg}\n");
            }
            catch { }
        }

        private static void CopyResourceIfMissing(string fileName)
        {
            // 资源文件随源码放 WebAssets 目录；发布时由 csproj 复制到输出目录
            string dest = Path.Combine(_webAssetsDir, fileName);
            if (File.Exists(dest)) return;
            // 从 exe 目录下的 WebAssets 找（发布时已复制）
            string src = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WebAssets", fileName);
            if (File.Exists(src) && !string.Equals(src, dest, StringComparison.OrdinalIgnoreCase))
                File.Copy(src, dest, true);
        }

        /// <summary>
        /// 渲染皮肤+背部装备，返回 PNG 快照。mode: cape / elytra。
        /// 串行处理 + 缓存，线程安全。
        /// </summary>
        public static async Task<BitmapImage> RenderAsync(string skinPath, string capePath, string mode)
        {
            string key = $"{skinPath}|{capePath}|{mode}";
            if (_cache.TryGetValue(key, out var cached)) return cached;

            if (!_initialized || _webView == null) return null;
            await _renderLock.WaitAsync();
            try
            {
                if (_cache.TryGetValue(key, out cached)) return cached;

                string skinUrl = ToDataUrl(skinPath);
                string capeUrl = ToDataUrl(capePath);
                if (skinUrl == null && capeUrl == null) return null;

                _renderSignal = new TaskCompletionSource<bool>();
                string js = $"window.setModel({JsStr(skinUrl)}, {JsStr(capeUrl)}, {JsStr(mode)}); window.setBack(true);";
                await _webView.ExecuteScriptAsync(js);

                // 等待渲染完成信号（最多 3 秒）
                var timeout = Task.Delay(3000);
                await Task.WhenAny(_renderSignal.Task, timeout);

                string dataUrl = await _webView.ExecuteScriptAsync("window.snapshot()");
                Log("snapshot => " + (dataUrl?.Length ?? 0) + " chars");
                if (string.IsNullOrEmpty(dataUrl) || dataUrl == "null") return null;
                // ExecuteScriptAsync 返回的是 JSON 字符串（带引号）
                dataUrl = dataUrl.Trim().Trim('"').Replace("\\/", "/");
                if (!dataUrl.StartsWith("data:image/png;base64,")) return null;

                string base64 = dataUrl.Substring("data:image/png;base64,".Length);
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.StreamSource = new MemoryStream(Convert.FromBase64String(base64));
                img.EndInit();
                img.Freeze();
                _cache[key] = img;
                return img;
            }
            catch (Exception ex)
            {
                Log("渲染失败: " + ex.Message);
                System.Diagnostics.Debug.WriteLine("skinview3d 渲染失败: " + ex.Message);
                return null;
            }
            finally { _renderLock.Release(); }
        }

        /// <summary>
        /// 批量渲染：一次调用渲染多张，皮肤只加载一次，避免逐张 C#↔JS 往返（大幅提升速度）。
        /// 返回 key(dataUrl) → BitmapImage 的字典。
        /// </summary>
        public static async Task RenderBatchAsync(IReadOnlyList<(string key, string skinPath, string capePath, string mode)> items)
        {
            if (!_initialized || _webView == null || items == null || items.Count == 0) return;
            await _renderLock.WaitAsync();
            try
            {
                // 构造 JS 数组字面量（base64 较长，但一次传完比多次往返快很多）
                var sb = new System.Text.StringBuilder("[");
                foreach (var it in items)
                {
                    if (_cache.ContainsKey(it.key)) continue;
                    string skinUrl = ToDataUrl(it.skinPath) ?? "";
                    string capeUrl = ToDataUrl(it.capePath) ?? "";
                    sb.Append("{skin:").Append(JsStr(skinUrl))
                      .Append(",cape:").Append(JsStr(capeUrl))
                      .Append(",mode:").Append(JsStr(it.mode ?? "none")).Append("},");
                }
                sb.Append("]");
                string json = await _webView.ExecuteScriptAsync($"window.renderBatch({sb})");
                if (string.IsNullOrEmpty(json) || json == "null") return;
                json = json.Trim().Trim('"').Replace("\\\"", "\"").Replace("\\/", "/");

                // 解析返回数组（简单拆分 data:image/png;base64, 段）
                var parts = System.Text.RegularExpressions.Regex.Split(json, "data:image/png;base64,");
                var images = new System.Collections.Generic.List<string>();
                for (int i = 1; i < parts.Length; i++)
                {
                    string b64 = parts[i].Split('"')[0].Split('\\')[0];
                    images.Add(b64);
                }
                int idx = 0;
                foreach (var it in items)
                {
                    if (_cache.ContainsKey(it.key) || idx >= images.Count) continue;
                    try
                    {
                        var img = new BitmapImage();
                        img.BeginInit();
                        img.CacheOption = BitmapCacheOption.OnLoad;
                        img.StreamSource = new MemoryStream(Convert.FromBase64String(images[idx++]));
                        img.EndInit();
                        img.Freeze();
                        _cache[it.key] = img;
                    }
                    catch { idx++; }
                }
                Log("批量渲染完成: " + images.Count + " 张");
            }
            catch (Exception ex) { Log("批量渲染失败: " + ex.Message); }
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

        /// <summary>取缓存的快照。</summary>
        public static bool TryGet(string key, out BitmapImage img) => _cache.TryGetValue(key, out img);

        /// <summary>清空快照缓存（换了皮肤/披风时调用）。</summary>
        public static void ClearCache() => _cache.Clear();
    }
}
