using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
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
        [DllImport("user32.dll")]
        private static extern int GetDoubleClickTime();

        private readonly AgentNoticeService _service = new();
        private readonly ObservableCollection<AgentNotice> _notices = new();
        private readonly DispatcherTimer _timer;
        private MainWindow? _ownerTodo;
        private bool _internalHide = false;
        // 单击/双击区分：单击延迟到系统双击时间之后再执行，双击时取消
        private readonly DispatcherTimer _clickTimer;
        private AgentNotice? _pendingClick;
        private readonly SettingsManager? _settingsManager;

        // 自动弹出：首次刷新仅建立基线，之后新增的通知才触发弹出，避免历史通知打扰
        private bool _baselineInitialized = false;
        private readonly HashSet<long> _poppedNoticeIds = new();

        public AgentNoticeWindow(SettingsManager? settingsManager = null)
        {
            _settingsManager = settingsManager;
            InitializeComponent();
            NoticeList.ItemsSource = _notices;

            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            _timer.Tick += (s, e) => RefreshNotices();
            _timer.Start();

            // 单击延迟略长于系统双击判定时间（Win32 默认 500ms），确保双击删除不会被误判为打开
            int doubleClickMs = 500;
            try { doubleClickMs = GetDoubleClickTime(); } catch { }
            _clickTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(doubleClickMs + 100)
            };
            _clickTimer.Tick += ClickTimer_Tick;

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
                var newlyArrived = new List<AgentNotice>();
                foreach (var n in fresh)
                {
                    if (!existing.Contains(n.Id))
                    {
                        _notices.Add(n);
                        // 基线建立之后出现的才算"新到达"
                        if (_baselineInitialized) newlyArrived.Add(n);
                    }
                }

                // 首次刷新只记录现有通知，不弹出（避免启动/唤出时把历史通知全弹一遍）
                if (!_baselineInitialized)
                {
                    _baselineInitialized = true;
                    foreach (var n in fresh) _poppedNoticeIds.Add(n.Id);
                }

                CountText.Text = $"({_notices.Count})";
                EmptyPlaceholder.Visibility = _notices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                // 新通知自动唤出主窗口与侧边栏（可在设置中关闭）
                if (newlyArrived.Count > 0) AutoPopupFor(newlyArrived);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("AgentNotice", $"刷新通知失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 检测到新通知时自动唤出主窗口与侧边通知栏。
        /// 只在设置开启、且该通知尚未弹出过时执行，避免反复打扰。
        /// </summary>
        private void AutoPopupFor(List<AgentNotice> arrivals)
        {
            bool enabled = _settingsManager?.Settings.AgentNoticeAutoPopup ?? true;
            var freshOnes = arrivals.Where(n => !_poppedNoticeIds.Contains(n.Id)).ToList();
            if (freshOnes.Count == 0) return;
            foreach (var n in freshOnes) _poppedNoticeIds.Add(n.Id);
            if (!enabled || _ownerTodo == null) return;

            DiagnosticLogger.RecordStep("AgentNotice", $"检测到 {freshOnes.Count} 条新通知，自动唤出窗口");
            // 通过 Dispatcher 异步执行，避免在刷新计时回调中直接改焦点造成卡顿
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    _ownerTodo.EnsureVisible();
                    Reposition();
                    if (!IsVisible) Show();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.RecordStep("AgentNotice", $"自动弹出失败: {ex.Message}");
                }
            }));
        }

        /// <summary>单击：延迟执行，若在双击时间内收到第二次点击则由双击逻辑取消。</summary>
        private void NoticeList_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (NoticeList.SelectedItem is not AgentNotice notice) return;
            // 用 ClickCount 兜底：WPF 第二次点击 ClickCount==2，直接交给双击处理
            if (e.ClickCount >= 2) return;
            _pendingClick = notice;
            _clickTimer.Stop();
            _clickTimer.Start();
        }

        private void ClickTimer_Tick(object? sender, EventArgs e)
        {
            _clickTimer.Stop();
            var notice = _pendingClick;
            _pendingClick = null;
            if (notice == null || !_notices.Contains(notice)) return;
            AgentLaunchService.Open(notice);
        }

        private void NoticeList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // 双击优先：取消尚未执行的单击打开
            _clickTimer.Stop();
            _pendingClick = null;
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
