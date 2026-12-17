using System;
using System.Windows.Input;
using CraftGate.ViewModels;

namespace CraftGate.Models
{
    /// <summary>
    /// 【2026-12-17】勾选卡片项的三种状态：
    /// RequiredLocked —— 必选且锁定：始终勾选、勾选框不可点（如原版 Minecraft 默认下载）
    /// Optional       —— 普通可选：可自由勾选/取消
    /// Disabled       —— 禁用：置灰、不可勾选
    /// </summary>
    public enum CheckCardState
    {
        RequiredLocked,
        Optional,
        Disabled
    }

    /// <summary>
    /// CheckCardGrid 卡片网格的每一项数据。传入列表即可生成一整片卡片（自动换行往下排）。
    /// 图片、文字、状态必填；副标题、编辑笔回调可选（传了才显示）。
    /// </summary>
    public class CheckCardItem : ViewModelBase
    {
        private bool _isChecked;
        private CheckCardState _state = CheckCardState.Optional;

        /// <summary>卡片图标：bitmap/pack URI 字符串（如 Assets 里的图标路径或 https 图片）</summary>
        public string IconPath { get; set; } = "";

        /// <summary>
        /// 矢量图标 key（如 "生存"），非空时优先用它走 IconKeyConverter 取 Icon{key} 资源；
        /// 与 IconPath 二选一。用于内置矢量图标的单选卡片（游戏模式/难度/世界类型）。
        /// </summary>
        public string IconKey { get; set; } = "";

        /// <summary>选项值（如 "生存"）。单选组里点此项时把 Value 传给 SelectionCommand 回写 VM。</summary>
        public string Value { get; set; } = "";

        /// <summary>点击卡片时执行（单选组回写选中值，参数传 Value）。多选组可不设。</summary>
        public ICommand SelectionCommand { get; set; }

        /// <summary>主文字（如 "NeoForge"）</summary>
        public string Name { get; set; } = "";

        /// <summary>副标题（如版本号 "0.20.1"），留空则不显示</summary>
        public string Subtitle { get; set; } = "";

        /// <summary>状态：必选锁定 / 可选 / 禁用</summary>
        public CheckCardState State
        {
            get => _state;
            set
            {
                if (Set(ref _state, value))
                {
                    // 必选锁定 → 强制勾选；禁用 → 强制不勾选
                    if (value == CheckCardState.RequiredLocked) IsChecked = true;
                    if (value == CheckCardState.Disabled) IsChecked = false;
                }
            }
        }

        /// <summary>是否勾选。必选锁定/禁用状态下外部无法修改。</summary>
        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (State == CheckCardState.Disabled) return;
                if (State == CheckCardState.RequiredLocked) { if (!_isChecked) { _isChecked = true; OnPropertyChanged(); } return; }
                Set(ref _isChecked, value);
            }
        }

        /// <summary>是否显示勾选框。必选锁定项可隐藏（如原版默认下载）——留空则由状态自动判断。</summary>
        public bool ShowCheckBox { get; set; } = true;

        /// <summary>是否显示"编辑"笔按钮（配合副标题用，如选择版本）。传 Command 才显示。</summary>
        public ICommand EditCommand { get; set; }

        /// <summary>编辑笔按钮的参数，通常传自身</summary>
        public object EditCommandParameter { get; set; }
    }
}
