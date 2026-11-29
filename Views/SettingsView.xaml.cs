using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CraftGate.ViewModels;

namespace CraftGate.Views
{
    public partial class SettingsView : UserControl
    {
        public SettingsView()
        {
            InitializeComponent();
            DataContext = new SettingsViewModel();
        }

        private void UpdateCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is SettingsViewModel vm && vm.CheckUpdateCommand.CanExecute(null))
                vm.CheckUpdateCommand.Execute(null);
        }

        // 版本选择项点击（单选）：Tag 是版本号
        private void VersionChoice_Click(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is SettingsViewModel vm && sender is FrameworkElement el && el.Tag is string version)
            {
                if (vm.SelectVersionCommand.CanExecute(version))
                    vm.SelectVersionCommand.Execute(version);
            }
        }

        // 类型卡片点击：命令 / 世界模板
        private void TypeCommand_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is SettingsViewModel vm && vm.SetNewLaunchModeCommand.CanExecute("command"))
                vm.SetNewLaunchModeCommand.Execute("command");
        }
        private void TypeWorld_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is SettingsViewModel vm && vm.SetNewLaunchModeCommand.CanExecute("world"))
                vm.SetNewLaunchModeCommand.Execute("world");
        }
        // "下一步"按钮（效果1）：打开配置页
        private void CreateLaunchOption_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is SettingsViewModel vm && vm.OpenLaunchConfigCommand.CanExecute(null))
                vm.OpenLaunchConfigCommand.Execute(null);
        }
    }
}