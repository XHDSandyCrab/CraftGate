using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace CraftGate.Helpers
{
    /// <summary>
    /// 用 Win32 API 裁剪 WebView2 原生子窗口的可见区域：
    /// 让 Chromium 认为窗口仍可见(继续WebGL渲染)，但用户看不到那块黑色区域。
    /// </summary>
    public static class WebView2HwndHelper
    {
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("user32.dll")] private static extern int GetWindowRect(IntPtr hWnd, out RECT rect);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private static readonly List<IntPtr> _cropped = new List<IntPtr>();

        /// <summary>在窗口 Loaded 后调用：找到所有 WebView2 子窗口并裁剪为1x1。</summary>
        public static void CropWebView2(Window window)
        {
            try
            {
                IntPtr mainHwnd = new WindowInteropHelper(window).Handle;
                var found = new List<IntPtr>();
                EnumChildWindows(mainHwnd, (hWnd, _) =>
                {
                    var sb = new StringBuilder(256);
                    GetClassName(hWnd, sb, sb.Capacity);
                    string cls = sb.ToString();
                    // WebView2/Chromium 渲染窗口类名
                    if (cls.IndexOf("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        cls.IndexOf("WebView", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        found.Add(hWnd);
                    }
                    return true;
                }, IntPtr.Zero);

                foreach (var h in found)
                {
                    // 裁剪到左上角 1x1：窗口仍可见，Chromium 继续渲染，但用户几乎看不到
                    IntPtr rgn = CreateRectRgn(0, 0, 1, 1);
                    SetWindowRgn(h, rgn, true);
                    // 注意：SetWindowRgn 成功后系统接管 rgn 句柄，不要 DeleteObject
                    _cropped.Add(h);
                }
            }
            catch { }
        }
    }
}
