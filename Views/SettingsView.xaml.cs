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
    }
}