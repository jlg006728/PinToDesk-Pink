using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;
using Application = System.Windows.Application;

namespace PinToDesk.Common
{
    /// <summary>
    /// 全局主题管理器：负责提取 Windows 任务栏/系统色彩、感知亮度自适应与 DynamicResource 注入
    /// </summary>
    public static class ThemeManager
    {
        private static SettingsManager? _settingsManager;
        private static bool _isHooked = false;

        /// <summary>
        /// 初始化主题管理器，挂载配置并开始监听系统事件
        /// </summary>
        public static void Initialize(SettingsManager settingsManager)
        {
            _settingsManager = settingsManager;
            if (!_isHooked)
            {
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                _settingsManager.SettingsChanged += OnAppSettingsChanged;
                _isHooked = true;
            }
            ApplyTheme();
            UpdateTodoDisplayStyle(_settingsManager.Settings.TodoExpandedDisplay);
        }

        private static void OnAppSettingsChanged(object? sender, AppSettings e)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                ApplyTheme();
                UpdateTodoDisplayStyle(e.TodoExpandedDisplay);
            });
        }

        /// <summary>
        /// 根据偏好设置动态更新 Todo 文本块样式（折叠 54px 或完全展开）
        /// </summary>
        public static void UpdateTodoDisplayStyle(bool expanded)
        {
            var res = Application.Current?.Resources;
            if (res == null) return;

            var style = new Style(typeof(System.Windows.Controls.TextBlock));
            style.Setters.Add(new Setter(System.Windows.Controls.TextBlock.FontSizeProperty, 13.0));
            style.Setters.Add(new Setter(System.Windows.Controls.TextBlock.ForegroundProperty, new DynamicResourceExtension("ThemeTextPrimaryBrush")));
            style.Setters.Add(new Setter(System.Windows.Controls.TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            style.Setters.Add(new Setter(System.Windows.Controls.TextBlock.LineHeightProperty, 18.0));
            style.Setters.Add(new Setter(System.Windows.Controls.TextBlock.LineStackingStrategyProperty, LineStackingStrategy.BlockLineHeight));
            style.Setters.Add(new Setter(System.Windows.Controls.TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));

            if (expanded)
            {
                style.Setters.Add(new Setter(System.Windows.Controls.TextBlock.MaxHeightProperty, double.PositiveInfinity));
                style.Setters.Add(new Setter(System.Windows.Controls.TextBlock.TextTrimmingProperty, TextTrimming.None));
            }
            else
            {
                style.Setters.Add(new Setter(System.Windows.Controls.TextBlock.MaxHeightProperty, 54.0));
                style.Setters.Add(new Setter(System.Windows.Controls.TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            }

            res["TodoItemTextBlockStyle"] = style;
        }

        /// <summary>
        /// 释放系统事件监听
        /// </summary>
        public static void Dispose()
        {
            if (_isHooked)
            {
                SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
                if (_settingsManager != null)
                {
                    _settingsManager.SettingsChanged -= OnAppSettingsChanged;
                }
                _isHooked = false;
            }
        }

        /// <summary>
        /// 响应系统偏好设置或主题变化（仅过滤与色彩/外观相关的系统广播，异步刷新避免阻塞系统事件线程）
        /// </summary>
        private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.Color &&
                e.Category != UserPreferenceCategory.General &&
                e.Category != UserPreferenceCategory.VisualStyle &&
                e.Category != UserPreferenceCategory.Desktop)
            {
                return;
            }

            if (_settingsManager?.Settings.ThemeMode == "System" || string.IsNullOrEmpty(_settingsManager?.Settings.ThemeMode))
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => ApplyTheme()));
            }
        }

        /// <summary>
        /// 应用主题样式并派发全局 DynamicResource 资源
        /// </summary>
        /// <param name="overrideMode">临时覆盖模式（用于设置界面下拉即时预览）</param>
        /// <param name="overrideOpacity">临时覆盖不透明度（用于设置界面调节预览）</param>
        public static void ApplyTheme(string? overrideMode = null, int? overrideOpacity = null)
        {
            string mode = overrideMode ?? _settingsManager?.Settings.ThemeMode ?? "System";
            int opacityPercent = overrideOpacity ?? _settingsManager?.Settings.WindowOpacity ?? 100;
            opacityPercent = Math.Clamp(opacityPercent, 40, 100);

            Color baseBgColor;
            bool isDark;

            if (mode == "Pink")
            {
                // 少女粉主题：淡粉底，配合粉黄渐变（在 UpdateResources 中处理）
                baseBgColor = Color.FromRgb(255, 240, 245);
                isDark = false;
            }
            else if (mode == "Light")
            {
                baseBgColor = Color.FromRgb(245, 245, 245);
                isDark = false;
            }
            else if (mode == "Dark")
            {
                baseBgColor = Color.FromRgb(32, 32, 32);
                isDark = true;
            }
            else // "System" (跟随系统)
            {
                (baseBgColor, isDark) = GetSystemTaskbarColorAndBrightness();
            }

            // 计算带透明度的背景色（基础 Alpha 240 乘以用户设定的不透明度比例）
            byte finalAlpha = (byte)Math.Clamp((int)(240 * (opacityPercent / 100.0)), 30, 255);
            Color windowBg = Color.FromArgb(finalAlpha, baseBgColor.R, baseBgColor.G, baseBgColor.B);

            UpdateResources(windowBg, isDark, mode);
        }

        /// <summary>
        /// 获取 Windows 系统的任务栏合成色及感知亮度
        /// </summary>
        private static (Color Color, bool IsDark) GetSystemTaskbarColorAndBrightness()
        {
            try
            {
                // 1. 读取 Windows 个性化主题设置
                using var personalizeKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                bool systemUsesLightTheme = false;
                bool colorPrevalence = false;

                if (personalizeKey != null)
                {
                    var sysLightVal = personalizeKey.GetValue("SystemUsesLightTheme");
                    if (sysLightVal is int sysLightInt) systemUsesLightTheme = (sysLightInt == 1);

                    var prevVal = personalizeKey.GetValue("ColorPrevalence");
                    if (prevVal is int prevInt) colorPrevalence = (prevInt == 1);
                }

                // 2. 如果开启了在任务栏显示强调色
                if (colorPrevalence)
                {
                    using var dwmKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                    if (dwmKey != null)
                    {
                        var colorVal = dwmKey.GetValue("ColorizationColor");
                        if (colorVal is int dwmColorInt)
                        {
                            byte r = (byte)((dwmColorInt >> 16) & 0xFF);
                            byte g = (byte)((dwmColorInt >> 8) & 0xFF);
                            byte b = (byte)(dwmColorInt & 0xFF);
                            Color accent = Color.FromRgb(r, g, b);
                            // 感知亮度计算公式
                            bool dark = ((r * 299 + g * 587 + b * 114) / 1000) < 130;
                            return (accent, dark);
                        }
                    }
                }

                // 3. 未开启强调色或提取失败，根据系统深浅色判断
                if (systemUsesLightTheme)
                {
                    return (Color.FromRgb(243, 243, 243), false);
                }
                else
                {
                    return (Color.FromRgb(32, 32, 32), true);
                }
            }
            catch
            {
                return (Color.FromRgb(245, 245, 245), false);
            }
        }

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// 更新全局 Application Resources 中的 DynamicResource 主题画刷（全部 Freeze 以提升渲染性能）
        /// </summary>
        private static void UpdateResources(Color windowBg, bool isDark, string mode)
        {
            var res = Application.Current?.Resources;
            if (res == null) return;

            bool pink = mode == "Pink";

            // 窗体背景：少女粉模式用粉→淡黄渐变，其他模式保持纯色
            if (pink)
            {
                var grad = new LinearGradientBrush(
                    Color.FromArgb(windowBg.A, 255, 235, 245),
                    Color.FromArgb(windowBg.A, 255, 250, 226),
                    new System.Windows.Point(0, 0), new System.Windows.Point(1, 1));
                grad.Freeze();
                res["ThemeWindowBackgroundBrush"] = grad;
            }
            else
            {
                res["ThemeWindowBackgroundBrush"] = CreateFrozenBrush(windowBg);
            }
            res["ThemeWindowBorderBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(150, 246, 178, 205)
                : isDark ? Color.FromArgb(45, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));

            // 文本颜色
            res["ThemeTextPrimaryBrush"] = CreateFrozenBrush(pink
                ? Color.FromRgb(116, 66, 94) : isDark ? Color.FromRgb(245, 245, 245) : Color.FromRgb(34, 34, 34));
            res["ThemeTextSecondaryBrush"] = CreateFrozenBrush(pink
                ? Color.FromRgb(168, 110, 138) : isDark ? Color.FromRgb(168, 168, 168) : Color.FromRgb(102, 102, 102));
            res["ThemeTextTertiaryBrush"] = CreateFrozenBrush(pink
                ? Color.FromRgb(196, 142, 166) : isDark ? Color.FromRgb(130, 130, 130) : Color.FromRgb(153, 153, 153));
            res["ThemeTextPlaceholderBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(150, 190, 130, 160) : isDark ? Color.FromArgb(102, 255, 255, 255) : Color.FromArgb(136, 0, 0, 0));

            // 列表项悬停与选中
            res["ThemeItemHoverBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(60, 255, 222, 236) : isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0));
            res["ThemeItemSelectedBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(110, 255, 205, 224) : isDark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));

            // 输入框背景与边框
            res["ThemeInputBackgroundBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(235, 255, 252, 253) : isDark ? Color.FromArgb(40, 255, 255, 255) : Color.FromRgb(255, 255, 255));
            res["ThemeInputBorderBrush"] = CreateFrozenBrush(pink
                ? Color.FromRgb(246, 178, 205) : isDark ? Color.FromArgb(64, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0));

            // 卡片容器背景与边框 (偏好设置等)
            res["ThemeCardBackgroundBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(210, 255, 245, 249) : isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(153, 255, 255, 255));
            res["ThemeCardBorderBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(120, 246, 178, 205) : isDark ? Color.FromArgb(32, 255, 255, 255) : Color.FromArgb(21, 0, 0, 0));

            // 分隔线
            res["ThemeSeparatorBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(90, 250, 205, 224) : isDark ? Color.FromArgb(35, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0));

            // 按钮悬停/按压
            res["ThemeButtonHoverBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(80, 255, 220, 236) : isDark ? Color.FromArgb(35, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0));
            res["ThemeButtonPressedBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(140, 255, 196, 219) : isDark ? Color.FromArgb(50, 255, 255, 255) : Color.FromArgb(35, 0, 0, 0));

            // 滚动条滑块
            res["ThemeScrollBarThumbBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(160, 232, 143, 182) : isDark ? Color.FromArgb(77, 255, 255, 255) : Color.FromArgb(77, 0, 0, 0));

            // 窗口置顶顶部微光线条画刷 (Topmost Accent Line)
            res["ThemeTopmostAccentLineBrush"] = CreateFrozenBrush(pink
                ? Color.FromArgb(230, 255, 105, 180) : isDark ? Color.FromArgb(220, 96, 165, 250) : Color.FromArgb(200, 37, 99, 235));
        }
    }
}
