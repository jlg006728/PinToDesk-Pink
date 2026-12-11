using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using PinToDesk.Common;
using PinToDesk.Models;
using PinToDesk.Services;

namespace PinToDesk.Common
{
    /// <summary>
    /// 已完成任务历史：按"凌晨4点为界"的自然日分组，可往回查阅每天完成了哪些日程。
    /// </summary>
    public partial class TodoHistoryWindow : Window
    {
        private readonly TodoArchiveService _archive;

        public TodoHistoryWindow(TodoArchiveService archive)
        {
            _archive = archive;
            InitializeComponent();
            Loaded += (s, e) => Refresh();
        }

        public void Refresh()
        {
            try
            {
                var all = _archive.GetArchived();
                var items = new List<TodoItem>();
                // 天：越近的越前；同一天内：越早完成的越前
                foreach (var group in all.GroupBy(i => DayBoundary.DayOf(i.CompletedAt ?? DateTime.MinValue))
                                         .OrderByDescending(g => g.Key))
                {
                    bool first = true;
                    foreach (var item in group.OrderBy(i => i.CompletedAt ?? DateTime.MinValue))
                    {
                        item.IsDayHeader = first;
                        first = false;
                        items.Add(item);
                    }
                }
                HistoryList.ItemsSource = items;
                CountText.Text = $"({all.Count})";
                UpdateStatistics(all);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("TodoArchive", $"刷新历史窗口失败: {ex.Message}");
            }
        }

        /// <summary>耗时复盘：今日/本周累计专注时长 + 重要任务耗时占比</summary>
        private void UpdateStatistics(System.Collections.Generic.List<TodoItem> all)
        {
            try
            {
                var today = DayBoundary.DayOf(DateTime.Now);
                var weekStart = DayBoundary.DayOf(DateTime.Now.AddDays(-6)); // 近7天
                long todaySec = 0, weekSec = 0, importantSec = 0, totalWithTimer = 0;

                foreach (var item in all.Where(i => i.CompletedAt.HasValue && i.HasTimer))
                {
                    long sec = item.GetElapsedSeconds();
                    var day = DayBoundary.DayOf(item.CompletedAt!.Value);
                    if (day == today) todaySec += sec;
                    if (day >= weekStart && day <= today)
                    {
                        weekSec += sec;
                        totalWithTimer += sec;
                        if (item.Priority == "high") importantSec += sec;
                    }
                }

                StatsToday.Text = $"今日专注 {FormatDuration(todaySec)}";
                StatsWeek.Text = $"近7天 {FormatDuration(weekSec)}";
                string ratio = totalWithTimer > 0
                    ? $"{importantSec * 100.0 / totalWithTimer:F0}%"
                    : "--";
                StatsImportant.Text = $"💖 重要任务耗时占比 {ratio}";
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Stats", $"统计失败: {ex.Message}");
            }
        }

        private static string FormatDuration(long sec)
        {
            if (sec <= 0) return "0m";
            long h = sec / 3600, m = (sec % 3600) / 60;
            return h > 0 ? $"{h}h {m}m" : $"{m}m";
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

        public void CloseSilently()
        {
            try { Close(); } catch { }
        }
    }
}
