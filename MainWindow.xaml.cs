using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Shell;
using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using CraftGate.Views;
using CraftGate.Services;
using CraftGate.Helpers;

namespace CraftGate
{
    public partial class MainWindow : Window
    {
        private LaunchView _launchView;
        private DownloadListView _downloadListView;
        private DownloadDetailView _downloadDetailView;
        private ResourceDownloadView _resourceDownloadView;
        private AccountView _accountView;
        private AccountEditView _accountEditView;
        private LaunchConfigView _launchConfigView;
        private AboutView _aboutView;
        private ManageView _manageView;
        private ViewModels.AccountViewModel _accountVm;
        private SettingsView _settingsView;
        private ToastNotification _currentToast;
        // morph 打开时记录通知位置，关闭时直接用它（通知可能已被移除，不能再 TransformToVisual）
        private Point _morphToastCenter;
        private double _morphToastWidth = 340;
        private double _morphToastHeight = 72;

        // 导航栏折叠/展开 + 滑动指示器（2026-12-04）
        private bool _navExpanded = false;         // 2026-12-05：默认收起（窄图标条，文字永久隐藏）
        private string _navCurrentTag = "launch";  // 当前选中项
        private bool _navAnimating;                // 折叠态切换动画进行中
        private bool _navIndicatorReady;           // 指示器是否已定位过
        private System.Windows.Threading.DispatcherTimer _navResizeTimer; // 侧栏收拢/展开缓入缓出
        private double _navResizeFrom, _navResizeTo, _navResizeProgress;

        // 背景材质相关：是否处于图片背景模式
        private bool _isImageMode;
        private Brush _originalCardBrush;
        private Brush _originalCardBorderBrush;

        public MainWindow()
        {
            InitializeComponent();

            // 全局可见性服务：窗口不可见（最小化/失焦/切到别的应用）时，
            // 各后台模块自动暂停定时器、渲染动画与网络拉取，省 CPU / 省流量。
            VisibilityService.Initialize(this);

            Loaded += async (_, __) =>
            {
                // 默认收起：启动时文字必须隐藏（XAML里Opacity默认1，不设会闪一下文字溢出窄栏）
                if (!_navExpanded)
                    foreach (var tb in new[] { NavTextLaunch, NavTextManage, NavTextDownload, NavTextResource, NavTextAccount, NavTextSettings, NavTextAbout })
                    { tb.Opacity = 0; tb.Width = 0; tb.Margin = new Thickness(0); }

                ShowPage("launch");
                // 导航栏高亮框首次定位（此时布局已完成，ActualWidth有效）
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _navIndicatorReady = true;
                    var first = FindNavRadio(_navCurrentTag);
                    if (first != null) PositionNavIndicator(first, false);
                    // 悬浮框事件：和选中框同尺寸/圆角，灰色半透明
                    foreach (var rb in FindNavRadios())
                    {
                        rb.MouseEnter += NavItem_MouseEnter;
                        rb.MouseLeave += NavItem_MouseLeave;
                    }
                }), System.Windows.Threading.DispatcherPriority.Loaded);
                // 初始化 skinview3d 渲染引擎（隐藏 WebView2，供披风/鞘翅卡片生成快照）
                _ = CraftGate.Services.SkinViewRenderService.InitAsync(SkinViewWebView);
                // 更新模式：Auto/NotifyOnly/ForceOnly/Paused；手动检查始终可用。
                string updateMode = CraftGate.Services.ConfigManager.Settings.UpdateMode ?? "Auto";
                // 兼容旧配置：没设过UpdateMode时按旧AutoUpdate/PauseUpdate换算
                if (string.IsNullOrEmpty(CraftGate.Services.ConfigManager.Settings.UpdateMode))
                    updateMode = CraftGate.Services.ConfigManager.Settings.PauseUpdate ? "Paused"
                               : (CraftGate.Services.ConfigManager.Settings.AutoUpdate ? "Auto" : "NotifyOnly");
                if (updateMode != "Paused")
                {
                    var autoCheckTask = System.Threading.Tasks.Task.Run(async () =>
                    {
                        await System.Threading.Tasks.Task.Delay(3000); // 延迟3秒，避开启动高峰
                        var r = await CraftGate.Services.UpdateService.CheckAsync();
                        // 失败/无更新：完全静默，不弹任何错误通知
                        if (r.Success && r.HasUpdate)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                if (updateMode == "NotifyOnly")
                                {
                                    // 仅通知：Toast 提示，不弹更新窗
                                    ShowToast("发现新版本", $"v{r.LatestVersion} 已发布，可到设置页手动更新");
                                }
                                else if (updateMode == "ForceOnly" && !r.IsMandatory)
                                {
                                    // 仅强制时更新：非强制版本静默忽略
                                }
                                else
                                    ShowUpdateDialog(r); // Auto 或 强制更新
                            });
                        }
                    });
                }
            };

            // 窗口句柄创建后：
            // ① 设置 DWM 外观（深色边框 + Win11 圆角）；
            // ② 接管 WM_GETMINMAXINFO，使最大化时停在工作区、露出任务栏；
            // ③ 窗口动画改由 XAML 上的 FluentWpfCore:DwmAnimation.EnableDwmAnimation 接管——
            //    它内部协调了"去原生标题栏 + 保留系统动画"，替代了原来手写的
            //    RestoreWindowAnimations（后者加回 WS_CAPTION 会导致双标题栏重影）。
            // 注意：不要再调用 RestoreWindowAnimations，避免两套逻辑重复操作样式位。
            SourceInitialized += (_, __) =>
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                WindowChromeHelper.ApplyAppearance(hwnd);
                WindowChromeHelper.ApplyMaximizeBounds(hwnd);

                // 窗口动画：改用代码调用而非 XAML 附加属性。
                // XAML 上的 fluent:DwmAnimation.EnableDwmAnimation 在模板加载阶段执行，
                // 内部动画会碰到冻结对象，抛"无法对不可变对象(0),(1)进行动画处理"。
                // 放到这里（句柄已创建、窗口已初始化）调用，避开 XAML 解析阶段。
                try
                {
                    FluentWpfCore.AttachedProperties.DwmAnimation.EnableDwmAnimationHwnd(hwnd, ResizeMode);
                }
                catch { /* 动画启用失败不影响窗口主体功能 */ }

                // 启动时应用已保存的背景材质；不弹失败通知（避免一开程序就报错扰民）
                ApplyBackgroundMaterial(ConfigManager.Settings.BackgroundMaterial, silent: true);
            };

            DownloadCenter.OnBackRequested += () =>
            {
                var sb = new Storyboard();
                var scaleX = new DoubleAnimation(1, 0.1, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                var scaleY = new DoubleAnimation(1, 0.1, TimeSpan.FromMilliseconds(300)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300));

                Storyboard.SetTarget(scaleX, DownloadCenter);
                Storyboard.SetTargetProperty(scaleX, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.ScaleX)"));
                Storyboard.SetTarget(scaleY, DownloadCenter);
                Storyboard.SetTargetProperty(scaleY, new PropertyPath("(UIElement.RenderTransform).(ScaleTransform.ScaleY)"));
                Storyboard.SetTarget(fade, DownloadCenter);
                Storyboard.SetTargetProperty(fade, new PropertyPath("Opacity"));

                sb.Children.Add(scaleX);
                sb.Children.Add(scaleY);
                sb.Children.Add(fade);
                sb.Completed += (s, e) => DownloadCenter.Visibility = Visibility.Collapsed;
                sb.Begin();
            };
        }

        // ================== 窗口背景材质 ==================
        /// <summary>
        /// 应用窗口背景材质。material: None / Mica / Acrylic / MicaAlt / Image。
        /// silent=true 时不弹失败通知（用于启动时静默恢复）。
        /// </summary>
        public bool ApplyBackgroundMaterial(string material, bool silent = false)
        {
            if (string.IsNullOrEmpty(material)) material = "None";

            // 非"原始"材质需要让内容区透明，否则不透明背景会完全盖住材质/图片
            bool translucent = material != "None";
            _isImageMode = material == "Image";

            // 【2026-12-05 17:15 回归】壁纸模糊层不再铺满窗口——选亚克力等材质时不该出现壁纸图片，
            // 恢复之前的样式：图片材质才显示清晰壁纸，其它材质走 DWM 系统材质。
            BlurBackground.Visibility = Visibility.Collapsed;

            // 图片背景走 WPF 层，与 DWM 系统材质互斥
            if (material == "Image")
            {
                ImageBackground.Visibility = Visibility.Visible;
                LoadBackgroundImage(ConfigManager.Settings.BackgroundImagePath);
                SetContentTransparency(translucent, _isImageMode);
                WindowMaterialHelper.Apply(this, WindowMaterialHelper.DWMSBT_NONE, ConfigManager.Settings.IsDarkMode);
                return true;
            }

            ImageBackground.Visibility = Visibility.Collapsed;
            ImageBackground.Background = null;
            SetContentTransparency(translucent, _isImageMode);

            int backdrop;
            switch (material)
            {
                case "Mica": backdrop = WindowMaterialHelper.DWMSBT_MICA; break;
                case "Acrylic": backdrop = WindowMaterialHelper.DWMSBT_ACRYLIC; break;
                case "MicaAlt": backdrop = WindowMaterialHelper.DWMSBT_MICA_ALT; break;
                case "None":
                default: backdrop = WindowMaterialHelper.DWMSBT_NONE; break;
            }
            if (backdrop == WindowMaterialHelper.DWMSBT_NONE)
            {
                bool ok = WindowMaterialHelper.Apply(this, backdrop, ConfigManager.Settings.IsDarkMode);
                if (!ok && !silent) ShowToastUnsupported("系统不支持设置窗口背景材质");
                return ok;
            }
            bool applied = WindowMaterialHelper.Apply(this, backdrop, ConfigManager.Settings.IsDarkMode);
            if (!applied && !silent)
            {
                ShowToastUnsupported("当前系统不支持该背景材质（需 Windows 11 22H2 及以上）");
                WindowMaterialHelper.Apply(this, WindowMaterialHelper.DWMSBT_NONE, ConfigManager.Settings.IsDarkMode);
            }
            return applied;
        }

        /// <summary>
        /// 切换内容区背景：
        /// - 系统材质（云母/亚克力/毛玻璃）：导航与主内容都设为 Transparent，让 DWM 材质透出；
        /// - 图片模式：只有主内容区透明以显示图片，侧边栏保留原来的不透明深色（避免太透）；
        /// - 原始：都恢复为不透明深色。
        /// 各卡片自带背景，文字可读性由卡片保证。
        /// </summary>
        private void SetContentTransparency(bool translucent, bool imageMode = false)
        {
            // 侧边栏：【始终毛玻璃】有壁纸(模糊层可见)时半透明磨砂透出模糊壁纸；
            // 无壁纸时用系统材质透出/原始纯色兜底。与窗口材质无关。
            // 【2026-12-05 17:35修】图片模式壁纸太亮：侧栏加深色遮罩(88%)，不再全透出
            // 【2026-12-17】浅色模式：背景只虚化不加暗色遮罩（壁纸靠 BlurBackground 已虚化）
            bool light = !ConfigManager.Settings.IsDarkMode;
            // 【2026-12-17】浅色：导航底板=半透明白+淡主题色（跟大卡片呼应），透出虚化壁纸
            Color lightNav = Color.FromArgb(0xE0, 0xFF, 0xFA, 0xFC);
            if (imageMode || BlurBackground.Visibility == Visibility.Visible)
            {
                var acc = Application.Current?.Resources.Contains("AccentBrush") == true
                    ? Application.Current.Resources["AccentBrush"] as SolidColorBrush : null;
                if (light && acc != null)
                    lightNav = Color.FromArgb(0xE0,
                        (byte)(0xFF * 0.9 + acc.Color.R * 0.1),
                        (byte)(0xFF * 0.9 + acc.Color.G * 0.1),
                        (byte)(0xFF * 0.9 + acc.Color.B * 0.1));
                LeftNavBorder.Background = light
                    ? new SolidColorBrush(lightNav)
                    : new SolidColorBrush(Color.FromArgb(0xE6, 0x14, 0x15, 0x19));
            }
            else
                LeftNavBorder.Background = translucent
                    ? Brushes.Transparent
                    : (Application.Current?.Resources.Contains("WindowBackgroundBrush") == true
                        ? Application.Current.Resources["WindowBackgroundBrush"] as Brush
                        : new SolidColorBrush(light ? Color.FromRgb(0xF5, 0xF6, 0xF8) : Color.FromRgb(0x1E, 0x20, 0x25)));

            // 主内容区：
            // - 图片模式：半透明遮罩透出壁纸（浅色更透、深色压暗）
            // - 系统材质（云母/亚克力/毛玻璃）：必须透明，否则不透明底色会完全盖住 DWM 材质
            // - 原始模式：用不透明窗口底色（浅色=浅主题色+白，深色=#1E2025）
            // 【2026-12-18 修】之前浅色分支没判 translucent，云母/亚克力也被刷成浅绿实底。
            RightContentBorder.Background = imageMode
                ? (light
                    ? new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF))
                    : new SolidColorBrush(Color.FromArgb(0xC4, 0x1E, 0x20, 0x25)))
                : translucent
                    ? Brushes.Transparent
                    : (Application.Current?.Resources.Contains("WindowBackgroundBrush") == true
                        ? Application.Current.Resources["WindowBackgroundBrush"] as Brush
                        : new SolidColorBrush(light ? Color.FromRgb(0xF5, 0xF6, 0xF8) : Color.FromRgb(0x1E, 0x20, 0x25)));

            // 【2026-12-05】只有导航栏是毛玻璃，其它区域（卡片/主内容）保持原来的样子。
            // 若之前调用过ApplyCardTransparency改过资源，这里恢复原画刷，避免残留半透明。
            ApplyCardTransparency(false);
        }

        /// <summary>
        /// 图片模式下把卡片背景/边框画刷换成半透明（磨砂感），其它模式恢复原画刷。
        /// CardStyle 使用 DynamicResource，因此运行时替换资源即可全局生效。
        /// </summary>
        private void ApplyCardTransparency(bool frost)
        {
            var res = Application.Current.Resources;
            const string bgKey = "CardBackgroundBrush";
            const string borderKey = "CardBorderBrush";

            if (frost)
            {
                if (_originalCardBrush == null)
                {
                    _originalCardBrush = res[bgKey] as Brush;
                    _originalCardBorderBrush = res[borderKey] as Brush;
                }
                res[bgKey] = new SolidColorBrush(Color.FromArgb(0xC4, 0x1E, 0x20, 0x25));   // #1E2025 @77%
                res[borderKey] = new SolidColorBrush(Color.FromArgb(0xB3, 0x2A, 0x2D, 0x34)); // #2A2D34 @70%
            }
            else if (_originalCardBrush != null)
            {
                res[bgKey] = _originalCardBrush;
                res[borderKey] = _originalCardBorderBrush;
                _originalCardBrush = null;
                _originalCardBorderBrush = null;
            }
        }

        private void LoadBackgroundImage(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    ImageBackground.Background = null;
                    return;
                }

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad; // 加载完释放文件锁
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();

                ImageBackground.Background = new ImageBrush
                {
                    ImageSource = bitmap,
                    Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center,
                    AlignmentY = AlignmentY.Center
                };
            }
            catch
            {
                ImageBackground.Background = null;
            }
        }

        /// <summary>
        /// 加载毛玻璃模糊源：壁纸的模糊副本，供导航栏/卡片透出。与窗口材质无关，只要设了壁纸就生效。
        /// </summary>
        private void LoadBlurWallpaper(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    BlurBackground.Background = null;
                    BlurBackground.Visibility = Visibility.Collapsed;
                    return;
                }
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                BlurBackground.Background = new ImageBrush
                {
                    ImageSource = bitmap,
                    Stretch = Stretch.UniformToFill,
                    AlignmentX = AlignmentX.Center,
                    AlignmentY = AlignmentY.Center
                };
                BlurBackground.Visibility = Visibility.Visible;
            }
            catch
            {
                BlurBackground.Background = null;
                BlurBackground.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 弹出"系统不支持"的红色通知。
        /// </summary>
        private void ShowToastUnsupported(string message)
        {
            var toast = new ToastNotification();
            ToastContainer.Children.Add(toast);
            toast.ShowUnsupported(message);
        }

        // ================== 系统原生按钮命令 ==================
        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            // 👇 强制使用 System.Windows 下的 SystemCommands，避免 ControlzEx 冲突
            System.Windows.SystemCommands.MinimizeWindow(this);
        }

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            if (WindowState == WindowState.Maximized)
                System.Windows.SystemCommands.RestoreWindow(this);
            else
                System.Windows.SystemCommands.MaximizeWindow(this);
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            System.Windows.SystemCommands.CloseWindow(this);
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            // 【已移除旧的防重影过渡】原先这里会在状态变化时把内容临时切为不透明，
            // 再用 420ms 定时器恢复，导致每次最大化/还原都"闪回原始材质再变回来"。
            // 现在窗口动画由 FluentWpfCore 的 DwmAnimation 接管，它已协调好标题栏与动画，
            // 不再需要这段补丁——移除后材质在窗口状态变化全程保持稳定。

            // 原生 WindowChrome 最大化时，隐藏的 resize border 会溢出屏幕边缘，
            // 用等量 Margin 把内容收回，避免边缘被裁切。
            Thickness chromeBorder = WindowChrome.GetWindowChrome(this).ResizeBorderThickness;

            if (WindowState == WindowState.Maximized)
            {
                BtnMaximize.Content = "\uE923";
                RootBorder.BorderThickness = new Thickness(0);
                RootGrid.Margin = new Thickness(
                    chromeBorder.Left, chromeBorder.Top, chromeBorder.Right, chromeBorder.Bottom);
            }
            else
            {
                BtnMaximize.Content = "\uE922";
                RootBorder.BorderThickness = new Thickness(1);
                RootGrid.Margin = new Thickness(0);
            }
        }

        // ================== 页面与 Toast 逻辑 ==================
        /// <summary>显示通知。isDownload=true 表示下载类通知，点击可展开详情弹窗；只读通知不响应点击。</summary>
        public void ShowToast(string title, string message, bool isDownload = false)
        {
            if (_currentToast != null) ToastContainer.Children.Remove(_currentToast);
            _currentToast = new ToastNotification();
            _currentToast.IsDownload = isDownload;
            // 只读通知鼠标不变手型，明确告知"不可点开详情"
            ToastContainer.Cursor = isDownload ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;
            ToastContainer.Children.Add(_currentToast);
            _currentToast.Show(title, message);
        }

        public void UpdateToast(double progress, string message) => _currentToast?.UpdateProgress(progress, message);

        /// <summary>显示新版本提示弹窗（自动检查与手动检查共用）。</summary>
        public void ShowUpdateDialog(CraftGate.Services.UpdateService.UpdateResult result)
        {
            UpdatePromptDialog?.Show(result);
        }

        public void ShowToastSuccess(string message)
        {
            if (_currentToast == null)
            {
                _currentToast = new ToastNotification();
                ToastContainer.Children.Add(_currentToast);
                _currentToast.Show("操作成功", message);
            }
            // 成功是终态：即便之前是下载通知，也切成只读，避免点开空详情
            _currentToast.IsDownload = false;
            ToastContainer.Cursor = System.Windows.Input.Cursors.Arrow;
            _currentToast.ShowSuccess(message);
        }

        public void ShowToastError(string message)
        {
            if (_currentToast == null)
            {
                _currentToast = new ToastNotification();
                ToastContainer.Children.Add(_currentToast);
                _currentToast.Show("操作失败", message);
            }
            _currentToast.IsDownload = false;
            ToastContainer.Cursor = System.Windows.Input.Cursors.Arrow;
            _currentToast.ShowError(message);
        }

        public void HideToast()
        {
            bool popupOpen = ToastDetailPopup != null && ToastDetailPopup.IsOpen;
            if (_currentToast != null)
            {
                // 弹窗开着时通知已被形变接管并隐藏，不要再播它的滑出动画
                if (!popupOpen) _currentToast.Hide();
                _currentToast = null;
            }
            // 通知消失时若详情弹窗开着，一并收起
            if (popupOpen) CloseToastDetail();
        }

        // ================== 通知 → 详情弹窗 morph ==================
        private void ToastContainer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            // 只有"下载类"通知才可点开详情；检查更新/成功/失败等只读通知不响应
            if (_currentToast != null && _currentToast.IsDownload && !ToastDetailPopup.IsOpen)
                OpenToastDetail();
        }

        private void OpenToastDetail()
        {
            if (_currentToast == null || ToastDetailPopup.IsOpen) return;

            // 先显示弹窗（透明），才能拿到实际尺寸做坐标换算
            ToastDetailPopup.Visibility = Visibility.Visible;

            // 通知中心点换算到内容区坐标系（ContentRootGrid 一直布局稳定），作为 morph 起点
            Point center = new Point(_currentToast.ActualWidth / 2, _currentToast.ActualHeight / 2);
            Point toastCenter = new Point(ContentRootGrid.ActualWidth - 200, ContentRootGrid.ActualHeight - 60);
            double toastWidth = _currentToast.ActualWidth > 0 ? _currentToast.ActualWidth : 340;
            try
            {
                GeneralTransform transform = _currentToast.TransformToVisual(ContentRootGrid);
                toastCenter = transform.Transform(center);
                // ContentRootGrid 原点在标题栏之上；弹窗在 Grid.Row=1，需减去标题栏高度
                toastCenter.Y -= TitleBar.ActualHeight;
            }
            catch { /* 通知不在可视树时用右下角兜底 */ }

            // 保存 morph 起点，关闭时复用（此时通知可能已被移除）
            _morphToastCenter = toastCenter;
            _morphToastWidth = toastWidth;
            _morphToastHeight = _currentToast.ActualHeight > 0 ? _currentToast.ActualHeight : 72;

            ToastDetailPopup.OpenFrom(toastCenter, toastWidth, _morphToastHeight);

            // 通知本体瞬间消失——视觉上由弹窗从它原位"变形"接管，而不是留下一份变灰的副本
            // 【修复】先取消自动隐藏计时，否则详情打开期间 timer 到点会把通知从视觉树移除，关闭后恢复不出来
            _currentToast.CancelAutoHide();
            _currentToast.Visibility = Visibility.Collapsed;
            _morphToastHidden = _currentToast;
            // 主内容平滑模糊
            AnimateBlur(LeftNavBlur, 0, 6, 380);
            AnimateBlur(ContentBlur, 0, 8, 380);
        }

        // 形变期间被隐藏的通知；弹窗收起动画结束后恢复它
        private ToastNotification _morphToastHidden;

        /// <summary>弹窗收起动画结束时回调：让形变期间隐藏的通知重新出现。</summary>
        public void OnToastDetailClosed()
        {
            if (_morphToastHidden != null)
            {
                _morphToastHidden.Visibility = Visibility.Visible;
                _morphToastHidden.Opacity = 1;
                // 恢复后重新安排收起，避免通知永久挂着（之前取消的计时要重启）
                _morphToastHidden.RestartAutoHide();
                _morphToastHidden = null;
            }
            AnimateBlur(LeftNavBlur, LeftNavBlur.Radius, 0, 300);
            AnimateBlur(ContentBlur, ContentBlur.Radius, 0, 300);
        }

        /// <summary>点击弹窗外 / 程序内部触发：缩回到通知，恢复主内容，通知本体保留。</summary>
        public void CloseToastDetail()
        {
            if (ToastDetailPopup == null || !ToastDetailPopup.IsOpen) return;

            // 用打开时保存的位置，绝不重新 TransformToVisual——通知此时可能已被移除，
            // 与弹窗不再共享上级，调用会抛 InvalidOperationException（用户实测崩溃）。
            ToastDetailPopup.CloseTo(_morphToastCenter, _morphToastWidth, _morphToastHeight);
            // 通知恢复 + 模糊消失在弹窗收起动画结束时由 OnToastDetailClosed 统一处理，
            // 否则通知会在弹窗还没缩回去时就冒出来，破坏"形变连续"的观感。
        }

        private static void AnimateDouble(DependencyObject target, DependencyProperty prop,
                                          double from, double to, int ms)
        {
            var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd
            };
            var sb = new Storyboard();
            sb.Children.Add(anim);
            Storyboard.SetTarget(anim, target);
            Storyboard.SetTargetProperty(anim, new PropertyPath(prop));
            sb.Begin();
        }

        private static void AnimateBlur(BlurEffect blur, double from, double to, int ms)
        {
            var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.HoldEnd
            };
            blur.BeginAnimation(BlurEffect.RadiusProperty, anim);
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (ContentHost == null) return;
            if (DownloadCenter.Visibility == Visibility.Visible)
            {
                DownloadCenter.Visibility = Visibility.Collapsed;
            }
            if (sender is RadioButton rb && rb.Tag is string tag)
            {
                AnimateNavIndicator(tag);
                ShowPage(tag);
            }
        }

        /// <summary>
        /// 展开/折叠按钮：用 DispatcherTimer 逐帧插值，栏宽/按钮宽/文字/高亮框同步缓入缓出。
        /// 【为何不用WPF动画】ColumnDefinition.Width 的 GridLengthAnimation 不可靠（栏收不进去），
        /// 而只直接设值又没动画。timer逐帧设值既有缓入缓出又100%生效。
        /// </summary>
        private void NavExpandBtn_Click(object sender, RoutedEventArgs e)
        {
            _navExpanded = !_navExpanded;

            // 图标切换（展开态显示"收起"，折叠态显示"展开"）
            if (NavExpandIconImg != null)
                NavExpandIconImg.Source = _navExpanded
                    ? (System.Windows.Media.ImageSource)TryFindResource("Icon收起")
                    : (System.Windows.Media.ImageSource)TryFindResource("Icon展开");

            // 记录起止栏宽，启动 timer
            double from = NavColumn.Width.Value;
            double to = _navExpanded ? 200 : 60;
            _navResizeFrom = from;
            _navResizeTo = to;
            _navResizeProgress = 0;

            if (_navResizeTimer == null)
            {
                _navResizeTimer = new System.Windows.Threading.DispatcherTimer();
                _navResizeTimer.Interval = TimeSpan.FromMilliseconds(16);
                _navResizeTimer.Tick += NavResizeTick;
            }
            _navResizeTimer.Start();
        }

        /// <summary>侧栏缩放每一帧：CubicEase缓入缓出，同步更新栏宽/按钮宽/文字/高亮框。</summary>
        /// <summary>
        /// 【2026-12-05 17:15】自动对正：切换/缩放动画结束后，用缓动把高亮框移到当前图标的精确位置。
        /// 之前"歪"的根因：NavResizeTick每帧Canvas.SetLeft设值，但切换页面时AnimateNavIndicator的
        /// BeginAnimation优先级更高，两者打架；结束后框宽卡在展开态大值→横向椭圆。此方法是兜底对正。
        /// </summary>
        private void AlignNavIndicator()
        {
            var target = FindNavRadio(_navCurrentTag);
            if (target == null) return;
            // 等布局彻底稳定后，按最终尺寸精确对正
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Point p = NavPos(target);
                double h = target.ActualHeight > 0 ? target.ActualHeight : 48;
                double w = _navExpanded ? Math.Max(48, target.ActualWidth - 8) : 48;
                double radius = _navExpanded ? 5 : h / 2;
                double left = p.X; // 框左=按钮左：图标在按钮内固定+12，框跟着按钮走即对齐
                // 【2026-12-05 18:05】清除所有残留动画后直接设值——
                // 之前用BeginAnimation对正又挂上新动画，和页面切换动画叠加→框卡歪。
                // 清干净+直接设值=最终态绝对正确。
                NavIndicator.BeginAnimation(FrameworkElement.WidthProperty, null);
                NavIndicator.BeginAnimation(Border.CornerRadiusProperty, null);
                NavIndicator.BeginAnimation(Canvas.LeftProperty, null);
                NavIndicator.BeginAnimation(Canvas.TopProperty, null);
                NavIndicator.BeginAnimation(Border.HeightProperty, null);
                NavHoverIndicator.BeginAnimation(FrameworkElement.WidthProperty, null);
                NavHoverIndicator.BeginAnimation(Border.CornerRadiusProperty, null);
                NavHoverIndicator.BeginAnimation(Canvas.LeftProperty, null);
                NavHoverIndicator.BeginAnimation(Canvas.TopProperty, null);
                NavIndicator.Width = w;
                NavIndicator.CornerRadius = new CornerRadius(radius);
                Canvas.SetLeft(NavIndicator, left);
                Canvas.SetTop(NavIndicator, p.Y);
                NavHoverIndicator.Width = w;
                NavHoverIndicator.Height = h;
                NavHoverIndicator.CornerRadius = new CornerRadius(radius);
                Canvas.SetLeft(NavHoverIndicator, left);
                Canvas.SetTop(NavHoverIndicator, p.Y);
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        /// <summary>当前动画状态下导航按钮的宽度（折叠48↔展开160）。</summary>
        private double btnWidth() => _navExpanded ? 160 : 48;

        private void NavResizeTick(object sender, EventArgs e)
        {
            _navResizeProgress += 16.0 / 320.0; // 320ms
            if (_navResizeProgress >= 1) _navResizeProgress = 1;
            double p = _navResizeProgress;
            // CubicEase EaseInOut
            double eased = p < 0.5 ? 4 * p * p * p : 1 - Math.Pow(-2 * p + 2, 3) / 2;

            double colW = _navResizeFrom + (_navResizeTo - _navResizeFrom) * eased;
            NavColumn.Width = new GridLength(colW, GridUnitType.Pixel);

            // 栏宽200→按钮160/文字可见；栏宽60→按钮48/文字隐藏（按比例插值）
            double t = (colW - 60) / (200 - 60); // 0=折叠 1=展开
            if (t < 0) t = 0; if (t > 1) t = 1;
            double btnW = 48 + 112 * t;
            double canvasW = 60 + 140 * t;
            NavIndicatorCanvas.Width = canvasW;
            foreach (var rb in FindNavRadios()) rb.Width = btnW;
            foreach (var tb in new[] { NavTextLaunch, NavTextManage, NavTextDownload, NavTextResource, NavTextAccount, NavTextSettings, NavTextAbout })
            {
                tb.Opacity = t;
                tb.Width = 28 * t;
                tb.Margin = new Thickness(16 * t, 0, 0, 0);
            }

            // 高亮框跟随：圆角 h/2(圆)↔5px、宽度48↔囊括文字
            var target = FindNavRadio(_navCurrentTag);
            if (target != null)
            {
                Point pp = NavPos(target);
                double h = target.ActualHeight > 0 ? target.ActualHeight : 48;
                double w = 48 + (btnW - 8 - 48) * t;
                double radius = h / 2 + (5 - h / 2) * t;
                NavIndicator.BeginAnimation(FrameworkElement.WidthProperty, null);
                NavIndicator.BeginAnimation(Border.CornerRadiusProperty, null);
                // 【2026-12-05 17:35】悬浮灰框也要清动画：MouseEnter的BeginAnimation优先级高于
                // Canvas.SetLeft，不清的话展开/收回全程灰框跟不上→没对齐。
                NavHoverIndicator.BeginAnimation(FrameworkElement.WidthProperty, null);
                NavHoverIndicator.BeginAnimation(Border.HeightProperty, null);
                NavHoverIndicator.BeginAnimation(Border.CornerRadiusProperty, null);
                NavHoverIndicator.BeginAnimation(Canvas.LeftProperty, null);
                NavHoverIndicator.BeginAnimation(Canvas.TopProperty, null);
                double left = pp.X; // 框左=按钮左：按钮居中排布，图标在按钮内固定+12
                NavIndicator.Width = w;
                NavIndicator.CornerRadius = new CornerRadius(radius);
                Canvas.SetLeft(NavIndicator, left);
                Canvas.SetTop(NavIndicator, pp.Y);
                NavHoverIndicator.Width = w;
                NavHoverIndicator.Height = h;
                NavHoverIndicator.CornerRadius = new CornerRadius(radius);
                Canvas.SetLeft(NavHoverIndicator, left);
                Canvas.SetTop(NavHoverIndicator, pp.Y);
            }

            if (_navResizeProgress >= 1)
            {
                _navResizeTimer.Stop();
                AlignNavIndicator(); // 动画结束后强制对正（缓动）
            }
        }

        /// <summary>滑动高亮框动画。折叠态：先延伸囊括经过的图标再缩回；展开态：直接移动。</summary>
        private void AnimateNavIndicator(string newTag)
        {
            if (NavIndicator == null || NavItemsPanel == null) return;
            var target = FindNavRadio(newTag);
            if (target == null) return;

            // 首次加载：直接定位，不做动画
            if (!_navIndicatorReady)
            {
                _navIndicatorReady = true;
                _navCurrentTag = newTag;
                PositionNavIndicator(target, false);
                return;
            }
            if (newTag == _navCurrentTag) return;
            if (_navAnimating) return;
            string oldTag = _navCurrentTag;
            _navCurrentTag = newTag;

            if (_navExpanded)
            {
                // 展开态：高亮框直接移动到新位置（缓入缓出）
                PositionNavIndicator(target, true);
                AlignNavIndicator(); // 兜底对正，避免动画打架导致的偏移
            }
            else
            {
                // 折叠态：阶段1 延伸囊括 old→new 之间所有图标；阶段2 缩回到 new
                _navAnimating = true;
                var oldRadio = FindNavRadio(oldTag);
                if (oldRadio == null) { _navAnimating = false; PositionNavIndicator(target, true); return; }

                Point pOld = NavPos(oldRadio);
                Point pNew = NavPos(target);
                double spanTop = Math.Min(pOld.Y, pNew.Y);
                double spanBottom = Math.Max(pOld.Y, pNew.Y) + target.ActualHeight;
                double spanHeight = spanBottom - spanTop;

                var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };

                // 阶段1：延伸（高度增长到囊括区间，圆角保持圆形一半）
                var growH = new DoubleAnimation(spanHeight, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
                var growY = new DoubleAnimation(spanTop, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
                growH.Completed += (s1, e1) =>
                {
                    // 阶段2：缩回到新图标
                    var shrinkH = new DoubleAnimation(48, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
                    var shrinkTop = new DoubleAnimation(pNew.Y, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
                    shrinkTop.Completed += (s2, e2) => { _navAnimating = false; AlignNavIndicator(); };
                    NavIndicator.BeginAnimation(Border.HeightProperty, shrinkH);
                    NavIndicator.BeginAnimation(Canvas.TopProperty, shrinkTop);
                NavIndicator.BeginAnimation(Canvas.LeftProperty,
                    new DoubleAnimation(pNew.X, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease }); // 折叠态w=48: (中心+24)-24=pNew.X
            };
            NavIndicator.BeginAnimation(Border.HeightProperty, growH);
            NavIndicator.BeginAnimation(Canvas.TopProperty,
                new DoubleAnimation(spanTop, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            NavIndicator.BeginAnimation(Canvas.LeftProperty,
                new DoubleAnimation(pOld.X, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            }
        }

        /// <summary>
        /// 计算某个导航按钮左上角 相对 NavIndicatorCanvas 的坐标。
        /// 【2026-12-05】之前"歪"的根因：按钮160宽但折叠栏60宽，框48贴按钮左边→图标偏右8px。
        /// 修复方案：折叠时按钮本身收窄到48，图标居中，框Left=按钮Left 即可对齐，无需额外偏移。
        /// </summary>
        private Point NavPos(RadioButton rb)
        {
            try { return rb.TransformToVisual(NavIndicatorCanvas).Transform(new Point(0, 0)); }
            catch { return new Point(0, 0); }
        }

        private RadioButton FindNavRadio(string tag)
        {
            foreach (var child in NavItemsPanel.Children)
                if (child is RadioButton r && r.Tag is string t && t == tag) return r;
            return null;
        }

        private System.Collections.Generic.List<RadioButton> FindNavRadios()
        {
            var list = new System.Collections.Generic.List<RadioButton>();
            foreach (var child in NavItemsPanel.Children)
                if (child is RadioButton r) list.Add(r);
            return list;
        }

        /// <summary>悬浮框：尺寸/圆角和选中框一致，淡入。</summary>
        private void NavItem_MouseEnter(object sender, MouseEventArgs e)
        {
            if (!(sender is RadioButton rb)) return;
            Point p = NavPos(rb);
            double w = _navExpanded ? Math.Max(48, rb.ActualWidth - 8) : 48;
            double h = rb.ActualHeight > 0 ? rb.ActualHeight : 48;
            double radius = _navExpanded ? 5 : h / 2;
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            var dur = TimeSpan.FromMilliseconds(200);

            NavHoverIndicator.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(w, dur) { EasingFunction = ease });
            NavHoverIndicator.BeginAnimation(Border.HeightProperty, new DoubleAnimation(h, dur) { EasingFunction = ease });
            NavHoverIndicator.BeginAnimation(Border.CornerRadiusProperty,
                new CornerRadiusAnimation(new CornerRadius(radius), dur) { EasingFunction = ease });
            NavHoverIndicator.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(p.Y, dur) { EasingFunction = ease });
            NavHoverIndicator.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(p.X, dur) { EasingFunction = ease });
            NavHoverIndicator.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, dur) { EasingFunction = ease });
        }

        private void NavItem_MouseLeave(object sender, MouseEventArgs e)
        {
            NavHoverIndicator.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        }

        /// <summary>把高亮框直接定位到目标按钮（可带动画）。</summary>
        private void PositionNavIndicator(RadioButton target, bool animate)
        {
            Point p = NavPos(target);
            double w = _navExpanded ? Math.Max(48, target.ActualWidth - 8) : 48;
            double h = target.ActualHeight > 0 ? target.ActualHeight : 48;
            double radius = _navExpanded ? 5 : h / 2;
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            var dur = TimeSpan.FromMilliseconds(animate ? 280 : 0);

            NavIndicator.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(w, dur) { EasingFunction = ease });
            NavIndicator.BeginAnimation(Border.HeightProperty, new DoubleAnimation(h, dur) { EasingFunction = ease });
            NavIndicator.BeginAnimation(Border.CornerRadiusProperty,
                new CornerRadiusAnimation(new CornerRadius(radius), dur) { EasingFunction = ease });
            NavIndicator.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(p.Y, dur) { EasingFunction = ease });
            // 对齐图标中心(+24)，而非按钮左上角——展开态框宽152时图标才不偏左
            NavIndicator.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(p.X, dur) { EasingFunction = ease });
        }

        private void ShowPage(string tag)
        {
            switch (tag)
            {
                case "launch":
                    if (_launchView == null) _launchView = new LaunchView();
                    if (_launchView.DataContext is ViewModels.LaunchViewModel launchVm)
                    {
                        launchVm.RefreshLaunchOptions();       // 同步设置页改过的启动项勾选/默认
                        _ = launchVm.RefreshAccountAsync();
                    }
                    ContentHost.Content = _launchView;
                    break;
                case "manage":
                    if (_manageView == null) _manageView = new ManageView();
                    ContentHost.Content = _manageView;
                    break;
                case "download":
                    if (_downloadListView == null)
                    {
                        _downloadListView = new DownloadListView();
                        _downloadListView.OnVersionSelected += ShowDownloadDetail;
                    }
                    ContentHost.Content = _downloadListView;
                    break;
                case "resource":
                    if (_resourceDownloadView == null) _resourceDownloadView = new ResourceDownloadView();
                    if (_launchView != null && _launchView.DataContext is ViewModels.LaunchViewModel launchResVm)
                    {
                        if (_resourceDownloadView.DataContext is ViewModels.ResourceDownloadViewModel resVm)
                        {
                            resVm.SetMcVersion(launchResVm.SelectedVersion);
                        }
                    }
                    ContentHost.Content = _resourceDownloadView;
                    break;
                case "account":
                    if (_accountVm == null)
                    {
                        _accountVm = new ViewModels.AccountViewModel();
                        _accountVm.EditPageRequested += () => ShowPage("accountedit");
                        _accountVm.EditPageClosed += () => ShowPage("account");
                    }
                    if (_accountView == null) _accountView = new AccountView(_accountVm);
                    ContentHost.Content = _accountView;
                    break;
                case "accountedit":
                    if (_accountVm == null)
                    {
                        _accountVm = new ViewModels.AccountViewModel();
                        _accountVm.EditPageRequested += () => ShowPage("accountedit");
                        _accountVm.EditPageClosed += () => ShowPage("account");
                    }
                    if (_accountEditView == null) _accountEditView = new AccountEditView(_accountVm);
                    ContentHost.Content = _accountEditView;
                    break;
                case "settings":
                    if (_settingsView == null)
                    {
                        _settingsView = new SettingsView();
                        if (_settingsView.DataContext is ViewModels.SettingsViewModel setVm)
                        {
                            setVm.ConfigPageRequested += () => ShowPage("launchconfig");
                            setVm.ConfigPageClosed += () => ShowPage("settings");
                        }
                    }
                    ContentHost.Content = _settingsView;
                    break;
                case "launchconfig":
                    // 独立配置页（像账户编辑页那样整页替换，不重叠）
                    if (_settingsView == null)
                    {
                        _settingsView = new SettingsView();
                        if (_settingsView.DataContext is ViewModels.SettingsViewModel setVm2)
                        {
                            setVm2.ConfigPageRequested += () => ShowPage("launchconfig");
                            setVm2.ConfigPageClosed += () => ShowPage("settings");
                        }
                    }
                    if (_launchConfigView == null)
                        _launchConfigView = new LaunchConfigView((ViewModels.SettingsViewModel)_settingsView.DataContext);
                    ContentHost.Content = _launchConfigView;
                    break;
                case "about":
                    if (_aboutView == null) _aboutView = new AboutView();
                    ContentHost.Content = _aboutView;
                    break;
            }
        }

        public void SyncAccountToLaunchPage()
        {
            if (_launchView != null && _launchView.DataContext is ViewModels.LaunchViewModel launchVm)
            {
                _ = launchVm.RefreshAccountAsync();
                // 账户切换后存档/模组目录变了，重扫模组列表
                _ = _launchView.RefreshModsAsync();
            }
        }

        /// <summary>创建实例完成后刷新启动页版本列表</summary>
        public void RefreshVersions()
        {
            if (_launchView?.DataContext is ViewModels.LaunchViewModel launchVm)
                launchVm.ScanVersions();
        }

        private void ShowDownloadDetail(string versionId, string versionUrl)
        {
            _downloadDetailView = new DownloadDetailView(versionId, versionUrl);
            _downloadDetailView.OnBackRequested += () =>
            {
                ContentHost.Content = _downloadListView;
            };

            ContentHost.Content = _downloadDetailView;
        }
    }
}