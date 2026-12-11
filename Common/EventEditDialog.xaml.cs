using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using PinToDesk.Models;
using DataObject = System.Windows.DataObject;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace PinToDesk.Common
{
    /// <summary>
    /// 事件编辑弹窗：新建/编辑事件（发生日期、开始/停止时间、提前提醒的天/时/分）。
    /// </summary>
    public partial class EventEditDialog : Window
    {
        public EventItem? Result { get; private set; }
        private readonly EventItem? _editing;
        private static readonly Regex DigitsOnly = new(@"^\d*$", RegexOptions.Compiled);

        public EventEditDialog(DateTime defaultDate, EventItem? editing = null)
        {
            _editing = editing;
            InitializeComponent();

            if (editing != null)
            {
                TitleLabel.Text = "编辑事件";
                TitleBox.Text = editing.Title;
                DatePicker.SelectedDate = editing.EventDate;
                StartBox.Text = editing.StartTime.ToString(@"hh\:mm");
                EndBox.Text = editing.EndTime.ToString(@"hh\:mm");
                RemindDaysBox.Text = editing.RemindDays.ToString();
                RemindHoursBox.Text = editing.RemindHours.ToString();
                RemindMinutesBox.Text = editing.RemindMinutes.ToString();
                NotesBox.Text = editing.Notes;
                SelectRepeatByTag(editing.RepeatRule);
            }
            else
            {
                TitleLabel.Text = "新建事件";
                DatePicker.SelectedDate = defaultDate;
            }

            // 数字框只允许输入数字
            RemindDaysBox.PreviewTextInput += DigitsOnly_PreviewTextInput;
            RemindHoursBox.PreviewTextInput += DigitsOnly_PreviewTextInput;
            RemindMinutesBox.PreviewTextInput += DigitsOnly_PreviewTextInput;
            DataObject.AddPastingHandler(RemindDaysBox, DigitsOnly_Paste);
            DataObject.AddPastingHandler(RemindHoursBox, DigitsOnly_Paste);
            DataObject.AddPastingHandler(RemindMinutesBox, DigitsOnly_Paste);
            RemindDaysBox.TextChanged += (_, _) => UpdatePreview();
            RemindHoursBox.TextChanged += (_, _) => UpdatePreview();
            RemindMinutesBox.TextChanged += (_, _) => UpdatePreview();

            // 时间输入框失焦自动规范化：09 → 09:00，避免用户误以为没生效
            StartBox.LostFocus += TimeBox_LostFocus;
            EndBox.LostFocus += TimeBox_LostFocus;
            UpdatePreview();

            TitleBox.Focus();
        }

        private void DigitsOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = !DigitsOnly.IsMatch(e.Text);
        }

        private void DigitsOnly_Paste(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetDataPresent(typeof(string)))
            {
                string text = (string)e.DataObject.GetData(typeof(string));
                if (!DigitsOnly.IsMatch(text)) e.CancelCommand();
            }
            else e.CancelCommand();
        }

        private int ParseNum(string text)
        {
            int.TryParse(text.Trim(), out int v);
            return Math.Max(0, v);
        }

        private void UpdatePreview()
        {
            int d = ParseNum(RemindDaysBox.Text), h = ParseNum(RemindHoursBox.Text), m = ParseNum(RemindMinutesBox.Text);
            var parts = new System.Collections.Generic.List<string>();
            if (d > 0) parts.Add($"{d}天");
            if (h > 0) parts.Add($"{h}小时");
            if (m > 0) parts.Add($"{m}分");
            RemindPreview.Text = parts.Count == 0 ? "⏰ 不提醒" : "⏰ 提前 " + string.Join(" ", parts) + " 提醒";
        }

        private void SelectRepeatByTag(string tag)
        {
            for (int i = 0; i < RepeatCombo.Items.Count; i++)
            {
                if (RepeatCombo.Items[i] is System.Windows.Controls.ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    RepeatCombo.SelectedIndex = i;
                    return;
                }
            }
            RepeatCombo.SelectedIndex = 0;
        }

        /// <summary>
        /// 智能时间解析：
        /// - "09:00"/"9:00"      → 09:00
        /// - "09"/"9"/"17"       → 09:00 / 09:00 / 17:00（纯数字按小时，分钟补 00）
        /// - "930"/"1730"        → 09:30 / 17:30（3~4 位数字按 HHmm）
        /// - "9点"/"9点30"/"17时" → 对应时间
        /// 完全无法识别时返回 false。
        /// </summary>
        private static bool TryParseTimeSmart(string text, out TimeSpan result)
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

            // 2) 中文写法：9点 / 9点30 / 9点30分 / 17时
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

            // 3) 纯数字：1~2 位按小时；3~4 位按 HHmm
            var digits = Regex.Match(s, @"^(\d{1,4})$");
            if (digits.Success)
            {
                string d = digits.Groups[1].Value;
                int h, m;
                if (d.Length <= 2)
                {
                    h = int.Parse(d);
                    m = 0;
                }
                else
                {
                    h = int.Parse(d.Substring(0, d.Length - 2));
                    m = int.Parse(d.Substring(d.Length - 2));
                }
                if (h >= 0 && h <= 23 && m >= 0 && m <= 59)
                {
                    result = new TimeSpan(h, m, 0);
                    return true;
                }
            }

            return false;
        }

        private static TimeSpan ParseTime(string text, TimeSpan fallback)
        {
            return TryParseTimeSmart(text, out var t) ? t : fallback;
        }

        // 时间框失焦时规范化显示：把 "12" 变成 "12:00"，让用户直观看到识别结果
        private void TimeBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.TextBox box && TryParseTimeSmart(box.Text, out var t))
                box.Text = t.ToString(@"hh\:mm");
        }

        private void SaveBtn_Click(object sender, RoutedEventArgs e)
        {
            string title = TitleBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(title))
            {
                MessageBox.Show("请填写事件名称", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                TitleBox.Focus();
                return;
            }

            DateTime date = DatePicker.SelectedDate ?? DateTime.Today;
            var item = _editing ?? new EventItem();
            string repeat = (RepeatCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() ?? "none";
            item.RepeatRule = repeat;
            if (repeat != "none" && item.SeriesId == Guid.Empty) item.SeriesId = Guid.NewGuid();
            item.Title = title;
            item.EventDate = date;
            // 编辑时若输入无法识别，保留原时间而不是回退到默认值（避免"改了却没生效"的错觉）
            item.StartTime = ParseTime(StartBox.Text, _editing?.StartTime ?? new TimeSpan(9, 0, 0));
            item.EndTime = ParseTime(EndBox.Text, _editing?.EndTime ?? new TimeSpan(10, 0, 0));
            item.RemindDays = ParseNum(RemindDaysBox.Text);
            item.RemindHours = ParseNum(RemindHoursBox.Text);
            item.RemindMinutes = ParseNum(RemindMinutesBox.Text);
            item.Notes = NotesBox.Text.Trim();

            Result = item;
            DialogResult = true;
            Close();
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                Close();
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }
    }
}
