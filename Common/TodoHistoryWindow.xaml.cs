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
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("TodoArchive", $"刷新历史窗口失败: {ex.Message}");
            }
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
