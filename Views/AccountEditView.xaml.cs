using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CraftGate.Controls;
using CraftGate.ViewModels;

namespace CraftGate.Views
{
    public partial class AccountEditView : UserControl
    {
        // 视口懒渲染：只保留当前可见（含少量预加载余量）的 3D 预览处于激活状态
        private readonly List<SkinPreview3D> _previews = new List<SkinPreview3D>();
        private bool _refreshQueued;
        private const double PreloadMargin = 120;   // 视口上下各多渲染 120px，滚动更顺

        public AccountEditView()
        {
            InitializeComponent();
            // 打开编辑页时自动聚焦名称输入框，确保能直接输入
            Loaded += (_, __) => Dispatcher.BeginInvoke(new System.Action(() =>
            {
                NameBox.Focus();
                NameBox.SelectAll();
                QueueRefreshVisible();
            }));
            // 布局/tab/分页变化后重新计算可见项 + 双保险检测列数
            LayoutUpdated += (_, __) => { QueueRefreshVisible(); QueueUpdateColumns(); };
            // 窗口大小变化：按可用宽度重算每行卡片数（两排铺满）
            Loaded += (_, __) =>
            {
                if (PageScroll != null) PageScroll.SizeChanged += PageScroll_SizeChanged;
                Dispatcher.BeginInvoke(new System.Action(UpdateColumns));
            };
            Unloaded += (_, __) =>
            {
                if (PageScroll != null) PageScroll.SizeChanged -= PageScroll_SizeChanged;
            };
        }

        private const double CardSlotWidth = 118; // 卡片110 + 右margin8
        private int _lastColumns = -1;

        private bool _colUpdateQueued;
        // 节流：LayoutUpdated 触发极频繁，一帧内只检测一次
        private void QueueUpdateColumns()
        {
            if (_colUpdateQueued) return;
            _colUpdateQueued = true;
            Dispatcher.BeginInvoke(new System.Action(() =>
            {
                _colUpdateQueued = false;
                UpdateColumns();
            }), DispatcherPriority.ApplicationIdle); // 最低优先级=所有布局完成后的稳定宽度
        }

        private void PageScroll_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!e.WidthChanged) return;
            // 【关键】SizeChanged 触发时 ViewportWidth 还是“旧值”（滞后一拍）：
            // 最大化时读到旧的小宽度→列数偏少没铺满；还原时读到旧的大宽度→列数偏多。
            // 延迟到布局稳定后（Dispatcher 队列清空）再读真实宽度。
            QueueUpdateColumns();
        }

        // 按 ScrollViewer 可用宽度算每行能放几个卡片，设到 VM 触发重新分页
        private void UpdateColumns()
        {
            var vm = DataContext as AccountViewModel;
            if (PageScroll == null || vm == null || !IsLoaded) return;
            // 【关键】必须用 ViewportWidth（扣除垂直滚动条的可用内容宽度），不能用 ActualWidth！
            // ActualWidth 含滚动条(~17px)，会多算1列→WrapPanel每排放不下→每页最后多出2个掉到第三排。
            // 滞后问题已由 QueueUpdateColumns 的 ApplicationIdle 延迟解决。
            double width = PageScroll.ViewportWidth;
            if (width <= 0) return;
            // 尽量铺满：可用宽度直接除以格子宽，不留多余边距
            int cols = Math.Max(2, Math.Min(12, (int)Math.Floor(width / CardSlotWidth)));
            if (cols == _lastColumns) return;
            _lastColumns = cols;
            vm.ColumnsPerRow = cols;
        }

        // 由 MainWindow 注入共享的 ViewModel
        public AccountEditView(AccountViewModel vm) : this()
        {
            DataContext = vm;
        }

        // 命名框回车 = 确定
        private void SkinNameBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter && DataContext is AccountViewModel vm)
            {
                if (vm.ConfirmSkinNameCommand.CanExecute(null))
                    vm.ConfirmSkinNameCommand.Execute(null);
                e.Handled = true;
            }
        }

        private void CapeSearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter && DataContext is AccountViewModel vm)
            {
                if (vm.SearchCapeCommand.CanExecute(null))
                    vm.SearchCapeCommand.Execute(null);
                e.Handled = true;
            }
        }

        private void SkinPreview_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is SkinPreview3D p && !_previews.Contains(p))
            {
                _previews.Add(p);
                p.Unloaded += (_, __) => _previews.Remove(p);
                QueueRefreshVisible();
            }
        }

        private void PageScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            QueueRefreshVisible();
        }

        // 节流：一帧内多次触发只算一次
        private void QueueRefreshVisible()
        {
            if (_refreshQueued) return;
            _refreshQueued = true;
            Dispatcher.BeginInvoke(new Action(RefreshVisible), DispatcherPriority.Background);
        }

        private void RefreshVisible()
        {
            _refreshQueued = false;
            if (!IsLoaded || PageScroll == null) return;

            double viewportH = PageScroll.ViewportHeight;
            if (viewportH <= 0) return;

            foreach (var p in _previews.ToArray())
            {
                if (!p.IsLoaded || p.Visibility != Visibility.Visible) continue;
                try
                {
                    // 控件相对 ScrollViewer 内容原点的垂直位置
                    var topLeft = p.TransformToAncestor(PageScroll).Transform(new Point(0, 0));
                    bool visible = topLeft.Y + p.ActualHeight > -PreloadMargin
                                   && topLeft.Y < viewportH + PreloadMargin;
                    // 只在状态变化时赋值，避免反复触发重建
                    if (p.IsActive != visible) p.IsActive = visible;
                }
                catch
                {
                    // 控件可能刚好被卸载/换页，跳过
                }
            }
        }
    }
}
