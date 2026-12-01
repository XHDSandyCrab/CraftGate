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
    }
}
