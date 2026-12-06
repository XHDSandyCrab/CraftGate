namespace CraftGate.Models
{
    /// <summary>群系下拉菜单项（单选，可置灰锁定）</summary>
    public class BiomeOptionItem : System.ComponentModel.INotifyPropertyChanged
    {
        private bool _isChecked;
        public string Name { get; set; } = "";
        public bool IsChecked
        {
            get => _isChecked;
            set { if (_isChecked != value) { _isChecked = value; OnPropertyChanged(nameof(IsChecked)); } }
        }
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
    }
}
