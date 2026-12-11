using System;
using System.Windows;
using System.Windows.Input;
using PinToDesk.Models;
using PinToDesk.Services;

namespace PinToDesk.Common
{
    /// <summary>
    /// 全局极速录入浮窗：Alt+Space 在屏幕上方弹出单行输入框，支持自然语言解析，
    /// 回车即写入待办并消失，不打断当前工作流。
    /// 例："明天 15:00 提交实验报告 !重要 #45m"
    /// </summary>
    public partial class QuickCaptureWindow : Window
    {
        private readonly MainWindow _ownerTodo;

        public QuickCaptureWindow(MainWindow owner)
        {
            _ownerTodo = owner;
            InitializeComponent();
            PlaceTopCenter();
        }

        private void PlaceTopCenter()
        {
            try
            {
                var area = System.Windows.SystemParameters.WorkArea;
                Left = area.Left + (area.Width - Width) / 2;
                Top = area.Top + Math.Min(120, area.Height * 0.18);
            }
            catch { }
        }

        /// <summary>弹出并聚焦输入框</summary>
        public void ShowCapture()
        {
            InputBox.Text = string.Empty;
            PlaceTopCenter();
            Show();
            Activate();
            InputBox.Focus();
        }

        private void InputBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                Commit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Hide();
                e.Handled = true;
            }
        }

        private void Commit()
        {
            string input = InputBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(input))
            {
                Hide();
                return;
            }

            var parsed = QuickCaptureParser.Parse(input);

            // 带日程关键词 + 日期/时间的输入（如"大后天中午有羽毛球赛"）识别为事件
            if (parsed.IsEvent && parsed.EventDate.HasValue)
            {
                _ownerTodo.AddEventQuick(parsed.Title, parsed.EventDate.Value,
                    parsed.EventStartTime, parsed.EventEndTime);
                Hide();
                return;
            }

            var created = _ownerTodo.AddTodoItem(
                parsed.Title,
                parsed.DueDate,
                parsed.Priority,
                parsed.RepeatRule,
                parsed.ReminderEnabled,
                parsed.TimerMode,
                parsed.TimerTargetSec);
            if (created != null && parsed.SubTasks.Count > 0)
            {
                foreach (var st in parsed.SubTasks) created.SubTasks.Add(st);
                created.SubTasksExpanded = true;
                _ownerTodo.PersistTimerState();
            }

            DiagnosticLogger.RecordStep("QuickCapture", $"录入「{parsed.Title}」截止={parsed.DueDate:yyyy-MM-dd HH:mm} 优先级={parsed.Priority} 计时={parsed.TimerMode}/{parsed.TimerTargetSec}s 子任务={parsed.SubTasks.Count}");
            Hide();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            e.Cancel = true;
            Hide();
        }

        public void CloseSilently()
        {
            try { Close(); } catch { }
        }
    }
}
