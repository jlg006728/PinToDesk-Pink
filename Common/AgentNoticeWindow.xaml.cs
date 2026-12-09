using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using PinToDesk.Models;
using PinToDesk.Services;

namespace PinToDesk.Common
{
    /// <summary>
    /// 侧边 Agent 任务通知面板：跟随待办主窗口显示/隐藏，按完成时间升序展示各 Agent 的任务完成通知；
    /// 双击某条即标记本地"已处理"并移除，不影响 Windows 通知中心原始数据。
    /// </summary>
    public partial class AgentNoticeWindow : Window
    {
        private readonly AgentNoticeService _service = new();
        private readonly ObservableCollection<AgentNotice> _notices = new();
        private readonly DispatcherTimer _timer;
        private MainWindow? _ownerTodo;
        private bool _internalHide = false;

        public AgentNoticeWindow()
        {
            InitializeComponent();
            NoticeList.ItemsSource = _notices;

            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            _timer.Tick += (s, e) => RefreshNotices();
            _timer.Start();

            Loaded += (s, e) => RefreshNotices();
        }

        /// <summary>绑定待办主窗口，使其移动/缩放/显隐时侧边栏同步</summary>
        public void BindOwner(MainWindow owner)
        {
            if (_ownerTodo != null)
            {
                _ownerTodo.LocationChanged -= Owner_LocationChanged;
                _ownerTodo.SizeChanged -= Owner_SizeChanged;
                _ownerTodo.IsVisibleChanged -= Owner_IsVisibleChanged;
            }

            _ownerTodo = owner;
            _ownerTodo.LocationChanged += Owner_LocationChanged;
            _ownerTodo.SizeChanged += Owner_SizeChanged;
            _ownerTodo.IsVisibleChanged += Owner_IsVisibleChanged;
        }

        private void Owner_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_internalHide) return;
            bool visible = (bool)e.NewValue;
            if (visible)
            {
                Reposition();
                if (!IsVisible) Show();
                RefreshNotices();
                DiagnosticLogger.RecordStep("AgentNotice", $"侧边栏随主窗显示，当前 {_notices.Count} 条");
            }
            else
            {
                if (IsVisible) Hide();
                DiagnosticLogger.RecordStep("AgentNotice", "侧边栏随主窗隐藏");
            }
        }

        private void Owner_LocationChanged(object? sender, EventArgs e) => Reposition();
        private void Owner_SizeChanged(object sender, SizeChangedEventArgs e) => Reposition();

        /// <summary>把侧边栏放到待办窗口左侧（空间不够则右侧），顶部对齐</summary>
        private void Reposition()
        {
            if (_ownerTodo == null || !_ownerTodo.IsVisible) return;

            double gap = 10;
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = _ownerTodo.ActualHeight > 0 ? _ownerTodo.ActualHeight : _ownerTodo.Height;

            var area = System.Windows.Forms.Screen.FromHandle(
                new WindowInteropHelper(_ownerTodo).Handle).WorkingArea;
            double scale = 1.0;
            try { scale = NativeMethods.GetScaleForPoint(area.Left + 1, area.Top + 1); } catch { }
            double sl = area.Left / scale, st = area.Top / scale;
            double sr = (area.Right) / scale, sb = (area.Bottom) / scale;

            double left = _ownerTodo.Left - w - gap;
            if (left < sl)
            {
                left = _ownerTodo.Left + _ownerTodo.ActualWidth + gap;
                if (left + w > sr) left = Math.Max(sl, sr - w - 4);
            }

            Left = left;
            Top = Math.Max(st, Math.Min(_ownerTodo.Top, sb - 120));
            Height = Math.Max(200, h);
        }

        private void RefreshNotices()
        {
            try
            {
                var fresh = _service.ReadNotices();
                var freshIds = fresh.Select(n => n.Id).ToHashSet();

                // 移除已处理（本地标记后服务不再返回）
                for (int i = _notices.Count - 1; i >= 0; i--)
                {
                    if (!freshIds.Contains(_notices[i].Id)) _notices.RemoveAt(i);
                }

                // 增量加入新通知（保留已有项的 UI 状态，避免闪烁）
                var existing = _notices.Select(n => n.Id).ToHashSet();
                foreach (var n in fresh)
                {
                    if (!existing.Contains(n.Id)) _notices.Add(n);
                }

                CountText.Text = $"({_notices.Count})";
                EmptyPlaceholder.Visibility = _notices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("AgentNotice", $"刷新通知失败: {ex.Message}");
            }
        }

        private void NoticeList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (NoticeList.SelectedItem is not AgentNotice notice) return;
            _service.MarkHandled(notice.Id);
            _notices.Remove(notice);
            CountText.Text = $"({_notices.Count})";
            EmptyPlaceholder.Visibility = _notices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            DiagnosticLogger.RecordStep("AgentNotice", $"标记已处理 Id={notice.Id}");
        }

        private void RefreshBtn_Click(object sender, RoutedEventArgs e) => RefreshNotices();

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            // 仅收起侧边栏，不关闭待办主窗；下次 Ctrl+D 唤出时随主窗一起回来
            Hide();
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // 关闭走"隐藏"，防止误关后主窗再唤出时侧边栏缺席
            e.Cancel = true;
            _internalHide = true;
            Hide();
            _internalHide = false;
        }

        public void CloseSilently()
        {
            _timer.Stop();
            _internalHide = true;
            try { Close(); } catch { }
        }
    }
}
