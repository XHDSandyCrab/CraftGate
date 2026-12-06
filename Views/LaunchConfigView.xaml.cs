using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CraftGate.ViewModels;

namespace CraftGate.Views
{
    /// <summary>新建启动项配置页（独立一页，像账户编辑页那样由MainWindow切页）</summary>
    public partial class LaunchConfigView : UserControl
    {
        private readonly SettingsViewModel _vm;

        public LaunchConfigView(SettingsViewModel vm)
        {
            InitializeComponent();
            _vm = vm;
            DataContext = vm;
        }

        private void TypeCommand_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            => _vm.SetNewLaunchModeCommand.Execute("command");

        private void TypeWorld_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            => _vm.SetNewLaunchModeCommand.Execute("world");

        private void BaseTemplate_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            => _vm.NewLaunchUseBaseTemplate = !_vm.NewLaunchUseBaseTemplate;

        private void Hardcore_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            => _vm.NewWorldHardcore = !_vm.NewWorldHardcore;

        private void Structures_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            => _vm.NewWorldStructures = !_vm.NewWorldStructures;

        private void BonusChest_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
            => _vm.NewWorldBonusChest = !_vm.NewWorldBonusChest;

        // 数据包双栏：双击移动
        private void AvailablePack_DoubleClick(object sender, MouseButtonEventArgs e)
            => _vm.AddDataPackCommand.Execute(null);

        private void ChosenPack_DoubleClick(object sender, MouseButtonEventArgs e)
            => _vm.RemoveDataPackCommand.Execute(null);

        // 数据包卡片点击：切换勾选
        private void DataPackCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is CraftGate.Models.DataPackItem item)
                item.IsChecked = !item.IsChecked;
        }

        // 群系项点击：单选勾选（锁定状态由ViewModel判断）
        private void BiomeItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is CraftGate.Models.BiomeOptionItem item)
                _vm.ToggleBiomeCheckCommand.Execute(item);
        }

        private void OpenPackFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string folder = CraftGate.Services.PathManager.DataPacksDir;
                System.IO.Directory.CreateDirectory(folder);
                if (System.IO.Directory.Exists(folder))
                    System.Diagnostics.Process.Start("explorer.exe", folder);
            }
            catch { }
        }
    }
}
