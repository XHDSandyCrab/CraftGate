using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using MaterialDesignColors;
using MaterialDesignThemes.Wpf;

namespace CraftGate.Services
{
    /// <summary>
    /// 【2026-12-17】主题服务：浅色/深色模式 + 主题色（绿/蓝/紫/红/青），运行时全程序即时生效。
    /// 复用 ApplyIconColors 的双字典替换套路：DynamicResource 查的是"定义它的字典"，
    /// 必须替换 GlobalStyles.xaml / IconResources.xaml 里的画刷本体才会刷新。
    /// </summary>
    public static class ThemeService
    {
        /// <summary>主题色定义：Name / 主色 / 浅色(hover) / 深色(选中图标) / MaterialDesign 基色</summary>
        public class AccentPreset
        {
            public string Name { get; set; }
            public string Key { get; set; }
            public Color Main { get; set; }
            public Color Hover { get; set; }
            public Color Dark { get; set; }
            /// <summary>色块背景刷（设置页色块直接绑定）</summary>
            public Brush MainBrush => new SolidColorBrush(Main);
            public PrimaryColor MdPrimary { get; set; }
        }

        public static readonly List<AccentPreset> Presets = new List<AccentPreset>
        {
            new AccentPreset { Key="green",  Name="翠绿", Main=Hex("#3DDC84"), Hover=Hex("#5CE79C"), Dark=Hex("#1B7A43"), MdPrimary=PrimaryColor.Green,  },
            new AccentPreset { Key="blue",   Name="蔚蓝", Main=Hex("#4DA3FF"), Hover=Hex("#7CBEFF"), Dark=Hex("#1E5C9E"), MdPrimary=PrimaryColor.Blue,   },
            new AccentPreset { Key="purple", Name="紫罗兰", Main=Hex("#A97BFF"), Hover=Hex("#C4A3FF"), Dark=Hex("#6340A8"), MdPrimary=PrimaryColor.Purple, },
            new AccentPreset { Key="red",    Name="绯红", Main=Hex("#FF6B6B"), Hover=Hex("#FF9494"), Dark=Hex("#A83636"), MdPrimary=PrimaryColor.Red,    },
            new AccentPreset { Key="cyan",   Name="青碧", Main=Hex("#3DDCE0"), Hover=Hex("#6FE8EB"), Dark=Hex("#1B7A7D"), MdPrimary=PrimaryColor.Cyan,   },
        };

        public static AccentPreset GetPreset(string key)
            => Presets.FirstOrDefault(p => p.Key == key) ?? Presets[0];

        private static Color Hex(string s) => (Color)ColorConverter.ConvertFromString(s);

        /// <summary>应用主题：isDark 决定明暗配色，accentKey 决定主题色。</summary>
        public static void Apply(bool isDark, string accentKey)
        {
            try
            {
                var appRes = Application.Current?.Resources;
                if (appRes == null) return;
                var preset = GetPreset(accentKey);

                // ===== MaterialDesign 全局主题色（浅色次色跟着换） =====
                try
                {
                    var helper = new PaletteHelper();
                    var mdTheme = helper.GetTheme();
                    mdTheme.SetPrimaryColor(preset.Main);
                    mdTheme.SetSecondaryColor(preset.Hover);
                    helper.SetTheme(mdTheme);
                }
                catch (Exception ex)
                {
                    Log("[ThemeService] MaterialDesign换色失败: " + ex.Message);
                }

                // 【关键】SetTheme 可能重建字典，必须在其之后重新获取画刷所在字典引用
                var global = appRes.MergedDictionaries.FirstOrDefault(d => d.Contains("AccentBrush"));
                var icons = appRes.MergedDictionaries.FirstOrDefault(d => d.Contains("IconBrush"));
                var dicts = new List<ResourceDictionary> { appRes };
                if (global != null) dicts.Add(global);
                if (icons != null) dicts.Add(icons);

                Color accent = preset.Main;
                Color accentHover = preset.Hover;
                Color accentDark = preset.Dark;

                // ===== 主题色画刷（含各档透明度，替代硬编码 #1F3DDC84 等） =====
                foreach (var d in dicts)
                {
                    SetBrush(d, "AccentBrush", accent);
                    SetBrush(d, "AccentHoverBrush", accentHover);
                    SetBrush(d, "AccentDarkBrush", accentDark);
                    SetBrush(d, "AccentBrush20", WithAlpha(accent, 0x20));
                    SetBrush(d, "AccentBrush1F", WithAlpha(accent, 0x1F));
                    SetBrush(d, "AccentBrush14", WithAlpha(accent, 0x14));
                    SetBrush(d, "AccentBrush66", WithAlpha(accent, 0x66));
                    // 图标/导航绿（跟主题色）
                    SetBrush(d, "IconSelectedBrush", accent);
                    SetBrush(d, "NavTextSelectedBrush", accent);
                    SetBrush(d, "NavSelectedCardBrush", WithAlpha(accent, 0x1F));
                    // 单选/勾选圆圈选中描边：深色=白，浅色=主题色
                    SetBrush(d, "SelectionRingBrush", isDark ? Hex("#F2F3F5") : accent);
                    // MaterialDesign 勾选框方框描边：同样主题感知（浅色下白框看不见，换成主题色）
                    SetBrush(d, "MaterialDesignCheckBoxOff", isDark ? Hex("#9BA1A8") : accent);
                }

                // ===== 明暗模式基础画刷 =====
                foreach (var d in dicts)
                {
                    if (isDark)
                    {
                        SetBrush(d, "WindowBackgroundBrush", Hex("#1E2025"));
                        SetBrush(d, "CardBackgroundBrush", Hex("#1E2025"));
                        SetBrush(d, "SolidCardBrush", Hex("#1E2025")); // 主卡片专用，不受图片模式透明度影响
                        SetBrush(d, "CardBorderBrush", Hex("#2A2D34"));
                        SetBrush(d, "HoverOverlayBrush", Hex("#14FFFFFF"));
                        SetBrush(d, "TextPrimaryBrush", Hex("#F2F3F5"));
                        SetBrush(d, "TextSecondaryBrush", Hex("#9BA1A8"));
                        SetBrush(d, "TextMutedBrush", Hex("#6A6F77"));
                        SetBrush(d, "ProgressTrackBrush", Hex("#1E2025"));
                        SetBrush(d, "OnAccentTextBrush", Hex("#0E2419"));
                        SetBrush(d, "ListItemBackgroundBrush", Hex("#1E2025"));
                        SetBrush(d, "CardItemBackgroundBrush", Hex("#1E2025"));
                        // 通用控件底板/叠加/边框（深色原值）
                        SetBrush(d, "SurfaceBrush", Hex("#1E2025"));
                        SetBrush(d, "SubtleOverlayBrush", Hex("#1E2025")); // 统一灰底
                        SetBrush(d, "IconTileBrush", Hex("#1E2025")); // 统一灰底
                        SetBrush(d, "StrokeBrush", Hex("#2A2D34"));
                        SetBrush(d, "HoverHighlightBrush", Hex("#1E2025")); // 统一灰底
                        SetBrush(d, "ToggleTrackOffBrush", Hex("#2A2D34")); // 胶囊开关未勾选=深灰
                        SetBrush(d, "ToggleThumbBrush", Colors.White); // 深色圆点=白
                        SetBrush(d, "ToggleThumbStrokeBrush", Hex("#F2F3F5")); // 深色圆点保留描边
                        SetBrush(d, "DashInactiveBrush", Hex("#2A2D34")); // 分页指示点未选中=深灰
                        SetFadeBrushes(d, Hex("#1E2025")); // 列表上下虚化=卡片底色
                    }
                    else
                    {
                        // 【2026-12-18 简化版浅色模式】填充全白、边框保持深灰、文字变深
                        // 窗口背景：白色混一点主题色（浅主题色+白）
                        SetBrush(d, "WindowBackgroundBrush", Color.FromArgb(0xFF,
                            Blend(0xFA, accent.R, 0.05), Blend(0xFA, accent.G, 0.05), Blend(0xFA, accent.B, 0.05)));
                        SetBrush(d, "CardBackgroundBrush", Hex("#FFFFFF"));
                        SetBrush(d, "SolidCardBrush", Hex("#FFFFFF"));
                        SetBrush(d, "CardBorderBrush", Color.FromArgb(0xFF,
                            Blend(0xE8, accent.R, 0.18), Blend(0xE8, accent.G, 0.18), Blend(0xE8, accent.B, 0.18))); // 浅色：淡主题色边框
                        SetBrush(d, "HoverOverlayBrush", Hex("#14000000"));
                        SetBrush(d, "TextPrimaryBrush", Hex("#1A1D21"));
                        SetBrush(d, "TextSecondaryBrush", Hex("#5A616A"));
                        SetBrush(d, "TextMutedBrush", Hex("#8A919A"));
                        SetBrush(d, "ProgressTrackBrush", Hex("#E8EAED"));
                        SetBrush(d, "OnAccentTextBrush", Colors.White);
                        SetBrush(d, "ListItemBackgroundBrush", Hex("#FFFFFF"));
                        SetBrush(d, "CardItemBackgroundBrush", Hex("#FFFFFF"));
                        SetBrush(d, "SurfaceBrush", Hex("#FFFFFF"));
                        SetBrush(d, "SubtleOverlayBrush", Hex("#FFFFFF"));
                        SetBrush(d, "IconTileBrush", Hex("#E8EAED"));
                        SetBrush(d, "StrokeBrush", Color.FromArgb(0xFF,
                            Blend(0xE8, accent.R, 0.18), Blend(0xE8, accent.G, 0.18), Blend(0xE8, accent.B, 0.18))); // 浅色：淡主题色边框
                        SetBrush(d, "HoverHighlightBrush", Hex("#F0F1F3"));
                        SetBrush(d, "ToggleTrackOffBrush", Hex("#E8EAED")); // 胶囊开关未勾选=浅灰
                        SetBrush(d, "ToggleThumbBrush", Hex("#2A2D34")); // 浅色圆点=深灰(深色主题的深灰)
                        SetBrush(d, "ToggleThumbStrokeBrush", Hex("#2A2D34")); // 描边同色=视觉无描边
                        SetBrush(d, "DashInactiveBrush", Hex("#E8EAED")); // 分页指示点未选中=浅灰
                        SetFadeBrushes(d, Hex("#FFFFFF")); // 浅色卡片=白，虚化渐隐到白
                    }
                }

                // 【图标色交给 ApplyIconColors 统一处理】ThemeService.Apply 之后由 ApplyTheme/启动流程
                // 调用 ApplyIconColors，它会读 UseAccentColor + 当前主题色，避免两处逻辑冲突覆盖了图标强调色开关。
            }
            catch (Exception ex)
            {
                Log("[ThemeService] " + ex);
            }
        }

        private static void SetBrush(ResourceDictionary dict, string key, Color color)
        {
            if (dict.Contains(key))
            {
                if (dict[key] is SolidColorBrush b && !b.IsFrozen) b.Color = color;
                else dict[key] = new SolidColorBrush(color);
            }
            else dict[key] = new SolidColorBrush(color);
        }

        /// <summary>列表上下虚化的渐变端点：实色=卡片底色，透明=同色alpha0。整支替换避免冻结刷无法改 GradientStop。</summary>
        private static void SetFadeBrushes(ResourceDictionary dict, Color solid)
        {
            Color clear = Color.FromArgb(0, solid.R, solid.G, solid.B);
            dict["FadeTopBrush"] = new LinearGradientBrush(solid, clear, new Point(0, 0), new Point(0, 1));
            dict["FadeBottomBrush"] = new LinearGradientBrush(clear, solid, new Point(0, 0), new Point(0, 1));
        }

        private static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

        /// <summary>base 色与主题色按 ratio 混合（ratio=0.08 即混 8% 主题色）</summary>
        private static byte Blend(byte baseChannel, byte accentChannel, double ratio)
            => (byte)System.Math.Round(baseChannel * (1 - ratio) + accentChannel * ratio);

        private static void Log(string msg)
            => System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CraftGate_crash.log"), msg + "\n");
    }
}
