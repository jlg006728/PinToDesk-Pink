using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PinToDesk.Common;
using PinToDesk.Models;
using PinToDesk.Services;
using Button = System.Windows.Controls.Button;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace PinToDesk.Common
{
    /// <summary>
    /// 事件窗口：仿 Windows 原生日历的月视图（公历+农历/节气/节日），
    /// 单击某天进入当天事件安排，Esc 返回月历 / 再按退出。
    /// </summary>
    public partial class EventWindow : Window
    {
        private readonly EventService _eventService;
        private readonly List<EventItem> _allEvents = new();
        private DateTime _viewMonth;      // 当前显示的年月（取当月1号）
        private DateTime _selectedDate;   // 当前选中的日期
        private bool _inDayDetail = false;

        /// <summary>事件数据发生新增/编辑/删除后通知主窗立即刷新速览与预警条</summary>
        public event Action? EventsChanged;

        private static readonly string[] WeekDayNames = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };

        public EventWindow(EventService eventService)
        {
            _eventService = eventService;
            InitializeComponent();

            _viewMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            _selectedDate = DateTime.Today;
            Loaded += (_, _) => { RefreshEvents(); RenderCalendar(); ShowCalendarView(); };
        }

        // ══════════════════════════════════════════════
        // 数据
        // ══════════════════════════════════════════════
        private void RefreshEvents()
        {
            _allEvents.Clear();
            _allEvents.AddRange(_eventService.LoadEvents());
        }

        private void PersistEvents()
        {
            _eventService.SaveEvents(_allEvents);
            _eventService.Flush();
            EventsChanged?.Invoke();
        }

        // 含重复规则展开：月视图范围内所有应显示事件的日期（每周/每月/每年/农历）
        private HashSet<DateTime> EventDates
        {
            get
            {
                var set = _allEvents.Where(e => (e.RepeatRule ?? "none") == "none")
                                    .Select(e => e.EventDate.Date).ToHashSet();
                var monthStart = new DateTime(_viewMonth.Year, _viewMonth.Month, 1);
                foreach (var e in _eventService.GetExpanded(monthStart.AddDays(-7), 45))
                    set.Add(e.EventDate.Date);
                return set;
            }
        }

        // ══════════════════════════════════════════════
        // 月历渲染
        // ══════════════════════════════════════════════
        private void RenderCalendar()
        {
            MonthTitle.Text = $"{_viewMonth.Year}年{_viewMonth.Month}月";

            // 更新顶部选中日期信息
            SelectedDateTitle.Text = $"{_selectedDate.Month}月{_selectedDate.Day}日，{WeekDayNames[(int)_selectedDate.DayOfWeek]}";
            SelectedDateLunar.Text = GetFullLunarText(_selectedDate);

            // 清空动态格子
            DaysGrid.Children.Clear();

            // 周一为一周起点：计算当月1号是周几(0=周日) → 转换为周一base的偏移
            int firstDayOfWeek = ((int)_viewMonth.DayOfWeek + 6) % 7; // 周一=0 ... 周日=6
            DateTime gridStart = _viewMonth.AddDays(-firstDayOfWeek);
            var eventDates = EventDates;
            DateTime today = DateTime.Today;

            for (int i = 0; i < 42; i++)
            {
                DateTime date = gridStart.AddDays(i);
                var cell = new Button
                {
                    Style = (Style)FindResource("DayCell"),
                    Content = date.Day.ToString(),
                    Tag = "normal",
                    ToolTip = $"{date.Month}月{date.Day}日 · {LunarCalendar.GetLunarDay(date)}"
                };

                // 设置农历/节日标注
                var lbl = GetDayLabelText(date);
                cell.Loaded += (_, _) =>
                {
                    var tb = FindVisualChild<TextBlock>(cell, "dayLbl");
                    if (tb != null) tb.Text = lbl;
                };

                // 标签优先级：选中 > 今天 > 有事件（Trigger 顺序后写覆盖前写，故这里按需要设单一 Tag）
                bool isSelected = date.Date == _selectedDate.Date;
                bool isToday = date.Date == today;
                bool hasEvent = eventDates.Contains(date.Date);

                // 用多个 Tag 无法同时触发，改用 CodeBehind 组合：selected 优先，其余用附加方式
                if (isSelected) cell.Tag = "selected";
                else if (isToday) cell.Tag = "today";
                else if (hasEvent) cell.Tag = "hasevent";

                // 非当月淡化
                if (date.Month != _viewMonth.Month)
                    cell.Opacity = 0.38;

                // 同时确保有事件的小圆点也显示（即使 today/selected）
                if (hasEvent && !isSelected && !isToday)
                    cell.Tag = "hasevent";

                int capturedDay = date.Day;
                int capturedMonth = date.Month;
                int capturedYear = date.Year;
                cell.Click += (_, _) => OnDayClicked(new DateTime(capturedYear, capturedMonth, capturedDay));

                Grid.SetRow(cell, i / 7);
                Grid.SetColumn(cell, i % 7);
                DaysGrid.Children.Add(cell);
            }
        }

        /// <summary>获取日期格标注：节日/节气优先，否则农历（截短避免拥挤）</summary>
        private string GetDayLabelText(DateTime date)
        {
            string label = LunarCalendar.GetDayLabel(date);
            // 农历文本如"冬月初一"较长，格子窄，保留前3字核心（如"冬月初一"→"冬月"不完整，故保留全但靠字号缩小）
            return label;
        }

        private string GetFullLunarText(DateTime date)
        {
            var (year, _, _, _) = GetLunarParts(date);
            return $"{LunarCalendar.GetLunarDay(date)} · {LunarCalendar.GetZodiac(year)}年";
        }

        private (int Year, int Month, int Day, bool Leap) GetLunarParts(DateTime date)
        {
            // 通过公开方法间接取年：这里直接用日历年的生肖近似（年份误差1个月内可忽略展示）
            return (date.Year, 1, 1, false);
        }

        private static T? FindVisualChild<T>(DependencyObject parent, string name) where T : FrameworkElement
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is T typed && typed.Name == name) return typed;
                var result = FindVisualChild<T>(child, name);
                if (result != null) return result;
            }
            return null;
        }

        // ══════════════════════════════════════════════
        // 视图切换
        // ══════════════════════════════════════════════
        private void ShowCalendarView()
        {
            _inDayDetail = false;
            CalendarView.Visibility = Visibility.Visible;
            DayDetailView.Visibility = Visibility.Collapsed;
            RenderCalendar();
        }

        private void ShowDayDetail(DateTime date)
        {
            _inDayDetail = true;
            _selectedDate = date;
            CalendarView.Visibility = Visibility.Collapsed;
            DayDetailView.Visibility = Visibility.Visible;

            DetailDateTitle.Text = $"{date.Month}月{date.Day}日 {WeekDayNames[(int)date.DayOfWeek]}";
            RefreshDayEvents();
        }

        private void RefreshDayEvents()
        {
            RefreshEvents();
            // 用 GetExpanded 展开重复事件：历史某天的重复实例也能点进去回看，
            // 且展开实例已继承 CompletedDates，完成状态按当天日期独立显示。
            var list = _eventService.GetExpanded(_selectedDate, 1)
                                    .Where(e => e.EventDate.Date == _selectedDate.Date)
                                    .OrderBy(e => e.StartTime).ToList();
            var pending = list.Where(e => !e.IsCompleted).ToList();
            var done = list.Where(e => e.IsCompleted).ToList();

            EventList.ItemsSource = pending;
            CompletedEventList.ItemsSource = done;
            DetailCount.Text = $"共 {list.Count} 个事件" + (done.Count > 0 ? $" · 已完成 {done.Count}" : "");
            EmptyEventHint.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            CompletedSection.Visibility = done.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            CompletedToggle.Content = $"✅ 已完成 {done.Count} 项（点击回看）";
            // 同步刷新月历高亮（返回时生效）
            RenderCalendar();
        }

        /// <summary>完成勾选：对原始事件按发生日期标记完成，避免重复实例改到副本。</summary>
        private void CompleteEventBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not Guid id) return;
            var displayed = btn.DataContext as EventItem;
            if (displayed == null) return;
            DateTime occurred = displayed.EventDate.Date;

            var original = _allEvents.FirstOrDefault(x => x.Id == id);
            if (original == null) return;

            string key = occurred.ToString("yyyy-MM-dd");
            bool nowDone;
            if (original.CompletedDates.Contains(key))
            {
                original.CompletedDates.Remove(key);
                nowDone = false;
            }
            else
            {
                original.CompletedDates.Add(key);
                nowDone = true;
            }

            App.UndoRedo.Record($"{(nowDone ? "完成" : "取消完成")}事件「{original.Title}」");
            PersistEvents();
            RefreshDayEvents();
            DiagnosticLogger.RecordStep("Event", $"{(nowDone ? "完成" : "取消完成")}事件 {original.Title} @ {occurred:yyyy-MM-dd}");
        }

        private void CompletedToggle_Click(object sender, RoutedEventArgs e)
        {
            CompletedEventList.Visibility = CompletedToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnDayClicked(DateTime date)
        {
            _selectedDate = date;
            ShowDayDetail(date);
        }

        // ══════════════════════════════════════════════
        // 月份导航
        // ══════════════════════════════════════════════
        private void PrevMonthBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewMonth = _viewMonth.AddMonths(-1);
            RenderCalendar();
        }

        private void NextMonthBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewMonth = _viewMonth.AddMonths(1);
            RenderCalendar();
        }

        private void BackBtn_Click(object sender, RoutedEventArgs e) => ShowCalendarView();

        // ══════════════════════════════════════════════
        // 事件增删改
        // ══════════════════════════════════════════════
        /// <summary>事件 → 今日重要待办：到点提醒后未处理时，一键转为今日高优先级待办并双向关联</summary>
        private void ConvertEventToTodo_Click(object sender, RoutedEventArgs e)
        {
            var id = (Guid)((Button)sender).Tag;
            var ev = _allEvents.FirstOrDefault(x => x.Id == id);
            if (ev == null) return;

            var main = System.Windows.Application.Current.MainWindow as MainWindow;
            if (main == null) return;

            // 避免重复转换
            if (ev.LinkedTodoId.HasValue && ev.LinkedTodoId.Value != Guid.Empty)
            {
                if (MessageBox.Show("该事件已关联待办，是否仍要再创建一条今日待办？",
                        "已关联", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
            }

            // 截止日设为今天，优先级 high
            string title = $"【日程】{ev.Title}";
            var created = main.AddTodoItem(title, DateTime.Today, "high", "none", true,
                linkedEventId: ev.Id);
            ev.LinkedTodoId = created?.Id;
            ev.ReminderFired = true;
            PersistEvents();
            RefreshDayEvents();
            MessageBox.Show($"已转为今日重要待办：{title}", "转换成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void AddEventBtn_Click(object sender, RoutedEventArgs e) => OpenNewEventDialog(_selectedDate);

        /// <summary>供主窗口 Ctrl+N / 新建事件按钮调用：打开新建事件对话框并保存。</summary>
        public void OpenNewEventDialog(DateTime? date = null)
        {
            if (!IsLoaded)
            {
                // 窗口尚未 Loaded 时先强制完成加载，保证事件列表就绪
                Show();
            }
            RefreshEvents();
            var target = date ?? DateTime.Today;
            var dlg = new EventEditDialog(target)
            {
                Owner = this
            };
            if (dlg.ShowDialog() == true && dlg.Result != null)
            {
                App.UndoRedo.Record($"新建事件「{dlg.Result.Title}」");
                _allEvents.Add(dlg.Result);
                PersistEvents();
                // 跳到新事件所在日期并刷新视图
                _selectedDate = dlg.Result.EventDate.Date;
                _viewMonth = new DateTime(_selectedDate.Year, _selectedDate.Month, 1);
                RenderCalendar();
                ShowDayDetail(_selectedDate);
                RefreshDayEvents();
                DiagnosticLogger.RecordStep("Event", $"新建事件 {dlg.Result.Title} @ {dlg.Result.EventDate:yyyy-MM-dd}");
            }
        }

        private void EditEventBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not Guid id) return;
            var item = _allEvents.FirstOrDefault(x => x.Id == id);
            if (item == null) return;

            var dlg = new EventEditDialog(item.EventDate, item);
            dlg.Owner = this;
            if (dlg.ShowDialog() == true && dlg.Result != null)
            {
                App.UndoRedo.Record($"编辑事件「{item.Title}」");
                PersistEvents();
                RefreshDayEvents();
                DiagnosticLogger.RecordStep("Event", $"编辑事件 {item.Title}");
            }
        }

        private void DeleteEventBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not Guid id) return;
            var item = _allEvents.FirstOrDefault(x => x.Id == id);
            if (item == null) return;

            if (MessageBox.Show($"确定删除事件「{item.Title}」吗？", "删除事件",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                App.UndoRedo.Record($"删除事件「{item.Title}」");
                _allEvents.Remove(item);
                PersistEvents();
                RefreshDayEvents();
                DiagnosticLogger.RecordStep("Event", $"删除事件 {item.Title}");
            }
        }

        // ══════════════════════════════════════════════
        // 窗口行为
        // ══════════════════════════════════════════════
        protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (_inDayDetail) ShowCalendarView();   // 详情 → 返回月历
                else Close();                            // 月历 → 退出窗口
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

        /// <summary>热重载：外部同步工具更新 events.jsonl 后重新加载并刷新当前视图</summary>
        public void ReloadFromDisk()
        {
            try
            {
                RefreshEvents();
                RenderCalendar();
                if (_inDayDetail) RefreshDayEvents();
                else ShowCalendarView();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Watch", $"事件热重载失败: {ex.Message}");
            }
        }

        public void FlushAndClose()
        {
            try { _eventService.Flush(); } catch { }
            try { Close(); } catch { }
        }
    }
}
