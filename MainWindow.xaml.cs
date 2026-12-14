using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PinToDesk.Common;
using PinToDesk.Models;
using PinToDesk.Services;
using WinPoint  = System.Windows.Point;
using WinMouse  = System.Windows.Input.MouseEventArgs;
using WinButton = System.Windows.Controls.Button;
using WinPanel  = System.Windows.Controls.Panel;

namespace PinToDesk
{
    /// <summary>主页"未来几天事件"速览条目的轻量显示模型</summary>
    public sealed class EventBrief
    {
        public string DayLabel { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
    }

    public partial class MainWindow : Window
    {
        private readonly ObservableCollection<TodoItem> _items = new();
        // 列表视图：用 Filter 隐藏"每周指定星期出现、但当前周的出现日还未到"的实例。
        // 数据仍留在 _items（排序/归档/持久化/提醒逻辑不变），只在 UI 层不显示，
        // 从而防止连点第二次误勾到刚生成的下一期。
        private ICollectionView? _todoView;
        private readonly TodoService _todoService;
        private readonly TodoArchiveService _todoArchiveService;
        private readonly RecycleBinService _recycleBinService;
        private readonly EventService _eventService;
        private readonly SettingsManager _settingsManager;
        private TodoHistoryWindow? _todoHistoryWindow;
        private EventWindow? _eventWindow;

        public RecycleBinService RecycleBinService => _recycleBinService;

        // 拖拽平滑排序动画状态
        private WinPoint _dragStartPos;
        private WinPoint _lastMousePos;
        private TodoItem? _dragItem;
        private System.Windows.Controls.ListViewItem? _dragContainer;
        private bool _isDragging = false;
        // 双击：在隧道阶段用 ClickCount 判定，防止被拖拽分支的 e.Handled 吞掉冒泡的 MouseDoubleClick
        private long _lastDoubleClickTick = 0;
        private int _dragStartIndex = -1;
        private int _targetDropIndex = -1;
        private double _dragGrabOffsetY = 0;
        private double _dragStartContainerTopInList = 0;
        private double _dragStartScrollOffset = 0;
        private ScrollViewer? _todoScrollViewer;
        private DispatcherTimer? _autoScrollTimer;
        private double _autoScrollVelocity = 0;
        private readonly List<(double Top, double Height)> _itemInitialBounds = new();

        // 置顶 / 穿透（严格联动状态）
        private bool _isPinned      = false;
        private bool _isPassThrough = false;
        // 标题栏按钮是否常显：普通模式常显（避免用户看不到入口），穿透模式仅在悬停时浮现
        private bool _titleButtonsAlwaysVisible = true;

        // 托盘引用（用于任务栏重建时恢复托盘图标）
        private TrayHelper? _tray;
        public void SetTray(TrayHelper tray) => _tray = tray;

        // 日程：每分钟刷新倒计时并检查到期提醒
        private readonly DispatcherTimer _reminderTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        // 计时器：每秒刷新正计时/倒计时显示
        private readonly DispatcherTimer _timerTick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly HashSet<Guid> _remindedItems = new();

        // 今日日程预警条：缓存当日事件，避免每秒读磁盘
        private readonly List<EventItem> _todayAgendaEvents = new();
        private DateTime _agendaCacheDay = DateTime.MinValue;

        // 主页下方"未来几天事件"速览：常驻提示，避免用户忘记近期安排
        private readonly ObservableCollection<EventBrief> _upcomingEvents = new();
        private DateTime _upcomingCacheDay = DateTime.MinValue;

        // 悬浮迷你胶囊：主面板隐藏时显示当前计时任务
        private MiniCapsuleWindow? _miniCapsule;

        private const int WM_SHOWWINDOW = 0x0018;
        private const int WM_WINDOWPOSCHANGING = 0x0046;
        private const int SWP_HIDEWINDOW = 0x0080;
        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MINIMIZE = 0xF020;

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x;
            public int y;
            public int cx;
            public int cy;
            public uint flags;
        }

        private bool _isExplicitlyHiding = false;

        public void SafeHide()
        {
            _isExplicitlyHiding = true;
            try
            {
                StopPassThroughMonitor();
                Hide();
                // 主窗隐藏时把本应用的其他可见窗口一起收起（完成历史/事件/偏好设置/关于/速录/通知栏）。
                // 这些窗口此前是独立的，主窗 Hide 不会级联，导致 Ctrl+D 后它们仍浮在桌面上。
                HideOwnSubWindows();
            }
            finally
            {
                _isExplicitlyHiding = false;
            }
        }

        /// <summary>
        /// 判断某个 HWND 是否属于本应用自己的窗口（含完成历史、事件、通知栏等附属窗口）。
        /// Ctrl+D 的遮挡探测中，自己的子窗口盖在主窗上不应被误判成"被外部应用遮挡"
        /// ——那会走置顶分支而不是隐藏，正是"隐藏后仍有窗口残留"的根因。
        /// </summary>
        private static bool IsOwnAppWindow(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            try
            {
                foreach (Window w in System.Windows.Application.Current.Windows)
                {
                    if (w == null || !w.IsLoaded) continue;
                    var wh = new WindowInteropHelper(w).Handle;
                    if (wh != IntPtr.Zero && wh == h) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 隐藏本应用除主窗外的所有可见窗口。迷你胶囊单独管理（主窗隐藏后可能正需要它显示计时），故跳过。
        /// </summary>
        private void HideOwnSubWindows()
        {
            try
            {
                foreach (Window w in System.Windows.Application.Current.Windows.Cast<Window>().ToList())
                {
                    if (ReferenceEquals(w, this)) continue;
                    if (w is MiniCapsuleWindow) continue;
                    if (w.IsVisible) w.Hide();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Window", $"隐藏附属窗口失败: {ex.Message}");
            }
        }

        private void MainWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if ((bool)e.NewValue)
            {
                if (_isPassThrough)
                {
                    StartPassThroughMonitor();
                }
                // 主窗重新显示：收起胶囊，并同步一次未来事件速览（确保打开即见最新安排）
                _miniCapsule?.Hide();
                RefreshUpcomingEvents();
            }
            else
            {
                StopPassThroughMonitor();
                // 主窗隐藏：若有正在计时的任务，显示胶囊
                UpdateMiniCapsule();
            }
        }

        /// <summary>按当前设置与可见性，更新迷你胶囊的显示内容与显隐</summary>
        private void UpdateMiniCapsule()
        {
            bool enabled = _settingsManager.Settings.MiniCapsuleEnabled;
            var running = _items.FirstOrDefault(i => i.HasTimer && i.TimerRunning);
            if (!enabled || IsVisible || running == null)
            {
                _miniCapsule?.Hide();
                return;
            }
            if (_miniCapsule == null)
            {
                _miniCapsule = new MiniCapsuleWindow(this);
            }
            _miniCapsule.Bind(running);
        }

        /// <summary>供迷你胶囊暂停/继续按钮调用，持久化计时状态</summary>
        public void PersistTimerState()
        {
            _todoService.SaveTodos(_items);
            UpdateMiniCapsule();
        }

        /// <summary>供 Agent 通知侧边栏等调用托盘气泡提醒</summary>
        public void ShowBalloon(string title, string text)
        {
            _tray?.ShowBalloon(title, text);
        }

        /// <summary>
        /// 本机托盘气泡 + 可选微信推送。始终先弹本机气泡；
        /// 微信推送为异步 fire-and-forget，失败绝不影响提醒主流程。
        /// </summary>
        private void ShowBalloonAndPush(string title, string text)
        {
            _tray?.ShowBalloon(title, text);

            try
            {
                var settings = _settingsManager.Settings;
                if (!settings.WechatPushEnabled || string.IsNullOrWhiteSpace(settings.WechatPushKey))
                {
                    return;
                }
                _ = PinToDesk.Services.WechatPushService.SendAsync(settings, title, text);
            }
            catch
            {
                // 微信推送失败不影响本机提醒
            }
        }

        // ══════════════════════════════════════════════
        // 构造函数
        // ══════════════════════════════════════════════
        public MainWindow(SettingsManager settingsManager)
        {
            InitializeComponent();
            _settingsManager = settingsManager;

            // 监听窗口可见性切换以启停穿透监听器
            IsVisibleChanged += MainWindow_IsVisibleChanged;

            // 确保窗口句柄创建并立即挂钩 WndProc，确保 Win+D 等底层拦截从第一毫秒起生效
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            var hwndSource = HwndSource.FromHwnd(hwnd);
            hwndSource?.AddHook(WndProc);

            _todoService = new TodoService();
            _todoArchiveService = new TodoArchiveService();
            _recycleBinService = new RecycleBinService(_settingsManager);
            _eventService = new EventService();
            foreach (var item in _todoService.LoadTodos())
                _items.Add(item);
            // 启动时把"完成日已过去"（跨过凌晨4点）的已完成任务归档，不在列表显示
            if (_todoArchiveService.ArchiveFinished(_items) > 0)
                _todoService.SaveTodos(_items);
            // 已完成项沉底并按完成时间排序
            if (SortCompletedToBottom())
                _todoService.SaveTodos(_items);
            TodoList.ItemsSource = _items;
            // 配置"每周指定星期出现"的显示过滤：未到出现日的实例不显示/不可勾选
            _todoView = CollectionViewSource.GetDefaultView(TodoList.ItemsSource);
            _todoView.Filter = TodoVisibleFilter;
            _todoView.Refresh();

            // 主页下方"未来几天事件"速览：常驻显示，打开即可想起近期安排
            UpcomingEventsList.ItemsSource = _upcomingEvents;
            RefreshUpcomingEvents();

            // 每分钟刷新倒计时、检查到期提醒，并把跨日凌晨4点的已完成任务归档
            _reminderTimer.Tick += (s, e) =>
            {
                RefreshTodoFilter();      // 跨天后，到出现日的每周任务自动显示
                RefreshCountdownAndRemind();
                RefreshUpcomingEvents();
                if (_todoArchiveService.ArchiveFinished(_items) > 0)
                    _todoService.SaveTodos(_items);
            };
            _reminderTimer.Start();

            // 每秒刷新计时器显示（正计时/倒计时），并检测倒计时到时提醒
            _timerTick.Tick += (s, e) =>
            {
                foreach (var item in _items.Where(i => i.HasTimer))
                {
                    item.RaiseRefresh();
                    if (item.TimerMode == "countdown" && item.TimerRunning && item.IsTimerFinished)
                    {
                        // 到时：停止计时并弹一次提醒
                        item.TimerRunning = false;
                        item.TimerStart = null;
                        ShowBalloonAndPush("⏰ 倒计时结束", $"「{item.Title}」计时到啦～");
                    }
                }
                RefreshAgendaBar();
                _miniCapsule?.Tick();
            };
            _timerTick.Start();

            // 监听集合变化，同步空列表占位符
            _items.CollectionChanged += (s, e) => UpdateEmptyPlaceholder();

            // 订阅状态变化：免疫 Win+D 强制最小化
            StateChanged += MainWindow_StateChanged;

            // 监听鼠标捕获丢失，安全终止拖拽与滚屏并复位视觉
            TodoList.LostMouseCapture += (s, e) =>
            {
                if (_isDragging)
                {
                    ResetAllDragVisuals();
                    _isDragging = false;
                    _dragItem = null;
                    _dragContainer = null;
                    _dragStartIndex = -1;
                    _targetDropIndex = -1;
                    _itemInitialBounds.Clear();
                }
            };

            // 初始化或恢复保存的窗口位置与大小
            ApplyInitialOrSavedBounds();

            // 载入并应用保存的设置
            LoadSettings();

            // 监听统一偏好设置变更广播（先同步置顶再同步穿透，确保“穿透必置顶”不被反向撤销）
            _settingsManager.SettingsChanged += (s, settings) =>
            {
                Dispatcher.Invoke(() =>
                {
                    bool effectivePinned = settings.TodoIsPinned || settings.TodoIsPassThrough;
                    if (_isPinned != effectivePinned)
                    {
                        SetPinned(effectivePinned);
                    }
                    if (_isPassThrough != settings.TodoIsPassThrough)
                    {
                        ApplyPassThroughState(settings.TodoIsPassThrough);
                    }
                });
            };

            // 统一挂载右下角拖拽缩放与落盘保存
            NativeMethods.AttachResizeGrip(this, ResizeGripArea, SaveWindowBounds);

            // 初始化占位符状态
            UpdateEmptyPlaceholder();

            // 初始状态下标题栏按钮保持隐藏（仅悬停时浮现）
            Loaded += (s, e) =>
            {
                UpdateEmptyPlaceholder();
                SetTitleButtonsOpacity(0);
            };
        }

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
                if (!IsVisible) Show();
            }
        }

        // ══════════════════════════════════════════════
        // 窗口初始化：注入 WS_EX_TOOLWINDOW 并绑定桌面宿主
        // ══════════════════════════════════════════════
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;

            int extendedStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            extendedStyle |= NativeMethods.WS_EX_TOOLWINDOW;
            NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, extendedStyle);
            // 所有者绑定桌面 Progman：非置顶时 Win+D 随桌面一同显示
            NativeMethods.BindOwnerToProgman(hwnd);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // 0. 守护进程广播的强制唤出消息：Ctrl+D 且主程序在跑时触发
            if (msg == GuardService.ForceShowMessage)
            {
                DiagnosticLogger.RecordStep("Guard", $"主窗收到强制唤出消息 msg={msg}");
                ForceShow();
                handled = true;
                return IntPtr.Zero;
            }

            // 1. 免疫 Win + D（显示桌面）：多重防御拦截
            // A. 拦截系统命令最小化 (Win+M 或 Win+D 触发的最小化)
            if (msg == WM_SYSCOMMAND && (wParam.ToInt32() & 0xFFF0) == SC_MINIMIZE)
            {
                handled = true;
                return IntPtr.Zero;
            }

            // B. 拦截非显式主动调用的隐藏指令 (Win+D 发送的 WM_SHOWWINDOW 消息)
            if (msg == WM_SHOWWINDOW && wParam == IntPtr.Zero)
            {
                if (!_isExplicitlyHiding)
                {
                    handled = true;
                    EnsureWindowAboveDesktop();
                    return IntPtr.Zero;
                }
            }

            // C. 拦截通过 SetWindowPos 强制注入 SWP_HIDEWINDOW 的外部指令
            if (msg == WM_WINDOWPOSCHANGING && !_isExplicitlyHiding)
            {
                try
                {
                    var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
                    if ((pos.flags & (uint)SWP_HIDEWINDOW) != 0)
                    {
                        pos.flags &= ~((uint)SWP_HIDEWINDOW);
                        Marshal.StructureToPtr(pos, lParam, false);
                    }
                }
                catch { }
            }

            // 2. 任务栏重建自愈（Explorer 重启后恢复托盘图标并重绑桌面宿主）
            if (msg == NativeMethods.WM_TASKBARCREATED)
            {
                _tray?.EnsureVisible();
                NativeMethods.BindOwnerToProgman(hwnd);
            }
            return IntPtr.Zero;
        }

        private void EnsureWindowAboveDesktop()
        {
            const uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
            Action updatePos = () =>
            {
                var h = new WindowInteropHelper(this).Handle;
                if (h != IntPtr.Zero && IsVisible)
                {
                    if (_isPinned)
                    {
                        NativeMethods.SetWindowPos(h, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
                    }
                    else
                    {
                        // 非置顶状态：先刷到 TOPMOST 再落回 NOTOPMOST，确保跃居刚提升的桌面之上但保持非置顶
                        NativeMethods.SetWindowPos(h, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
                        NativeMethods.SetWindowPos(h, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
                    }
                }
            };

            Dispatcher.BeginInvoke(DispatcherPriority.Render, updatePos);

            // 50ms 延时再次确认，跨越 Windows Shell 显示桌面切换的动画滞后
            Task.Delay(50).ContinueWith(_ =>
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Render, updatePos);
            });
        }

        // ══════════════════════════════════════════════
        // TitleBar 区域悬停：严格鼠标悬停显隐控制
        // ══════════════════════════════════════════════
        private void TitleBar_MouseEnter(object sender, WinMouse e) => SetTitleButtonsOpacity(1);
        private void TitleBar_MouseLeave(object sender, WinMouse e) => SetTitleButtonsOpacity(0);

        private void SetTitleButtonsOpacity(double opacity)
        {
            // 穿透模式下仍由悬停控制显隐，普通模式保持全部按钮常显，避免用户看不到入口
            if (_titleButtonsAlwaysVisible) opacity = 1;
            if (AddBtn != null) AddBtn.Opacity                 = opacity;
            if (NewEventBtn != null) NewEventBtn.Opacity       = opacity;
            if (HistoryBtn != null) HistoryBtn.Opacity         = opacity;
            if (EventBtn != null) EventBtn.Opacity             = opacity;
            if (PinBtn != null) PinBtn.Opacity                 = opacity;
            if (PassThroughBtn != null) PassThroughBtn.Opacity = opacity;
            if (CloseBtn != null) CloseBtn.Opacity             = opacity;
        }

        private void AddBtn_Click(object sender, RoutedEventArgs e)
        {
            ShowCreateTodoDialog();
        }

        // ResizeGrip 区域悬停：控制 Grip 显示
        private void ResizeGrip_MouseEnter(object sender, WinMouse e)
        {
            if (!_isPinned) ResizeGripArea.Opacity = 1;
        }
        private void ResizeGrip_MouseLeave(object sender, WinMouse e) => ResizeGripArea.Opacity = 0;

        // ══════════════════════════════════════════════
        // 标题栏拖动（自由跟随 + 松手连通多屏回弹）
        // ══════════════════════════════════════════════
        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 1)
            {
                // 普通拖动：自由跟随 + 松手边界回弹；不再做贴边收起/悬停展开。
                _isDragging = true;
                try
                {
                    NativeMethods.DragMoveWithBounds(this);
                }
                finally
                {
                    _isDragging = false;
                }
                SaveWindowBounds();
            }
        }

        // ══════════════════════════════════════════════
        // 标题栏按钮
        // ══════════════════════════════════════════════
        private void CloseBtn_Click(object sender, RoutedEventArgs e) => SafeHide();

        private void PinBtn_Click(object sender, RoutedEventArgs e)
        {
            TogglePinState();
        }

        public void SetPinned(bool pinned)
        {
            _isPinned = pinned;
            this.Topmost = _isPinned;
            UpdatePinButton();

            // 置顶时同步禁用右下角缩放手柄命中测试，避免隐藏状态下仍可拖拽缩放
            if (ResizeGripArea != null)
            {
                ResizeGripArea.IsHitTestVisible = !_isPinned;
                if (_isPinned) ResizeGripArea.Opacity = 0;
            }

            // 若取消置顶，且当前正处于穿透模式，则必须强制联动退出穿透模式，严禁出现“非置顶 + 鼠标穿透”悬挂态
            if (!_isPinned && _isPassThrough)
            {
                ApplyPassThroughState(false);
            }
        }

        private void TogglePinState()
        {
            SetPinned(!_isPinned);
            SaveSettings();
        }

        private void UpdatePinButton()
        {
            PinBtn.Content = "📌";
            if (TopAccentLine != null)
                TopAccentLine.Visibility = _isPinned ? Visibility.Visible : Visibility.Collapsed;
        }

        // ══════════════════════════════════════════════
        // 鼠标穿透控制逻辑（标题栏热区自动临时解除穿透）
        // ══════════════════════════════════════════════
        private void PassThroughBtn_Click(object sender, RoutedEventArgs e)
        {
            TogglePassThroughState();
        }

        private void TogglePassThroughState()
        {
            _isPassThrough = !_isPassThrough;
            ApplyPassThroughState(_isPassThrough);
            SaveSettings();
        }

        private DispatcherTimer? _passThroughMonitorTimer;
        private bool _isPassThroughHovered = false;

        private void StartPassThroughMonitor()
        {
            if (_passThroughMonitorTimer == null)
            {
                _passThroughMonitorTimer = new DispatcherTimer(DispatcherPriority.Normal)
                {
                    Interval = TimeSpan.FromMilliseconds(40)
                };
                _passThroughMonitorTimer.Tick += PassThroughMonitorTimer_Tick;
            }
            _passThroughMonitorTimer.Start();
        }

        private void StopPassThroughMonitor()
        {
            _passThroughMonitorTimer?.Stop();
            _isPassThroughHovered = false;
        }

        private void PassThroughMonitorTimer_Tick(object? sender, EventArgs e)
        {
            if (!_isPassThrough || !IsVisible || WindowState == WindowState.Minimized)
            {
                StopPassThroughMonitor();
                return;
            }

            // 若当前有正在交互的弹窗或偏好设置窗口，保持控制按钮可点击状态，暂不恢复穿透
            if (IsPreferencesWindowOpen || ActiveEditDialog != null)
            {
                return;
            }

            if (!NativeMethods.GetCursorPos(out var screenPoint)) return;

            WinPoint relPos;
            try
            {
                relPos = PointFromScreen(new WinPoint(screenPoint.X, screenPoint.Y));
            }
            catch
            {
                return;
            }

            // 智能穿透：鼠标进入窗口任意位置即临时解除穿透、显示标题栏按钮，
            // 让待办条项双击 / 空白双击 / 完成勾选等全部可交互；鼠标移出窗口再恢复穿透。
            // （旧版只recognize标题栏热区，导致列表内容区始终 WS_EX_TRANSPARENT，
            //   点击全部穿透到下层——双击、打勾因此全部失效。）
            const double margin = 4; // 边缘缓冲，避免边界抖动反复切换
            bool inWindowZone = (relPos.X >= -margin && relPos.X <= ActualWidth + margin &&
                                 relPos.Y >= -margin && relPos.Y <= ActualHeight + margin);

            if (inWindowZone)
            {
                if (!_isPassThroughHovered)
                {
                    _isPassThroughHovered = true;
                    SetTitleButtonsOpacity(1);
                    SetWindowPassThrough(false);
                }
            }
            else
            {
                if (_isPassThroughHovered)
                {
                    _isPassThroughHovered = false;
                    SetTitleButtonsOpacity(0);
                    SetWindowPassThrough(true);
                }
            }
        }

        private void SetWindowPassThrough(bool transparent)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int extendedStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
            if (transparent)
            {
                NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, extendedStyle | NativeMethods.WS_EX_TRANSPARENT);
            }
            else
            {
                NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, extendedStyle & ~NativeMethods.WS_EX_TRANSPARENT);
            }
        }

        private void ApplyPassThroughState(bool isPassThrough)
        {
            _isPassThrough = isPassThrough;
            // 普通模式按钮常显；穿透模式改回悬停浮现（穿透时按钮区域需可点击才浮现）
            _titleButtonsAlwaysVisible = !isPassThrough;
            PassThroughBtn.Content = _isPassThrough ? "◉" : "⊙";
            if (_isPassThrough)
            {
                ResizeGripArea.Opacity = 0;
                // 开启穿透模式时，强制置顶，防止穿透点击下层窗口时导致 TodoList 被覆盖
                if (!_isPinned)
                {
                    SetPinned(true);
                }
            }

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                if (_isPassThrough)
                {
                    SetTitleButtonsOpacity(0);
                    SetWindowPassThrough(true);
                    StartPassThroughMonitor();
                }
                else
                {
                    StopPassThroughMonitor();
                    SetWindowPassThrough(false);
                }
            }
        }

        public bool IsPreferencesWindowOpen { get; set; } = false;
        public EditDialog? ActiveEditDialog { get; set; } = null;

        // ══════════════════════════════════════════════
        // 待办创建与编辑统一弹窗呼出
        // ══════════════════════════════════════════════
        private void ShowCreateTodoDialog()
        {
            if (IsPreferencesWindowOpen) return;

            DiagnosticLogger.RecordStep("Todo", "打开新建待办弹窗");
            var dlg = new EditDialog("新建待办", "") { Owner = this };
            ActiveEditDialog = dlg;
            try
            {
                if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.ResultText))
                {
                    AddTodoItem(dlg.ResultText, dlg.DueDate, dlg.Priority, dlg.RepeatRule, dlg.ReminderEnabled,
                                dlg.TimerMode, dlg.TimerTargetSec,
                                remindDays: dlg.RemindDays, remindHours: dlg.RemindHours, remindMinutes: dlg.RemindMinutes,
                                repeatWeekday: dlg.RepeatWeekday);
                    DiagnosticLogger.RecordStep("Todo", $"新建待办完成 (Len={dlg.ResultText.Length}, 提前 {dlg.RemindDays}天{dlg.RemindHours}时{dlg.RemindMinutes}分提醒)");
                }
            }
            finally
            {
                ActiveEditDialog = null;
            }
        }

        private void TodoList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            DiagnosticLogger.RecordStep("Todo", "MouseDoubleClick 冒泡到达");
            HandleTodoDoubleClick(e.OriginalSource as DependencyObject);
        }

        /// <summary>
        /// 日程条项双击统一处理：点在条项上=编辑，点在空白=新建。
        /// 隧道阶段与冒泡阶段共用，用时间戳防重入，避免弹出两次弹窗。
        /// </summary>
        private void HandleTodoDoubleClick(DependencyObject? originalSource)
        {
            if (IsPreferencesWindowOpen) return;

            // 防重入：隧道 PreviewMouseLeftButtonUp 与冒泡 MouseDoubleClick 可能连续到达
            long now = Environment.TickCount64;
            if (now - _lastDoubleClickTick < 400) return;
            _lastDoubleClickTick = now;

            // 点在按钮上交给按钮自身处理（编辑/删除悬浮按钮）
            var src = originalSource;
            while (src != null && src != TodoList)
            {
                if (src is System.Windows.Controls.Button) return;
                src = VisualTreeHelper.GetParent(src);
            }

            if (originalSource is FrameworkElement fe && fe.DataContext is TodoItem item)
            {
                DiagnosticLogger.RecordStep("Todo", "双击条项→打开编辑弹窗");
                ShowEditDialog(item);
                return;
            }

            DiagnosticLogger.RecordStep("Todo", "双击空白→新建待办弹窗");
            ShowCreateTodoDialog();
        }

        public void HideInlineInput()
        {
            if (ActiveEditDialog != null)
            {
                ActiveEditDialog.Close();
                ActiveEditDialog = null;
            }
        }

        public void HideInlineInputAndWindow()
        {
            HideInlineInput();
            SafeHide();
        }

        /// <summary>
        /// 快速唤出 / 隐藏待办清单窗口（供托盘双击与快捷键统一调用）：
        /// 1. 若当前在视野中无遮挡（在顶层激活，或桌面无其他窗口遮挡待办） -> 直接收起隐藏；
        /// 2. 若当前被隐藏或被其他应用窗口遮挡 -> 穿透前台锁，瞬间跃居屏幕最前方并获得焦点。
        /// </summary>
        /// <summary>
        /// 确保主窗口显示并激活（只显示、不切换隐藏）。供 Agent 新通知自动弹出调用。
        /// </summary>
        public void EnsureVisible()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                const uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_SHOWWINDOW;
                // 双阶段 Z 序提升，确保真正跃居前台
                NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
                NativeMethods.SetWindowPos(hwnd, _isPinned
                    ? NativeMethods.HWND_TOPMOST
                    : NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
                NativeMethods.ForceSetForegroundWindow(hwnd);
            }
            Activate();
        }

        /// <summary>
        /// 强制唤出主窗（Ctrl+D / 守护进程调用）：
        /// 无条件显示、还原最小化、脱离穿透模式、置顶激活并显示侧栏。
        /// 与 ToggleVisibility 不同，这里永远不会把窗口隐藏。
        /// </summary>
        public void ForceShow()
        {
            if (App.IsExiting) return;
            if (_isPassThrough) ApplyPassThroughState(false);

            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                const uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_SHOWWINDOW;
                // 经典双阶段 Z 序提升，确保跃居前台且不被 Win+D 压到桌面下
                NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
                NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
                NativeMethods.ForceSetForegroundWindow(hwnd);
            }
            Activate();
            DiagnosticLogger.RecordStep("Guard", "ForceShow 强制唤出主窗");
        }

        /// <summary>
        /// Ctrl+D 统一切换：主窗 + Agent 通知栏作为一个整体一起显示/隐藏。
        /// 由主进程自己用 WPF 原生 Show/Hide 执行，确保 IsVisibleChanged 正常触发，
        /// 通知栏通过 BindOwner 的 IsVisibleChanged 订阅自动跟随（守护进程用 Win32 直接
        /// ShowWindow 会绕过该事件，是"右边日程动了、左边通知栏不动"的根因）。
        /// </summary>
        public void ToggleMainAndNotices()
        {
            if (App.IsExiting) return;
            // 复用 ToggleVisibility 的智能判断：主窗无遮挡（在最上层）→ 隐藏两窗；
            // 主窗被遮挡或已隐藏 → 置顶唤出两窗。这正好覆盖视频里的场景：
            // "点击空白处主窗被遮挡"后再按 Ctrl+D，应让主窗重新出现而不是误隐藏。
            // 其内部的 SafeHide()/Show() 都是 WPF 原生调用，会触发 IsVisibleChanged，
            // 通知栏经 BindOwner 订阅后自动跟随——这是与守护进程 Win32 直接操作的关键区别。
            ToggleVisibility();
            DiagnosticLogger.RecordStep("Guard", $"Ctrl+D toggle：主窗+通知栏一起切换（IsVisible={IsVisible}）");
        }

        public void ToggleVisibility()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            bool isUncovered = false;

            if (IsVisible && _isPassThrough)
            {
                // 穿透模式强制置顶且带 WS_EX_TRANSPARENT（WindowFromPoint 会穿透），必然位于视野最上层，直接一键隐藏
                isUncovered = true;
            }
            else if (IsVisible && hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(hwnd, out var rect))
            {
                // 直接从窗口真实物理矩形取中心点（兼容多显示器异构 DPI 缩放）
                int centerX = (rect.Left + rect.Right) / 2;
                int centerY = (rect.Top + rect.Bottom) / 2;

                // 探测物理屏幕上覆盖在此坐标最上层的顶层窗口
                IntPtr hitWnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = centerX, Y = centerY });
                IntPtr hitRoot = hitWnd != IntPtr.Zero ? NativeMethods.GetAncestor(hitWnd, NativeMethods.GA_ROOT) : IntPtr.Zero;
                IntPtr fgWnd = NativeMethods.GetForegroundWindow();

                // 命中窗口/前台窗口只要是本应用自己的窗口（例如打开的"完成历史"盖在主窗上），
                // 就视为"无遮挡"→ 执行隐藏并连带收起子窗口；否则会被误判成被外部应用遮挡而只置顶不隐藏。
                isUncovered = (hitRoot == hwnd || fgWnd == hwnd
                               || IsOwnAppWindow(hitRoot) || IsOwnAppWindow(fgWnd));
            }

            if (isUncovered)
            {
                HideInlineInputAndWindow();
            }
            else
            {
                if (!IsVisible)
                {
                    Show();
                }
                if (WindowState == WindowState.Minimized)
                {
                    WindowState = WindowState.Normal;
                }

                if (hwnd != IntPtr.Zero)
                {
                    const uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_SHOWWINDOW;
                    if (_isPinned)
                    {
                        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
                    }
                    else
                    {
                        // 经典双阶段 Z 序提升：先 TOPMOST 再 NOTOPMOST，突破 Windows Z-Order 下沉粘滞
                        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
                        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
                    }

                    NativeMethods.ForceSetForegroundWindow(hwnd);
                }

                Activate();
            }
        }

        // ══════════════════════════════════════════════
        // 日程：完成历史（按凌晨4点为界的自然日回查）
        // ══════════════════════════════════════════════
        private void HistoryBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_todoHistoryWindow == null || !_todoHistoryWindow.IsLoaded)
            {
                _todoHistoryWindow = new TodoHistoryWindow(_todoArchiveService);
                _todoHistoryWindow.Owner = this;
            }
            _todoHistoryWindow.Refresh();
            _todoHistoryWindow.Show();
            _todoHistoryWindow.Activate();
        }

        private void EventBtn_Click(object sender, RoutedEventArgs e)
        {
            EnsureEventWindow().Show();
            _eventWindow!.Activate();
        }

        /// <summary>确保事件窗口已创建并加载（供日历按钮与新建事件共用）。</summary>
        private EventWindow EnsureEventWindow()
        {
            if (_eventWindow == null || !_eventWindow.IsLoaded)
            {
                _eventWindow = new EventWindow(_eventService)
                {
                    Owner = this
                };
                // 事件窗口新增/编辑/删除后立即刷新主页，不再等每分钟定时器或下次显隐
                _eventWindow.EventsChanged += EventWindow_EventsChanged;
            }
            return _eventWindow;
        }

        private void EventWindow_EventsChanged()
        {
            _agendaCacheDay = DateTime.MinValue;
            RefreshAgendaBar();
            RefreshUpcomingEvents();
        }

        /// <summary>新建事件：打开事件窗口并直接弹出新建对话框。</summary>
        private void NewEventBtn_Click(object sender, RoutedEventArgs e)
        {
            var win = EnsureEventWindow();
            win.Show();
            win.Activate();
            win.OpenNewEventDialog(DateTime.Today);
        }

        /// <summary>
        /// 快捷键：Ctrl+N 新建事件。仅在主窗口处于显示状态时生效，避免全局热键抢占其他应用。
        /// </summary>
        private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (!IsVisible) return;
            if (e.Key == Key.N && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                e.Handled = true;
                NewEventBtn_Click(this, e);
            }
        }

        // ══════════════════════════════════════════════
        // 计时器：点击开始/暂停，右键重置
        // ══════════════════════════════════════════════
        private void TimerText_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.TextBlock tb || tb.Tag is not Guid id) return;
            var item = _items.FirstOrDefault(i => i.Id == id);
            if (item == null || !item.HasTimer) return;

            // 互斥计时锁（单任务专注模式）：开启时，开始本任务先暂停其他所有正在计时的条目
            if (_settingsManager.Settings.FocusLockEnabled)
            {
                bool willStart = !item.TimerRunning;
                if (willStart)
                {
                    foreach (var other in _items.Where(i => i.Id != id && i.TimerRunning))
                        other.ToggleTimer(); // 暂停
                }
            }

            item.ToggleTimer();
            _todoService.SaveTodos(_items);
            UpdateMiniCapsule();
        }

        private void TimerText_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not System.Windows.Controls.TextBlock tb || tb.Tag is not Guid id) return;
            var item = _items.FirstOrDefault(i => i.Id == id);
            if (item == null || !item.HasTimer) return;
            item.ResetTimer();
            _todoService.SaveTodos(_items);
            UpdateMiniCapsule();
            e.Handled = true;
        }

        // ══════════════════════════════════════════════
        // 排序：未完成在前(紧急程度→截止时间)，已完成沉底并按完成时间从早到晚
        // ══════════════════════════════════════════════
        /// <summary>
        /// 重新排列 _items：
        /// 1) 未完成项在前 — 先按紧急程度(重要💖 &gt; 普通🌸 &gt; 次要🌼)，同级按截止时间升序，再以 Order 兜底；
        /// 2) 已完成项沉底 — 按完成时间升序（越早完成越靠前）。
        /// 返回顺序是否发生变化。
        /// </summary>
        private bool SortCompletedToBottom()
        {
            // 紧急程度：high=0(最紧急) / medium=1 / low=2
            int Rank(string? p) => p == "high" ? 0 : p == "medium" ? 1 : 2;
            var active = _items.Where(i => !i.IsCompleted)
                             .OrderBy(i => Rank(i.Priority))                   // 紧急程度优先
                             .ThenBy(i => i.DueDate ?? DateTime.MaxValue)      // 同级按截止时间升序，无截止时间的排最后
                             .ThenBy(i => i.Order)                             // 兜底保持原相对顺序
                             .ToList();
            var done = _items.Where(i => i.IsCompleted)
                             .OrderBy(i => i.CompletedAt ?? DateTime.MaxValue)
                             .ThenBy(i => i.Order)
                             .ToList();
            var desired = active.Concat(done).ToList();

            bool changed = false;
            for (int i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(_items[i], desired[i]))
                {
                    changed = true;
                    break;
                }
            }
            if (!changed) return false;

            _items.Clear();
            foreach (var item in desired) _items.Add(item);
            return true;
        }

        /// <summary>
        /// 列表显示过滤：每周指定星期出现的任务，若当前周的出现日还没到，
        /// 这条实例就不显示（也就不可能被连点误勾）。已完成的历史实例照常显示。
        /// </summary>
        private bool TodoVisibleFilter(object obj)
        {
            if (obj is not TodoItem item) return true;
            if (item.IsCompleted) return true;          // 完成的历史实例保持可见（划线/归档逻辑不变）
            return item.HasAppeared;                     // 未到出现日的未来实例隐藏
        }

        /// <summary>刷新列表过滤（跨天、完成生成下一期后调用，让到日的实例出现/未到日的隐藏）</summary>
        private void RefreshTodoFilter()
        {
            try { _todoView?.Refresh(); } catch { }
        }

        // ══════════════════════════════════════════════
        // 日程：完成勾选 / 重复生成 / 到期提醒
        // ══════════════════════════════════════════════
        private void CompleteCheckBox_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.CheckBox cb || cb.Tag is not Guid id) return;
            var item = _items.FirstOrDefault(i => i.Id == id);
            if (item == null) return;

            bool completed = cb.IsChecked ?? false;
            // 撤销快照：记录本次勾选前的完整数据状态
            App.UndoRedo.Record(completed ? $"完成待办「{item.Title}」" : $"取消完成「{item.Title}」");
            item.IsCompleted = completed;

            // 重复日程：勾选完成时自动生成下一次
            if (completed && item.RepeatRule != "none" && item.DueDate.HasValue)
            {
                var nextDue = item.GetNextDueDate();
                _items.Add(new TodoItem
                {
                    Title = item.Title,
                    DueDate = nextDue,
                    Priority = item.Priority,
                    RepeatRule = item.RepeatRule,
                    RepeatWeekday = item.RepeatWeekday,
                    ReminderEnabled = item.ReminderEnabled,
                    RemindDays = item.RemindDays,
                    RemindHours = item.RemindHours,
                    RemindMinutes = item.RemindMinutes
                });
            }

            _remindedItems.Remove(item.Id);
            SortCompletedToBottom();
            RefreshTodoFilter();      // 下一期若未到出现日则立即隐藏，防止连点误勾
            _todoService.SaveTodos(_items);
            _todoService.Flush();
            UpdateEmptyPlaceholder(); // 立即刷新标题栏待办数量
        }

        private void RefreshCountdownAndRemind()
        {
            foreach (var item in _items)
                item.RaiseRefresh();

            foreach (var item in _items.Where(i =>
                         i.ReminderEnabled && !i.IsCompleted && i.DueDate.HasValue && i.HasAppeared))
            {
                // 提醒时刻 = 截止时刻 - 提前量（提前量全 0 时即到期时刻提醒，兼容旧数据）
                var remindAt = item.RemindAt;
                if (!remindAt.HasValue) continue;

                // 避免补弹：截止时刻已过去太久（超过 2 小时）的历史待办直接标记跳过
                if (DateTime.Now > item.DueDate!.Value.AddHours(2))
                {
                    _remindedItems.Add(item.Id);
                    continue;
                }

                bool due = remindAt.Value <= DateTime.Now;
                if (due && _remindedItems.Add(item.Id))
                {
                    string lead = item.RemindText == "到期时" ? "" : $"（{item.RemindText}）";
                    ShowBalloonAndPush("🌸 日程提醒", $"「{item.Title}」{lead} {item.CountdownText}");
                }
            }

            // 日历事件提醒：到达 RemindAt 且未触发过，弹 balloon 并记录 ReminderFired（供一键转待办）
            try
            {
                var events = _eventService.LoadEvents();
                var now = DateTime.Now;
                bool changed = false;
                foreach (var ev in events)
                {
                    if (ev.ReminderFired) continue;
                    if (ev.IsCompleted) continue; // 已完成的事件不再提醒
                    if (now >= ev.RemindAt && now <= ev.EventDate.Date.Add(ev.StartTime).AddMinutes(30))
                    {
                        ev.ReminderFired = true;
                        changed = true;
                        ShowBalloonAndPush("📅 事件提醒", $"「{ev.Title}」{ev.TimeRangeText}，可在「历」窗口一键转为今日待办");
                    }
                    // 过期太久的提醒直接标记，避免下次启动补弹
                    else if (now > ev.EventDate.Date.Add(ev.StartTime).AddHours(2))
                    {
                        ev.ReminderFired = true;
                        changed = true;
                    }
                }
                if (changed)
                {
                    _eventService.SaveEvents(events);
                    _agendaCacheDay = DateTime.MinValue;
                    if (_eventWindow != null && _eventWindow.IsLoaded)
                        _eventWindow.ReloadFromDisk();
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Event", $"事件提醒检查失败: {ex.Message}");
            }
        }

        private void UpdateEmptyPlaceholder()
        {
            EmptyPlaceholder.Visibility =
                _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // 标题栏速览：打开即看到还剩多少件要做的事，不用逐条数
            if (HeaderTitleText != null)
            {
                int pending = _items.Count(i => !i.IsCompleted);
                HeaderTitleText.Text = pending > 0
                    ? $"🎀 小日程 · 待办 {pending} 🌸"
                    : "🎀 小日程 · 全部完成 🌸";
            }
        }

        /// <summary>
        /// 刷新主页下方"未来几天事件"速览条：未来 7 天、最多 3 条，按凌晨 4 点日界计算"今天"。
        /// 常驻显示，让用户打开主页就能想起近期安排；点击整条可打开事件日历。
        /// </summary>
        private void RefreshUpcomingEvents()
        {
            try
            {
                var today = DayBoundary.DayOf(DateTime.Now);
                var events = _eventService.GetExpanded(today, 7)
                    .Where(e => e.EventDate.Date >= today && !e.IsCompleted)
                    .OrderBy(e => e.EventDate).ThenBy(e => e.StartTime)
                    .ToList();

                _upcomingEvents.Clear();
                foreach (var e in events.Take(3))
                {
                    int days = (e.EventDate.Date - today).Days;
                    string dayLabel = days <= 0 ? "今天"
                                    : days == 1 ? "明天"
                                    : days == 2 ? "后天"
                                    : e.EventDate.ToString("M/d");
                    string time = e.StartTime == TimeSpan.Zero ? string.Empty : e.StartTime.ToString(@"hh\:mm");
                    string summary = string.IsNullOrEmpty(time) ? e.Title : $"{time} {e.Title}";
                    _upcomingEvents.Add(new EventBrief { DayLabel = dayLabel, Summary = summary });
                }

                UpcomingMoreText.Text = events.Count > 3 ? $"还有 {events.Count - 3} 项 ›" : "›";
                UpcomingEventsBar.Visibility = _upcomingEvents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                _upcomingCacheDay = today;
            }
            catch
            {
                // 速览刷新失败不影响主待办功能
            }
        }

        private void UpcomingEventsBar_Click(object sender, MouseButtonEventArgs e)
        {
            EventBtn_Click(sender, new RoutedEventArgs());
        }

        // ══════════════════════════════════════════════
        // 今日日程预警条：下一事件倒计时（含重复事件展开）
        // ══════════════════════════════════════════════
        private void RefreshAgendaBar()
        {
            bool enabled = _settingsManager.Settings.AgendaBarEnabled;
            if (!enabled)
            {
                AgendaBar.Visibility = Visibility.Collapsed;
                return;
            }

            try
            {
                // 按天缓存 + 事件窗口改动时主动清空（见 _eventWindow 刷新处）
                if (_agendaCacheDay != DateTime.Today)
                {
                    _agendaCacheDay = DateTime.Today;
                    _todayAgendaEvents.Clear();
                    _todayAgendaEvents.AddRange(_eventService.GetExpanded(DateTime.Today, 2)
                        .Where(e => !e.IsCompleted)); // 今天 + 明天，跳过已完成
                }

                int lead = Math.Max(0, _settingsManager.Settings.AgendaBarLeadMinutes);
                var now = DateTime.Now;
                // 找下一个尚未开始（或刚开始 lead 分钟内）的事件
                var next = _todayAgendaEvents
                    .Where(e =>
                    {
                        var start = e.EventDate.Date.Add(e.StartTime);
                        return start >= now.AddMinutes(-1) && start <= now.AddMinutes(Math.Max(lead, 1440));
                    })
                    .OrderBy(e => e.EventDate.Date.Add(e.StartTime))
                    .FirstOrDefault();

                if (next == null)
                {
                    AgendaBar.Visibility = Visibility.Collapsed;
                    return;
                }

                var startAt = next.EventDate.Date.Add(next.StartTime);
                int minutes = (int)Math.Ceiling((startAt - now).TotalMinutes);
                string timeText = minutes <= 0 ? "现在" :
                    minutes < 60 ? $"还有 {minutes} 分钟" :
                    $"还有 {minutes / 60} 小时 {minutes % 60} 分";
                string dayText = next.EventDate.Date == DateTime.Today ? "" : "明天 ";
                AgendaBarText.Text = $"{dayText}{next.StartTime:hh\\:mm} {next.Title} · {timeText}";
                AgendaBar.Visibility = Visibility.Visible;
            }
            catch
            {
                AgendaBar.Visibility = Visibility.Collapsed;
            }
        }

        private void AgendaBar_Click(object sender, MouseButtonEventArgs e)
        {
            // 点击预警条直接打开事件日历并定位今天
            EventBtn_Click(this, e);
        }

        // ══════════════════════════════════════════════
        // 编辑 / 删除 / 恢复
        // ══════════════════════════════════════════════
        private void EditBtn_Click(object sender, RoutedEventArgs e)
        {
            if (IsPreferencesWindowOpen) return;

            var id   = (Guid)((WinButton)sender).Tag;
            var item = _items.FirstOrDefault(i => i.Id == id);
            if (item != null) ShowEditDialog(item);
        }

        // ══════════════════════════════════════════════
        // 待办右键菜单：排期到日历 / 编辑 / 删除
        // ══════════════════════════════════════════════
        private TodoItem? GetContextMenuItem()
        {
            // ContextMenu 的 PlacementTarget 是 ListView；取当前选中项
            return TodoList.SelectedItem as TodoItem;
        }

        /// <summary>点击子任务进度徽标：展开/折叠该待办的子任务列表</summary>
        private void SubTaskToggle_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is not System.Windows.Controls.TextBlock tb || tb.Tag is not Guid id) return;
            var item = _items.FirstOrDefault(i => i.Id == id);
            if (item == null || !item.HasSubTasks) return;
            item.SubTasksExpanded = !item.SubTasksExpanded;
            e.Handled = true;
        }

        /// <summary>子任务勾选后持久化（从视觉树找到所属 TodoItem）</summary>
        private void SubTaskList_Click(object sender, MouseButtonEventArgs e)
        {
            // 延迟到绑定更新完成后再保存
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { _todoService.SaveTodos(_items); } catch { }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void EditContextMenu_Click(object sender, RoutedEventArgs e)
        {
            var item = GetContextMenuItem();
            if (item != null) ShowEditDialog(item);
        }

        private void DeleteContextMenu_Click(object sender, RoutedEventArgs e)
        {
            var item = GetContextMenuItem();
            if (item == null) return;
            DeleteTodoItem(item);
        }

        /// <summary>Timeboxing：把待办排期到日历，生成关联事件并双向关联</summary>
        private void ScheduleToCalendar_Click(object sender, RoutedEventArgs e)
        {
            var item = GetContextMenuItem();
            if (item == null) return;

            // 默认日期：待办截止日或今天；默认时间段：09:00-10:00（或待办倒计时时长）
            DateTime baseDate = item.DueDate?.Date ?? DateTime.Today;
            var dlg = new EventEditDialog(baseDate);
            dlg.Owner = this;
            if (dlg.ShowDialog() == true && dlg.Result != null)
            {
                var ev = dlg.Result;
                ev.LinkedTodoId = item.Id;
                item.LinkedEventId = ev.Id;
                // 存入事件
                var events = _eventService.LoadEvents();
                events.Add(ev);
                _eventService.SaveEvents(events);
                _todoService.SaveTodos(_items);
                EnsureEventWindow().ReloadFromDisk();
                EventWindow_EventsChanged(); // 立刻刷新主页预警条与未来几天速览
                DiagnosticLogger.RecordStep("Timebox", $"待办「{item.Title}」排期到 {ev.EventDate:yyyy-MM-dd} {ev.StartTime:hh\\:mm}");
            }
        }

        /// <summary>
        /// 极速录入：直接创建一个事件（不弹编辑框），自动带默认提前 30 分钟提醒。
        /// </summary>
        public EventItem? AddEventQuick(string title, DateTime eventDate, TimeSpan startTime, TimeSpan endTime)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            var ev = new EventItem
            {
                Title = title.Trim(),
                EventDate = eventDate.Date,
                StartTime = startTime,
                EndTime = endTime <= startTime ? startTime.Add(TimeSpan.FromHours(1)) : endTime,
                RemindMinutes = 30
            };
            var events = _eventService.LoadEvents();
            events.Add(ev);
            _eventService.SaveEvents(events);
            EnsureEventWindow().ReloadFromDisk();
            EventWindow_EventsChanged(); // 立刻刷新主页预警条与未来几天速览
            DiagnosticLogger.RecordStep("QuickCapture", $"事件「{ev.Title}」{ev.EventDate:yyyy-MM-dd} {ev.StartTime:hh\\:mm}");
            return ev;
        }

        public TodoItem? AddTodoItem(string title, DateTime? dueDate = null,
            string priority = "medium", string repeatRule = "none", bool reminderEnabled = false,
            string timerMode = "none", long timerTargetSec = 0, Guid? linkedEventId = null,
            int remindDays = 0, int remindHours = 0, int remindMinutes = 0, int repeatWeekday = -1)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            // weekly 但未指定出现日时，默认沿用截止日的星期几
            int effWeekday = repeatRule == "weekly"
                ? (repeatWeekday >= 0 && repeatWeekday <= 6
                    ? repeatWeekday
                    : (dueDate.HasValue ? (int)dueDate.Value.DayOfWeek : -1))
                : -1;
            var newItem = new TodoItem
            {
                Title = title,
                DueDate = dueDate,
                Priority = priority ?? "medium",
                RepeatRule = repeatRule ?? "none",
                RepeatWeekday = effWeekday,
                ReminderEnabled = reminderEnabled,
                RemindDays = remindDays,
                RemindHours = remindHours,
                RemindMinutes = remindMinutes,
                TimerMode = timerMode ?? "none",
                TimerTargetSec = timerTargetSec,
                LinkedEventId = linkedEventId
            };
            _items.Add(newItem);
            SortCompletedToBottom(); // 按紧急程度→截止时间归位
            RefreshTodoFilter();
            _todoService.SaveTodos(_items);
            TodoList.ScrollIntoView(newItem);
            return newItem;
        }

        /// <summary>
        /// 从回收站还原待办事项（保持原始 ID 和创建时间，防止同 ID 重复恢复）
        /// </summary>
        public void RestoreTodoItem(TodoItem restoredItem)
        {
            if (restoredItem == null || string.IsNullOrWhiteSpace(restoredItem.Title)) return;
            if (_items.Any(x => x.Id == restoredItem.Id)) return;
            _items.Add(restoredItem);
            _todoService.SaveTodos(_items);
            _todoService.Flush();
            if (_items.Count > 0)
                TodoList.ScrollIntoView(_items[^1]);
        }

        public void DeleteTodoItem(TodoItem item)
        {
            if (item == null) return;
            _recycleBinService.AddToRecycleBin(item);
            _items.Remove(item);
            _todoService.SaveTodos(_items);
            _todoService.Flush();
        }

        private void ShowEditDialog(TodoItem item)
        {
            if (IsPreferencesWindowOpen) return;

            DiagnosticLogger.RecordStep("Todo", "打开编辑待办弹窗");
            var dlg = new EditDialog("编辑待办", item) { Owner = this };
            ActiveEditDialog = dlg;
            try
            {
                if (dlg.ShowDialog() == true)
                {
                    if (string.IsNullOrWhiteSpace(dlg.ResultText))
                    {
                        // 空值即删除
                        DeleteTodoItem(item);
                        DiagnosticLogger.RecordStep("Todo", "编辑待办置空自动删除");
                    }
                    else
                    {
                        item.Title = dlg.ResultText;
                        item.DueDate = dlg.DueDate;
                        item.Priority = dlg.Priority;
                        item.RepeatRule = dlg.RepeatRule;
                        item.RepeatWeekday = dlg.RepeatWeekday;
                        item.ReminderEnabled = dlg.ReminderEnabled;
                        item.RemindDays = dlg.RemindDays;
                        item.RemindHours = dlg.RemindHours;
                        item.RemindMinutes = dlg.RemindMinutes;
                        // 计时模式/时长变化则重置计时状态
                        if (item.TimerMode != dlg.TimerMode || item.TimerTargetSec != dlg.TimerTargetSec)
                        {
                            item.TimerMode = dlg.TimerMode;
                            item.TimerTargetSec = dlg.TimerTargetSec;
                            item.TimerAccumulatedSec = 0;
                            item.TimerRunning = false;
                            item.TimerStart = null;
                        }
                        _remindedItems.Remove(item.Id); // 日期可能变更，重新计算提醒
                        SortCompletedToBottom(); // 优先级/日期可能被改，重新归位
                        RefreshTodoFilter(); // 出现日/重复规则可能变更
                        _todoService.SaveTodos(_items);
                        DiagnosticLogger.RecordStep("Todo", $"编辑待办保存完成 (Len={dlg.ResultText.Length})");
                    }
                }
            }
            finally
            {
                ActiveEditDialog = null;
            }
        }

        private void DeleteBtn_Click(object sender, RoutedEventArgs e)
        {
            var id   = (Guid)((WinButton)sender).Tag;
            var item = _items.FirstOrDefault(i => i.Id == id);
            if (item != null)
            {
                DeleteTodoItem(item);
            }
        }

        // ══════════════════════════════════════════════
        // 拖拽排序与平滑位移动画
        // ══════════════════════════════════════════════
        private bool IsClickOnInteractiveControl(DependencyObject? src)
        {
            while (src != null && src != TodoList)
            {
                if (src is System.Windows.Controls.Button || src is System.Windows.Controls.Primitives.ButtonBase)
                    return true;
                src = VisualTreeHelper.GetParent(src);
            }
            return false;
        }

        private ScrollViewer? GetTodoScrollViewer()
        {
            if (_todoScrollViewer != null) return _todoScrollViewer;
            if (TodoList.Template != null)
            {
                _todoScrollViewer = TodoList.Template.FindName("PART_ScrollViewer", TodoList) as ScrollViewer;
            }
            if (_todoScrollViewer == null)
            {
                _todoScrollViewer = FindVisualChild<ScrollViewer>(TodoList);
            }
            return _todoScrollViewer;
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed) return typed;
                var descendant = FindVisualChild<T>(child);
                if (descendant != null) return descendant;
            }
            return null;
        }

        private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T match) return match;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        private void StartAutoScrollTimer()
        {
            if (_autoScrollTimer == null)
            {
                _autoScrollTimer = new DispatcherTimer(DispatcherPriority.Render)
                {
                    Interval = TimeSpan.FromMilliseconds(20)
                };
                _autoScrollTimer.Tick += AutoScrollTimer_Tick;
            }
            _autoScrollTimer.Start();
        }

        private void StopAutoScrollTimer()
        {
            _autoScrollVelocity = 0;
            _autoScrollTimer?.Stop();
        }

        private void AutoScrollTimer_Tick(object? sender, EventArgs e)
        {
            if (!_isDragging || _autoScrollVelocity == 0) return;

            var sv = GetTodoScrollViewer();
            if (sv == null || sv.ScrollableHeight <= 0) return;

            double oldOffset = sv.VerticalOffset;
            double newOffset = Math.Clamp(oldOffset + _autoScrollVelocity, 0, sv.ScrollableHeight);
            if (Math.Abs(newOffset - oldOffset) > 0.1)
            {
                sv.ScrollToVerticalOffset(newOffset);
                UpdateDragPositionAndSlots();
            }
        }

        private void CheckAutoScrollZone(WinPoint currentPos)
        {
            const double edgeThreshold = 36.0;
            double listHeight = TodoList.ActualHeight;

            if (listHeight <= 0)
            {
                _autoScrollVelocity = 0;
                return;
            }

            if (currentPos.Y < edgeThreshold)
            {
                double d = edgeThreshold - currentPos.Y;
                _autoScrollVelocity = -Math.Min(9.0, Math.Max(2.0, d * 0.25));
            }
            else if (currentPos.Y > listHeight - edgeThreshold)
            {
                double d = currentPos.Y - (listHeight - edgeThreshold);
                _autoScrollVelocity = Math.Min(9.0, Math.Max(2.0, d * 0.25));
            }
            else
            {
                _autoScrollVelocity = 0;
            }
        }

        private void TodoList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 双击第二次按下：取消拖拽候选，让本次点击只走双击逻辑
            if (e.ClickCount >= 2)
            {
                _dragItem = null;
                _dragContainer = null;
                _isDragging = false;
                if (TodoList.IsMouseCaptured) TodoList.ReleaseMouseCapture();
                return;
            }

            if (IsClickOnInteractiveControl(e.OriginalSource as DependencyObject))
            {
                _dragItem = null;
                _dragContainer = null;
                return;
            }

            var container = FindAncestor<System.Windows.Controls.ListViewItem>(e.OriginalSource as DependencyObject);
            if (container != null && container.DataContext is TodoItem item)
            {
                _dragItem = item;
                _dragContainer = container;
                _dragStartPos = e.GetPosition(TodoList);
                _lastMousePos = _dragStartPos;
                _isDragging = false;
                _dragStartIndex = _items.IndexOf(item);
                _targetDropIndex = _dragStartIndex;

                _dragGrabOffsetY = e.GetPosition(_dragContainer).Y;
                _dragStartContainerTopInList = _dragContainer.TranslatePoint(new WinPoint(0, 0), TodoList).Y;

                var sv = GetTodoScrollViewer();
                _dragStartScrollOffset = sv?.VerticalOffset ?? 0;
            }
        }

        private void TodoList_PreviewMouseMove(object sender, WinMouse e)
        {
            if (_dragItem == null || _dragContainer == null || e.LeftButton != MouseButtonState.Pressed)
                return;

            var currentPos = e.GetPosition(TodoList);
            _lastMousePos = currentPos;
            var deltaY = currentPos.Y - _dragStartPos.Y;

            // 移动超过阈值才启动拖拽状态，保护正常单击与双击（6px 容纳双击时的微抖动）
            if (!_isDragging && Math.Abs(deltaY) > 6)
            {
                _isDragging = true;
                TodoList.CaptureMouse();
                WinPanel.SetZIndex(_dragContainer, 999);
                _dragContainer.Opacity = 0.88;

                var sv = GetTodoScrollViewer();
                _dragStartScrollOffset = sv?.VerticalOffset ?? 0;
                _dragStartContainerTopInList = _dragContainer.TranslatePoint(new WinPoint(0, 0), TodoList).Y;

                _itemInitialBounds.Clear();
                for (int i = 0; i < _items.Count; i++)
                {
                    var container = TodoList.ItemContainerGenerator.ContainerFromItem(_items[i]) as System.Windows.Controls.ListViewItem;
                    if (container != null)
                    {
                        if (container.RenderTransform is not TranslateTransform trans || trans.IsFrozen)
                        {
                            container.RenderTransform = new TranslateTransform(0, 0);
                        }
                        double top = container.TranslatePoint(new WinPoint(0, 0), TodoList).Y;
                        _itemInitialBounds.Add((top, container.ActualHeight));
                    }
                    else
                    {
                        _itemInitialBounds.Add((0, 0));
                    }
                }

                StartAutoScrollTimer();
            }

            if (!_isDragging) return;

            CheckAutoScrollZone(currentPos);
            UpdateDragPositionAndSlots(currentPos);
        }

        private void UpdateDragPositionAndSlots(WinPoint? mousePos = null)
        {
            if (!_isDragging || _dragContainer == null || _dragItem == null) return;

            var currentPos = mousePos ?? _lastMousePos;
            var sv = GetTodoScrollViewer();
            double currentScrollOffset = sv?.VerticalOffset ?? 0;

            double desiredVisualTop = currentPos.Y - _dragGrabOffsetY;
            double maxVisualTop = Math.Max(0, TodoList.ActualHeight - _dragContainer.ActualHeight);
            double clampedVisualTop = Math.Clamp(desiredVisualTop, 0, maxVisualTop);

            double scrollDelta = currentScrollOffset - _dragStartScrollOffset;
            double currentBaseTop = _dragStartContainerTopInList - scrollDelta;
            double transformY = clampedVisualTop - currentBaseTop;

            if (_dragContainer.RenderTransform is TranslateTransform dragTransform && !dragTransform.IsFrozen)
            {
                dragTransform.Y = transformY;
            }
            else
            {
                _dragContainer.RenderTransform = new TranslateTransform(0, transformY);
            }

            int newTargetIndex = _dragStartIndex;

            bool isAtTopEdge = clampedVisualTop <= 6 || (currentPos.Y <= 28 && (sv == null || sv.VerticalOffset <= 2));
            bool isAtBottomEdge = (clampedVisualTop >= maxVisualTop - 6 && maxVisualTop > 0) ||
                                  (currentPos.Y >= TodoList.ActualHeight - 28 && (sv == null || sv.VerticalOffset >= (sv.ScrollableHeight - 2)));

            if (isAtTopEdge)
            {
                newTargetIndex = 0;
            }
            else if (isAtBottomEdge)
            {
                newTargetIndex = _items.Count - 1;
            }
            else
            {
                double dragCenterY = clampedVisualTop + _dragContainer.ActualHeight / 2;

                for (int i = 0; i < _items.Count; i++)
                {
                    if (i == _dragStartIndex || i >= _itemInitialBounds.Count) continue;

                    double otherBaseCenterY = _itemInitialBounds[i].Top - scrollDelta + _itemInitialBounds[i].Height / 2;

                    if (i < _dragStartIndex)
                    {
                        if (dragCenterY < otherBaseCenterY)
                        {
                            newTargetIndex = Math.Min(newTargetIndex, i);
                        }
                    }
                    else if (i > _dragStartIndex)
                    {
                        if (dragCenterY > otherBaseCenterY)
                        {
                            newTargetIndex = Math.Max(newTargetIndex, i);
                        }
                    }
                }
            }

            if (newTargetIndex != _targetDropIndex)
            {
                _targetDropIndex = newTargetIndex;
                double itemHeight = _dragContainer.ActualHeight + 4;

                for (int i = 0; i < _items.Count; i++)
                {
                    if (i == _dragStartIndex) continue;
                    var container = TodoList.ItemContainerGenerator.ContainerFromItem(_items[i]) as System.Windows.Controls.ListViewItem;
                    if (container == null) continue;

                    double targetOffsetY = 0;
                    if (_targetDropIndex > _dragStartIndex)
                    {
                        if (i > _dragStartIndex && i <= _targetDropIndex)
                        {
                            targetOffsetY = -itemHeight;
                        }
                    }
                    else if (_targetDropIndex < _dragStartIndex)
                    {
                        if (i >= _targetDropIndex && i < _dragStartIndex)
                        {
                            targetOffsetY = itemHeight;
                        }
                    }

                    if (container.RenderTransform is not TranslateTransform trans || trans.IsFrozen)
                    {
                        trans = new TranslateTransform(0, 0);
                        container.RenderTransform = trans;
                    }

                    var anim = new DoubleAnimation(targetOffsetY, new Duration(TimeSpan.FromMilliseconds(160)))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    };
                    trans.BeginAnimation(TranslateTransform.YProperty, anim);
                }
            }
        }

        private void ResetAllDragVisuals()
        {
            StopAutoScrollTimer();
            foreach (var it in _items)
            {
                var container = TodoList.ItemContainerGenerator.ContainerFromItem(it) as System.Windows.Controls.ListViewItem;
                if (container != null)
                {
                    WinPanel.SetZIndex(container, 0);
                    container.BeginAnimation(UIElement.OpacityProperty, null);
                    container.Opacity = 1.0;
                    if (container.RenderTransform is TranslateTransform trans && !trans.IsFrozen)
                    {
                        trans.BeginAnimation(TranslateTransform.YProperty, null);
                        trans.Y = 0;
                    }
                    container.RenderTransform = new TranslateTransform(0, 0);
                }
            }
        }

        private void TodoList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            // 双击优先：隧道阶段用 ClickCount 判定，绕开可能被拖拽吞掉的冒泡 MouseDoubleClick。
            // 到达此处时鼠标已抬起，OpenDialog 安全；Handled=true 阻止后续渲染为单击拖拽。
            if (e.ClickCount >= 2)
            {
                if (_isDragging)
                {
                    // 双击过程中被误判为拖拽：撤销拖拽状态与视觉，避免落位错位
                    _isDragging = false;
                    _dragItem = null;
                    _dragContainer = null;
                    _dragStartIndex = -1;
                    _targetDropIndex = -1;
                    _itemInitialBounds.Clear();
                    StopAutoScrollTimer();
                    TodoList.ReleaseMouseCapture();
                    ResetAllDragVisuals();
                }
                DiagnosticLogger.RecordStep("Todo", $"隧道双击到达 ClickCount={e.ClickCount}");
                e.Handled = true;
                HandleTodoDoubleClick(e.OriginalSource as DependencyObject);
                return;
            }

            if (!_isDragging)
            {
                _dragItem = null;
                _dragContainer = null;
                return;
            }

            int fromIndex = _dragStartIndex;
            int toIndex = _targetDropIndex;
            var dragItem = _dragItem;

            // 必须在 ReleaseMouseCapture 之前将 _isDragging 设为 false，
            // 避免 Release 激发的 LostMouseCapture 事件将目标索引意外重置为 -1
            _isDragging = false;
            _dragItem = null;
            _dragContainer = null;
            _dragStartIndex = -1;
            _targetDropIndex = -1;
            _itemInitialBounds.Clear();

            TodoList.ReleaseMouseCapture();
            ResetAllDragVisuals();

            if (toIndex >= 0 && toIndex != fromIndex && toIndex < _items.Count && dragItem != null)
            {
                _items.Move(fromIndex, toIndex);
                SortCompletedToBottom(); // 拖拽后仍保持已完成沉底
                _todoService.SaveTodos(_items);
                AnimateItemFadeIn(dragItem);
            }

            e.Handled = true;
        }

        private void AnimateItemFadeIn(TodoItem item)
        {
            var container = TodoList.ItemContainerGenerator.ContainerFromItem(item) as System.Windows.Controls.ListViewItem;
            if (container == null) return;
            var fade = new DoubleAnimation(0.5, 1.0, new Duration(TimeSpan.FromMilliseconds(200)))
            {
                FillBehavior = FillBehavior.Stop
            };
            fade.Completed += (s, e) =>
            {
                container.BeginAnimation(UIElement.OpacityProperty, null);
                container.Opacity = 1.0;
            };
            container.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        private void LoadSettings()
        {
            var settings = _settingsManager.Settings;
            SetPinned(settings.TodoIsPinned);
            ApplyPassThroughState(settings.TodoIsPassThrough);
        }

        private void SaveSettings()
        {
            var settings = _settingsManager.Settings;
            settings.TodoIsPinned = _isPinned;
            settings.TodoIsPassThrough = _isPassThrough;
            _settingsManager.SaveSettings(settings);
        }

        // ══════════════════════════════════════════════
        // 窗口大小与位置记忆 / 恢复 / 越界保护
        // ══════════════════════════════════════════════
        private void ApplyInitialOrSavedBounds()
        {
            var settings = _settingsManager.Settings;
            if (settings.TodoWindowLeft.HasValue &&
                settings.TodoWindowTop.HasValue &&
                settings.TodoWindowWidth.HasValue &&
                settings.TodoWindowHeight.HasValue)
            {
                double savedLeft   = settings.TodoWindowLeft.Value;
                double savedTop    = settings.TodoWindowTop.Value;
                double savedWidth  = Math.Max(330, settings.TodoWindowWidth.Value); // 新增📅新建事件按钮，保证标题栏按钮组完整显示
                double savedHeight = Math.Max(MinHeight, settings.TodoWindowHeight.Value);

                if (IsWindowBoundsVisible(savedLeft, savedTop, savedWidth, savedHeight))
                {
                    Width  = savedWidth;
                    Height = savedHeight;
                    Left   = savedLeft;
                    Top    = savedTop;

                    // 启动时统一向内让出安全边距，避免窗口紧贴屏幕边缘或半落在屏幕外，
                    // 保证开机/重启后第一眼就是完整待办列表。
                    try
                    {
                        var area = SystemParameters.WorkArea;
                        const double startupEdgeMargin = 28;
                        if (Left <= area.Left + startupEdgeMargin)
                            Left = area.Left + startupEdgeMargin;
                        else if (Left + Width >= area.Right - startupEdgeMargin)
                            Left = area.Right - Width - startupEdgeMargin;
                    }
                    catch { }

                    // 高 DPI / 多屏 / 分辨率变化后，旧坐标可能让窗口大半落在屏幕外；
                    // 自动夹回重叠面积最大的显示器工作区，保证每次打开都完整可见。
                    ClampWindowIntoWorkArea();

                    return;
                }
            }

            // 首次启动或保存的坐标已在屏幕外（如外接显示器断开），恢复默认右上角
            ResetToDefaultPosition(false);
        }

        /// <summary>
        /// 将窗口完整夹回重叠面积最大的显示器工作区，避免高 DPI / 分辨率变化后
        /// 旧坐标导致窗口大半落在屏幕外，用户打开后看不到待办内容。
        /// </summary>
        private void ClampWindowIntoWorkArea()
        {
            try
            {
                double w = ActualWidth > 0 ? ActualWidth : Width;
                double h = ActualHeight > 0 ? ActualHeight : Height;
                if (w <= 0 || h <= 0) return;

                var current = new Rect(Left, Top, w, h);
                Rect? best = null;
                double bestOverlap = -1;

                foreach (var scr in System.Windows.Forms.Screen.AllScreens)
                {
                    double scale = NativeMethods.GetScaleForPoint(scr.Bounds.Left + 1, scr.Bounds.Top + 1);
                    var logical = new Rect(
                        scr.Bounds.Left / scale,
                        scr.Bounds.Top / scale,
                        scr.Bounds.Width / scale,
                        scr.Bounds.Height / scale);

                    var inter = current;
                    inter.Intersect(logical);
                    double overlap = inter.IsEmpty ? 0 : inter.Width * inter.Height;
                    if (overlap > bestOverlap)
                    {
                        bestOverlap = overlap;
                        best = logical;
                    }
                }

                if (best == null) return;
                var area = best.Value;
                const double margin = 16;

                double minLeft = area.Left + margin;
                double maxLeft = area.Right - w - margin;
                double minTop = area.Top + margin;
                double maxTop = area.Bottom - h - margin;

                Left = maxLeft >= minLeft
                    ? Math.Min(Math.Max(Left, minLeft), maxLeft)
                    : minLeft;
                Top = maxTop >= minTop
                    ? Math.Min(Math.Max(Top, minTop), maxTop)
                    : minTop;
            }
            catch { }
        }

        private bool IsWindowBoundsVisible(double left, double top, double width, double height)
        {
            try
            {
                var virtualRect = new Rect(
                    SystemParameters.VirtualScreenLeft,
                    SystemParameters.VirtualScreenTop,
                    SystemParameters.VirtualScreenWidth,
                    SystemParameters.VirtualScreenHeight);

                var winRect = new Rect(left, top, width, height);
                winRect.Intersect(virtualRect);

                // 窗口在可视区域内至少有 60x40 像素的有效面积（确保标题栏可点击）
                if (winRect.IsEmpty || winRect.Width < 60 || winRect.Height < 40)
                {
                    return false;
                }

                // 按各显示器自身 DPI 将物理屏幕边界换算为 WPF 逻辑坐标进行比对（兼容混合 DPI 多显示器）
                var probeDip = new WinPoint(left + 30, top + 20);
                var centerDip = new WinPoint(left + width / 2, top + height / 2);

                foreach (var scr in System.Windows.Forms.Screen.AllScreens)
                {
                    double scale = NativeMethods.GetScaleForPoint(scr.Bounds.Left + 1, scr.Bounds.Top + 1);
                    var logicalBounds = new Rect(
                        scr.Bounds.Left / scale,
                        scr.Bounds.Top / scale,
                        scr.Bounds.Width / scale,
                        scr.Bounds.Height / scale);

                    if (logicalBounds.Contains(probeDip) || logicalBounds.Contains(centerDip))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        public void ResetToDefaultPosition(bool save = true)
        {
            var area = SystemParameters.WorkArea;
            Width  = 310;
            Height = Width * 1.3;
            Left   = area.Right - Width - 20;
            Top    = area.Top + 20;

            if (save)
            {
                SaveWindowBounds();
            }
        }

        public void SaveWindowBounds()
        {
            if (double.IsNaN(Left) || double.IsNaN(Top) || double.IsNaN(Width) || double.IsNaN(Height) ||
                double.IsInfinity(Left) || double.IsInfinity(Top) || double.IsInfinity(Width) || double.IsInfinity(Height))
            {
                return;
            }

            var settings = _settingsManager.Settings;
            settings.TodoWindowLeft   = Left;
            settings.TodoWindowTop    = Top;
            settings.TodoWindowWidth  = Math.Max(MinWidth, Width);
            settings.TodoWindowHeight = Math.Max(MinHeight, Height);
            // 纯窗口几何边界保存静默落盘，不触发全应用主题重绘
            _settingsManager.SaveSettings(settings, notify: false);
        }

        /// <summary>
        /// 热重载：外部同步工具（OneDrive/坚果云）更新 jsonl 后，重新读取磁盘数据并刷新界面。
        /// 仅当磁盘内容与内存确实不同才替换，且保留正在计时的条目的运行时状态，避免打断心流。
        /// 由 App 的 DataWatchService 触发。
        /// </summary>
        public void ReloadFromDiskIfChanged()
        {
            try
            {
                // 1) 待办：以磁盘为准重建，但保留正在计时条目的运行态
                var diskTodos = _todoService.LoadTodos();
                var runningStates = _items.Where(i => i.TimerRunning)
                    .ToDictionary(i => i.Id, i => new { i.TimerStart, i.TimerAccumulatedSec });

                bool todosChanged = diskTodos.Count != _items.Count
                    || diskTodos.Any(d =>
                    {
                        var mem = _items.FirstOrDefault(i => i.Id == d.Id);
                        return mem == null || mem.Title != d.Title || mem.IsCompleted != d.IsCompleted
                               || mem.DueDate != d.DueDate || mem.Priority != d.Priority
                               || mem.RepeatRule != d.RepeatRule || mem.RepeatWeekday != d.RepeatWeekday
                               || mem.Order != d.Order || mem.CompletedAt != d.CompletedAt
                               || mem.TimerMode != d.TimerMode || mem.TimerTargetSec != d.TimerTargetSec
                               || mem.ReminderEnabled != d.ReminderEnabled
                               || mem.RemindDays != d.RemindDays || mem.RemindHours != d.RemindHours
                               || mem.RemindMinutes != d.RemindMinutes
                               || mem.SubTasks.Count != d.SubTasks.Count
                               || mem.LinkedEventId != d.LinkedEventId;
                    });

                if (todosChanged)
                {
                    foreach (var d in diskTodos)
                    {
                        if (runningStates.TryGetValue(d.Id, out var st) && d.HasTimer)
                        {
                            d.TimerRunning = true;
                            d.TimerStart = st.TimerStart;
                            d.TimerAccumulatedSec = st.TimerAccumulatedSec;
                        }
                    }
                    _items.Clear();
                    foreach (var d in diskTodos) _items.Add(d);
                    SortCompletedToBottom();
                    RefreshTodoFilter();
                    UpdateEmptyPlaceholder();
                    DiagnosticLogger.RecordStep("Watch", $"热重载待办 {_items.Count} 条");
                }

                // 2) 事件：通知事件窗口刷新（若打开），并同步主页速览条
                if (_eventWindow != null && _eventWindow.IsLoaded)
                    _eventWindow.ReloadFromDisk();
                RefreshUpcomingEvents();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Watch", $"热重载失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 确保待办与回收站数据立即刷盘并释放存储资源
        /// </summary>
        public void FlushAndDispose()
        {
            try { _miniCapsule?.CloseSilently(); } catch { }
            try { _eventWindow?.FlushAndClose(); } catch { }
            _todoService.Dispose();
            _recycleBinService.Dispose();
            _eventService.Dispose();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            SaveWindowBounds();
            _todoService.Flush();
            if (App.IsExiting)
            {
                base.OnClosing(e);
                return;
            }
            e.Cancel = true;
            SafeHide();
        }
    }
}
