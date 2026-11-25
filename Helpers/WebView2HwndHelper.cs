using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace CraftGate.Helpers
{
    /// <summary>
    /// 用 Win32 layered-window 让 WebView2 原生子窗口"完全透明+鼠标穿透"，
    /// 但窗口尺寸/可见性不变 → Chromium 继续 WebGL 渲染，用户却看不到也点不到。
    /// 关键：不要用 SetWindowRgn 裁剪(会改变有效区域→Chromium暂停渲染)，
    ///       只设 WS_EX_LAYERED + alpha=0，不改变渲染 surface。
    /// </summary>
    public static class WebView2HwndHelper
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const byte LWA_ALPHA = 0x02;

        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        private static readonly List<IntPtr> _handled = new List<IntPtr>();

        /// <summary>在 WebView2 初始化完成后调用：找到 Chromium 子窗口并透明化+穿透。</summary>
        public static int Hide(Window window)
        {
            int count = 0;
            try
            {
                IntPtr mainHwnd = new WindowInteropHelper(window).Handle;
                var found = new List<IntPtr>();
                EnumChildWindows(mainHwnd, (hWnd, _) =>
                {
                    var sb = new StringBuilder(256);
                    GetClassName(hWnd, sb, sb.Capacity);
                    string cls = sb.ToString();
                    if (cls.IndexOf("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase) >= 0)
                        found.Add(hWnd);
                    return true;
                }, IntPtr.Zero);

                foreach (var h in found)
                {
                    if (_handled.Contains(h)) continue;
                    int ex = GetWindowLong(h, GWL_EXSTYLE);
                    SetWindowLong(h, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TRANSPARENT);
                    SetLayeredWindowAttributes(h, 0, 0, LWA_ALPHA); // alpha=0 完全透明
                    _handled.Add(h);
                    count++;
                }
            }
            catch { }
            return count;
        }
    }
}
