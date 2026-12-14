using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using PinToDesk.Common;
using PinToDesk.Models;
using PinToDesk.Services;
using WinKey   = System.Windows.Input.KeyEventArgs;
using WinInput = System.Windows.Input;

namespace PinToDesk
{
    public partial class EditDialog : Window
    {
        public string ResultText { get; private set; } = string.Empty;
        public DateTime? DueDate { get; private set; } = null;
        public string Priority { get; private set; } = "medium";
        public string RepeatRule { get; private set; } = "none";
        /// <summary>每周出现日：0=周日…6=周六；-1=未指定</summary>
        public int RepeatWeekday { get; private set; } = -1;
        public bool ReminderEnabled { get; private set; } = false;
        public int RemindDays { get; private set; } = 0;
        public int RemindHours { get; private set; } = 0;
        public int RemindMinutes { get; private set; } = 0;
        // 计时器
        public string TimerMode { get; private set; } = "none";
        public long TimerTargetSec { get; private set; } = 0;
        private bool _isUpdatingText = false;
        private bool _isFinished = false;

        // ══════════════════════════════════════════════
        // Win32 全局低级鼠标钩子（用于捕获对话框外部区域双击）
        // ══════════════════════════════════════════════
        private IntPtr _mouseHookHandle = IntPtr.Zero;
        private NativeMethods.LowLevelProc? _mouseHookProc;
        private DateTime _lastClickTime = DateTime.MinValue;
        private NativeMethods.POINT _lastClickPos;

        public EditDialog(string title = "编辑待办", string initialText = "")
        {
            InitializeComponent();
            if (DlgTitleText != null)
            {
                DlgTitleText.Text = title;
            }
            this.Title = title;
            InputBox.Text = initialText;
            InputBox.SelectAll();
            InputBox.Focus();
        }

        /// <summary>编辑已有待办：带入原有日程属性</summary>
        public EditDialog(string title, TodoItem item) : this(title, item.Title)
        {
            DueDatePicker.SelectedDate = item.DueDate;
            // 截止时间：沿用原有精确时刻；旧数据只有日期（0 点）时按当天 23:59 处理，避免打开后变成凌晨截止
            DueTimeBox.Text = item.DueDate.HasValue && item.DueDate.Value.TimeOfDay != TimeSpan.Zero
                ? item.DueDate.Value.ToString(@"HH\:mm")
                : "23:59";
            Priority = string.IsNullOrEmpty(item.Priority) ? "medium" : item.Priority;
            RepeatRule = string.IsNullOrEmpty(item.RepeatRule) ? "none" : item.RepeatRule;
            // 每周出现日：旧数据无此字段(-1)时，默认沿用截止日的星期几
            RepeatWeekday = item.RepeatWeekday >= 0 && item.RepeatWeekday <= 6
                ? item.RepeatWeekday
                : (item.DueDate.HasValue ? (int)item.DueDate.Value.DayOfWeek : 6);
            ReminderEnabled = item.ReminderEnabled;
            RemindDays = Math.Max(0, item.RemindDays);
            RemindHours = Math.Max(0, item.RemindHours);
            RemindMinutes = Math.Max(0, item.RemindMinutes);
            SelectComboByTag(PriorityCombo, Priority);
            SelectComboByTag(RepeatCombo, RepeatRule);
            SelectComboByTag(RepeatWeekdayCombo, RepeatWeekday.ToString());
            UpdateRepeatWeekdayVisibility();
            ReminderCheck.IsChecked = ReminderEnabled;
            RemindDaysBox.Text = RemindDays.ToString();
            RemindHoursBox.Text = RemindHours.ToString();
            RemindMinutesBox.Text = RemindMinutes.ToString();
            UpdateRemindLeadVisibility();
            // 计时器设置
            TimerMode = string.IsNullOrEmpty(item.TimerMode) ? "none" : item.TimerMode;
            TimerTargetSec = item.TimerTargetSec;
            SelectComboByTag(TimerModeCombo, TimerMode);
            if (TimerMode == "countdown" && TimerTargetSec > 0)
            {
                TimerHoursBox.Text = (TimerTargetSec / 3600).ToString();
                TimerMinutesBox.Text = ((TimerTargetSec % 3600) / 60).ToString();
                TimerSecondsBox.Text = (TimerTargetSec % 60).ToString();
            }
            UpdateTimerDurationVisibility();
        }

        private void TimerModeCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            UpdateTimerDurationVisibility();
        }

        /// <summary>选择"每周"时展开"每周几出现"下拉行</summary>
        private void RepeatCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            UpdateRepeatWeekdayVisibility();
        }

        private void UpdateRepeatWeekdayVisibility()
        {
            if (RepeatWeekdayRow == null || RepeatCombo == null) return;
            string? rule = (RepeatCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString();
            RepeatWeekdayRow.Visibility = rule == "weekly" ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>勾选「到期提醒」后才展开提前量输入行</summary>
        private void ReminderCheck_Changed(object sender, RoutedEventArgs e)
        {
            UpdateRemindLeadVisibility();
        }

        private void UpdateRemindLeadVisibility()
        {
            if (RemindLeadRow == null || ReminderCheck == null) return;
            RemindLeadRow.Visibility = (ReminderCheck.IsChecked ?? false)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void UpdateTimerDurationVisibility()
        {
            // InitializeComponent 期间 SelectionChanged 会先于 TimerDurationRow 创建触发，需判空
            if (TimerModeCombo == null || TimerDurationRow == null) return;
            string? mode = (TimerModeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString();
            TimerDurationRow.Visibility = mode == "countdown" ? Visibility.Visible : Visibility.Collapsed;
        }

        private long ParseTimerDuration()
        {
            int.TryParse(TimerHoursBox.Text.Trim(), out int h);
            int.TryParse(TimerMinutesBox.Text.Trim(), out int m);
            int.TryParse(TimerSecondsBox.Text.Trim(), out int s);
            if (h < 0) h = 0;
            if (m < 0) m = 0;
            if (s < 0) s = 0;
            long sec = (long)h * 3600 + (long)m * 60 + s;
            return sec > 0 ? sec : 25 * 60; // 默认 25 分钟
        }

        // ══════════════════════════════════════════════
        // 截止时间的智能识别（与事件编辑框保持同一套输入习惯）
        // 09:00 / 9:30 / 9点30 / 17时 / 930 / 9 均可
        // ══════════════════════════════════════════════
        private static bool TryParseDueTime(string? text, out TimeSpan result)
        {
            result = default;
            string s = (text ?? "").Trim();
            if (s.Length == 0) return false;

            // 1) 标准 时:分
            if (TimeSpan.TryParseExact(s, new[] { @"hh\:mm", @"h\:mm", @"hh:mm", @"h:mm" },
                    CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1))
            {
                result = t;
                return true;
            }

            // 2) 中文写法：9点 / 9点30 / 17时
            var cn = Regex.Match(s, @"^(\d{1,2})\s*[点时:：]\s*(\d{1,2})?\s*分?$");
            if (cn.Success)
            {
                int h = int.Parse(cn.Groups[1].Value);
                int m = cn.Groups[2].Success ? int.Parse(cn.Groups[2].Value) : 0;
                if (h >= 0 && h <= 23 && m >= 0 && m <= 59)
                {
                    result = new TimeSpan(h, m, 0);
                    return true;
                }
            }

            // 3) 纯数字：1~2 位按小时，3~4 位按 HHmm
            var digits = Regex.Match(s, @"^(\d{1,4})$");
            if (digits.Success)
            {
                string d = digits.Groups[1].Value;
                int h = d.Length <= 2 ? int.Parse(d) : int.Parse(d.Substring(0, d.Length - 2));
                int m = d.Length <= 2 ? 0 : int.Parse(d.Substring(d.Length - 2));
                if (h >= 0 && h <= 23 && m >= 0 && m <= 59)
                {
                    result = new TimeSpan(h, m, 0);
                    return true;
                }
            }
            return false;
        }

        /// <summary>失焦时把 "9"/"930" 规范化成 "09:00"/"09:30"，让用户直观看到识别结果</summary>
        private void DueTimeBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.TextBox box && TryParseDueTime(box.Text, out var t))
                box.Text = t.ToString(@"hh\:mm");
        }

        private void DueTimeBox_PreviewKeyDown(object sender, WinKey e)
        {
            if (e.Key == WinInput.Key.Enter)
            {
                CommitAndClose();
                e.Handled = true;
            }
        }

        /// <summary>把日期与时间合并成精确的截止时刻；时间无效时按 23:59</summary>
        private DateTime? CombineDueDate()
        {
            if (DueDatePicker.SelectedDate == null) return null;
            DateTime date = DueDatePicker.SelectedDate.Value.Date;
            TimeSpan time = TryParseDueTime(DueTimeBox.Text, out var t) ? t : new TimeSpan(23, 59, 0);
            return date.Add(time);
        }

        // 时长框只允许输入数字，避免白色无效字符与异常解析
        private static readonly Regex _digitsOnly = new(@"^\d*$", RegexOptions.Compiled);

        private void TimerNumBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !_digitsOnly.IsMatch(e.Text);
        }

        private void TimerNumBox_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetDataPresent(typeof(string)))
            {
                string text = (string)e.DataObject.GetData(typeof(string));
                if (!_digitsOnly.IsMatch(text)) e.CancelCommand();
            }
            else
            {
                e.CancelCommand();
            }
        }

        private static void SelectComboByTag(System.Windows.Controls.ComboBox combo, string tag)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is System.Windows.Controls.ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }

        private void SaveBtn_Click(object sender, RoutedEventArgs e)
        {
            CommitAndClose();
        }

        private void InstallMouseHook()
        {
            try
            {
                _mouseHookProc = MouseHookCallback;
                using var process = Process.GetCurrentProcess();
                using var module = process.MainModule;
                IntPtr hMod = module != null ? NativeMethods.GetModuleHandle(module.ModuleName) : IntPtr.Zero;
                _mouseHookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseHookProc, hMod, 0);
                if (_mouseHookHandle == IntPtr.Zero && hMod != IntPtr.Zero)
                {
                    System.Threading.Thread.Sleep(20);
                    _mouseHookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseHookProc, hMod, 0);
                }
            }
            catch
            {
                // 忽略钩子安装异常，窗口内双击与快捷键仍可作为保底
            }
        }

        private void UninstallMouseHook()
        {
            if (_mouseHookHandle != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_mouseHookHandle);
                _mouseHookHandle = IntPtr.Zero;
                _mouseHookProc   = null;
            }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_LBUTTONDOWN && !_isFinished)
            {
                var hookStruct = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                var now = DateTime.Now;
                double elapsedMs = (now - _lastClickTime).TotalMilliseconds;
                uint maxInterval = NativeMethods.GetDoubleClickTime();
                int maxDx = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXDOUBLECLK);
                int maxDy = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYDOUBLECLK);

                if (elapsedMs <= maxInterval &&
                    Math.Abs(hookStruct.pt.X - _lastClickPos.X) <= maxDx &&
                    Math.Abs(hookStruct.pt.Y - _lastClickPos.Y) <= maxDy)
                {
                    // 检测到全局鼠标左键双击：若双击在输入框 InputBox 内则放行，其余区域自动保存并关闭
                    var clickPt = hookStruct.pt;
                    _lastClickTime = DateTime.MinValue;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (IsPointInInputBox(clickPt)) return;
                        DiagnosticLogger.RecordStep("Todo.EditDialog", "双击非输入框区域保存并关闭");
                        CommitAndClose();
                    }));
                }
                else
                {
                    _lastClickTime = now;
                    _lastClickPos  = hookStruct.pt;
                }
            }

            return NativeMethods.CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
        }

        private void CommitAndClose()
        {
            if (_isFinished) return;
            _isFinished = true;

            ResultText = InputBox.Text.Trim();
            DueDate = CombineDueDate();
            Priority = (PriorityCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "medium";
            RepeatRule = (RepeatCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "none";
            // 每周出现日：仅 weekly 时读取下拉选择，其他重复规则写回 -1（未指定）
            RepeatWeekday = RepeatRule == "weekly"
                ? int.TryParse((RepeatWeekdayCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString(), out int wd) ? wd : -1
                : -1;
            ReminderEnabled = ReminderCheck.IsChecked ?? false;
            if (ReminderEnabled)
            {
                if (!int.TryParse(RemindDaysBox.Text.Trim(), out int rd) || rd < 0) rd = 0;
                if (!int.TryParse(RemindHoursBox.Text.Trim(), out int rh) || rh < 0) rh = 0;
                if (!int.TryParse(RemindMinutesBox.Text.Trim(), out int rm) || rm < 0) rm = 0;
                RemindDays = rd;
                RemindHours = rh;
                RemindMinutes = rm;
            }
            else
            {
                RemindDays = RemindHours = RemindMinutes = 0;
            }
            TimerMode = (TimerModeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "none";
            TimerTargetSec = TimerMode == "countdown" ? ParseTimerDuration() : 0;
            try
            {
                DialogResult = true;
            }
            catch
            {
                Close();
            }
        }

        private void CancelAndClose()
        {
            if (_isFinished) return;
            _isFinished = true;
            UninstallMouseHook();

            try
            {
                DialogResult = false;
            }
            catch
            {
                Close();
            }
        }

        // 标题栏拖动（单击才拖，双击交由全局处理保存）
        private void DlgTitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 1) NativeMethods.DragMoveWithBounds(this);
        }

        private void InputBox_PreviewKeyDown(object sender, WinKey e)
        {
            // Enter（无 Shift）：提交保存
            if (e.Key == WinInput.Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                CommitAndClose();
                e.Handled = true;
            }
            // Win+S 或 Ctrl+S：保存并关闭
            else if (e.Key == WinInput.Key.S &&
                     ((Keyboard.Modifiers & ModifierKeys.Windows) != 0 ||
                      (Keyboard.Modifiers & ModifierKeys.Control) != 0))
            {
                CommitAndClose();
                e.Handled = true;
            }
            // Ctrl+X：剪切后异步刷新 UI 避免文本残留
            else if (e.Key == WinInput.Key.X && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    InputBox.InvalidateVisual();
                }), System.Windows.Threading.DispatcherPriority.Input);
            }
            // Esc：取消关闭
            else if (e.Key == WinInput.Key.Escape)
            {
                CancelAndClose();
                e.Handled = true;
            }
        }

        // 窗口内部双击处理（排除输入框 InputBox 内部双击，保留双击选词等默认交互）
        private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount >= 2)
            {
                if (InputBox != null)
                {
                    var pos = e.GetPosition(InputBox);
                    if (pos.X >= 0 && pos.X <= InputBox.ActualWidth &&
                        pos.Y >= 0 && pos.Y <= InputBox.ActualHeight)
                    {
                        return;
                    }
                }
                DiagnosticLogger.RecordStep("Todo.EditDialog", "窗口内非输入框区域双击保存并关闭");
                CommitAndClose();
                e.Handled = true;
            }
        }

        private bool IsPointInInputBox(NativeMethods.POINT screenPt)
        {
            if (InputBox == null || !InputBox.IsVisible || InputBox.ActualWidth <= 0 || InputBox.ActualHeight <= 0)
                return false;
            try
            {
                var rel = InputBox.PointFromScreen(new System.Windows.Point(screenPt.X, screenPt.Y));
                return rel.X >= 0 && rel.X <= InputBox.ActualWidth &&
                       rel.Y >= 0 && rel.Y <= InputBox.ActualHeight;
            }
            catch
            {
                return false;
            }
        }

        private void InputBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_isUpdatingText) return;
            if (sender is System.Windows.Controls.TextBox textBox)
            {
                LimitTextVirtualLength(textBox);
            }
        }

        private void LimitTextVirtualLength(System.Windows.Controls.TextBox textBox)
        {
            var text = textBox.Text;
            var safeText = TextInputHelper.LimitTextVirtualLength(text, out bool isExceeded);
            // 仅当文本确实发生截断变更时才回写 TextBox.Text，避免打断中文 IME 组词与清空撤销栈
            if (isExceeded && !string.Equals(safeText, text, StringComparison.Ordinal))
            {
                _isUpdatingText = true;
                int caret = Math.Min(textBox.CaretIndex, safeText.Length);
                textBox.Text = safeText;
                textBox.CaretIndex = caret;
                _isUpdatingText = false;
            }
        }
    }
}
