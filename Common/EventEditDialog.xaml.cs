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

        private static TimeSpan ParseTime(string text, TimeSpan fallback)
        {
            if (TimeSpan.TryParseExact(text.Trim(), new[] { @"hh\:mm", @"h\:mm", @"hh:mm", @"h:mm" },
                    CultureInfo.InvariantCulture, out var t))
                return t;
            return fallback;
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
            item.Title = title;
            item.EventDate = date;
            item.StartTime = ParseTime(StartBox.Text, new TimeSpan(9, 0, 0));
            item.EndTime = ParseTime(EndBox.Text, new TimeSpan(10, 0, 0));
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
