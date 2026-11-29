using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace CraftGate.Helpers
{
    /// <summary>
    /// Windows Vista/11 现代文件夹选择器（大的、地址栏那种），不是老式树形 FolderBrowserDialog。
    /// 通过 COM IFileDialog + FOS_PICKFOLDERS 实现。
    /// </summary>
    public static class ModernFolderDialog
    {
        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise(IntPtr pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
            void AddPlace(IShellItem psi, int fdap);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr pFilter);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string ppszDisplayName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, int hint, out int piOrder);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string pszPath, IntPtr pbc, ref Guid riid, out IShellItem ppv);

        [DllImport("shell32.dll")]
        private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IFileDialog ppv);

        private const uint FOS_PICKFOLDERS = 0x20;
        private const uint FOS_FORCEFILESYSTEM = 0x40;
        private const uint SIGDN_FILESYSPATH = 0x80058000;

        /// <summary>弹出现代文件夹选择器，返回选择的路径；用户取消返回 null</summary>
        public static string ShowDialog(string title, string defaultPath)
        {
            IFileDialog dialog = null;
            try
            {
                Guid clsid = new Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7"); // FileOpenDialog
                Guid iid = new Guid("42f85136-db7e-439c-85f1-e4075d135fc8");   // IFileDialog
                int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out dialog);
                if (hr != 0 || dialog == null) return null;

                dialog.SetOptions(FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM);
                if (!string.IsNullOrEmpty(title)) dialog.SetTitle(title);
                if (!string.IsNullOrEmpty(defaultPath) && System.IO.Directory.Exists(defaultPath))
                {
                    Guid shellItemIid = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
                    IShellItem item = null;
                    if (SHCreateItemFromParsingName(defaultPath, IntPtr.Zero, ref shellItemIid, out item) == 0 && item != null)
                    {
                        try { dialog.SetFolder(item); } catch { }
                    }
                }

                IntPtr hwnd = IntPtr.Zero;
                if (Application.Current != null && Application.Current.MainWindow != null)
                    hwnd = new WindowInteropHelper(Application.Current.MainWindow).Handle;

                if (dialog.Show(hwnd) != 0) return null; // 用户取消

                IShellItem result = null;
                dialog.GetResult(out result);
                if (result == null) return null;
                string path;
                result.GetDisplayName(SIGDN_FILESYSPATH, out path);
                return path;
            }
            catch { return null; }
            finally
            {
                if (dialog != null) Marshal.ReleaseComObject(dialog);
            }
        }
    }
}
