using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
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
        private readonly AgentWebhookService? _webhook;
        private readonly AgentNoticeService _service;
        private readonly ObservableCollection<AgentNotice> _notices = new();
        private readonly DispatcherTimer _timer;
        private MainWindow? _ownerTodo;
        private bool _internalHide = false;
        // 反向拖动同步：拖动侧边栏时带动主窗，避免主窗 LocationChanged 又触发 Reposition 形成回环
        private bool _syncingOwner = false;
        // 用户手动点了侧边栏关闭：保持隐藏，直到主窗下一次重新显示
        private bool _userClosed = false;
        // 打开方式：鼠标中键单击直接打开对应会话（避免与左键双击标记已处理混淆）
        private readonly SettingsManager? _settingsManager;

        // 自动弹出：首次刷新仅建立基线，之后新增的通知才触发弹出，避免历史通知打扰
        private bool _baselineInitialized = false;
        private readonly HashSet<long> _poppedNoticeIds = new();

        // 屏幕工作区缓存：拖动主窗时 Reposition 会被高频调用，避免每次都做
        // Screen.FromHandle + GetScaleForPoint 两个较重 Win32 调用（拖动不跟手的主因）。
        // 主窗位置相对缓存基准未大幅跳变（即未跨屏）时直接复用，跨屏才重算。
        private bool _screenCacheValid = false;
        private double _cacheOwnerX = 0, _cacheOwnerY = 0;
        private double _cacheSL = 0, _cacheST = 0, _cacheSR = 0, _cacheSB = 0;

        // 轮询指纹节流：通知库没变化时跳过「复制数据库 + SQLite 解析」这套重活。
        // 每 12 次 tick（约 60 秒）强制全量刷新一次兜底，防止指纹检测异常导致漏更新。
        private string _lastDbFingerprint = string.Empty;
        private int _ticksSinceFullRefresh = 0;
        private const int ForceRefreshEveryTicks = 12;

        public AgentNoticeWindow(SettingsManager? settingsManager = null, AgentWebhookService? webhook = null)
        {
            _settingsManager = settingsManager;
            _webhook = webhook;
            _service = new AgentNoticeService(webhook);
            InitializeComponent();
            NoticeList.ItemsSource = _notices;

            // Webhook 收到通知时即时刷新列表（自动弹窗由 AutoPopupFor 在 RefreshNotices 内统一处理）
            if (_webhook != null)
            {
                _webhook.NotificationReceived += (n) =>
                {
                    Dispatcher.BeginInvoke(new Action(() => RefreshNotices()));
                };
            }

            // 轮询优化：默认 5 秒，但只有通知库指纹变化（或 Webhook 推送）时才做
            // 复制数据库 + SQLite 解析这套重活；无变化时零开销，避免周期性卡顿。
            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            _timer.Tick += Timer_Tick;
            _timer.Start();

            Loaded += (s, e) => RefreshNotices();
        }

        /// <summary>
        /// 定时轮询：仅在通知库指纹变化时才执行重活（复制数据库 + SQLite 解析）。
        /// Webhook 通知走 NotificationReceived 事件即时刷新，不依赖此轮询，故指纹只覆盖系统库是安全的。
        /// </summary>
        private void Timer_Tick(object? sender, EventArgs e)
        {
            // 显隐一致性兜底：无论主窗以何种方式隐藏（Ctrl+D toggle / Win+D / 外部 Win32），
            // 通知栏都必须在数秒内与主窗对齐。正常路径下 IsVisibleChanged 已即时同步，
            // 这里防御性纠正那些绕过 WPF 事件的状态漂移（视频里"日程藏了、通知栏还在"）。
            ReconcileVisibilityWithOwner();

            // 关键：即使侧边栏当前隐藏，也必须继续检测通知库变化——新 Agent 通知到达时，
            // RefreshNotices 内部的 AutoPopupFor 会把主窗 + 侧边栏一起唤出。
            // 若此处因 !IsVisible 提前返回，隐藏期间的新通知将永远不再弹出（自动弹出失效）。
            // 指纹检测本身很轻（仅一次 FileInfo 读取），只有变化时才做复制+SQLite 解析重活。
            _ticksSinceFullRefresh++;
            string fp;
            try { fp = _service.GetDbFingerprint(); } catch { fp = string.Empty; }

            bool force = _ticksSinceFullRefresh >= ForceRefreshEveryTicks;
            if (!force && fp == _lastDbFingerprint) return;

            _lastDbFingerprint = fp;
            _ticksSinceFullRefresh = 0;
            RefreshNotices();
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
                // 主窗每次重新显示，重置"用户手动关闭"标记，让侧边栏随主窗一起回来
                _userClosed = false;
                SyncVisibilityToOwner();
                if (IsVisible) RefreshNotices();
                DiagnosticLogger.RecordStep("AgentNotice", $"侧边栏随主窗显示，当前 {_notices.Count} 条");
            }
            else
            {
                if (IsVisible) Hide();
                DiagnosticLogger.RecordStep("AgentNotice", "侧边栏随主窗隐藏");
            }
        }

        /// <summary>
        /// 显隐一致性兜底：每轮轮询把侧边栏对齐到主窗的真实可见状态。
        /// 正常 Show/Hide 已由 IsVisibleChanged 即时同步；这里只纠正事件漏发导致的状态漂移。
        /// - 主窗隐藏 → 侧边栏必须隐藏（不管用户是否手动关过）
        /// - 主窗显示且用户未手动关闭 → 侧边栏应显示
        /// 拖动中、主窗刚被自动弹出接管等情况跳过，避免与即时逻辑打架。
        /// </summary>
        private void ReconcileVisibilityWithOwner()
        {
            if (_internalHide || _draggingNotice || _ownerTodo == null) return;

            bool ownerVisible = _ownerTodo.IsVisible;
            if (!ownerVisible)
            {
                if (IsVisible) Hide();
                return;
            }

            // 主窗可见：用户手动关闭过就保持隐藏，否则对齐显示
            if (!_userClosed && !IsVisible)
            {
                SyncVisibilityToOwner();
            }
        }

        /// <summary>
        /// 统一决定侧边栏显隐：主窗可见且用户未手动关闭时才显示。
        /// </summary>
        private void SyncVisibilityToOwner()
        {
            if (_ownerTodo == null) return;
            bool shouldShow = _ownerTodo.IsVisible && !_userClosed;
            if (shouldShow)
            {
                Reposition();
                if (!IsVisible) Show();
            }
            else if (IsVisible)
            {
                Hide();
            }
        }

        private void Owner_LocationChanged(object? sender, EventArgs e)
        {
            if (_syncingOwner) return; // 反向拖动同步中，忽略主窗位移回环
            Reposition();
        }
        private void Owner_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_syncingOwner) return;
            Reposition();
        }

        /// <summary>把侧边栏放到待办窗口左侧（空间不够则右侧），顶部对齐</summary>
        private void Reposition()
        {
            if (_ownerTodo == null || !_ownerTodo.IsVisible) return;
            if (_userClosed) return;

            double gap = 10;
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = _ownerTodo.ActualHeight > 0 ? _ownerTodo.ActualHeight : _ownerTodo.Height;

            // 主窗位置相对缓存基准大幅跳变（跨屏）或首次定位时才重算屏幕工作区；
            // 否则复用缓存，让拖动/缩放时侧边栏跟随即时跟手。
            if (!_screenCacheValid
                || Math.Abs(_ownerTodo.Left - _cacheOwnerX) > 1200
                || Math.Abs(_ownerTodo.Top - _cacheOwnerY) > 1200)
            {
                var area = System.Windows.Forms.Screen.FromHandle(
                    new WindowInteropHelper(_ownerTodo).Handle).WorkingArea;
                double scale = 1.0;
                try { scale = NativeMethods.GetScaleForPoint(area.Left + 1, area.Top + 1); } catch { }
                _cacheSL = area.Left / scale;  _cacheST = area.Top / scale;
                _cacheSR = area.Right / scale; _cacheSB = area.Bottom / scale;
                _cacheOwnerX = _ownerTodo.Left; _cacheOwnerY = _ownerTodo.Top;
                _screenCacheValid = true;
            }
            double sl = _cacheSL, st = _cacheST, sr = _cacheSR, sb = _cacheSB;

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

        /// <summary>撤销/重做恢复了已处理标记文件后调用：重载标记并刷新列表</summary>
        public void NotifyDataRestored()
        {
            try
            {
                _service.ReloadHandled();
                Dispatcher.BeginInvoke(new Action(RefreshNotices));
            }
            catch { }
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

                // 需要人工关注的通知（等待确认/报错）：弹醒目 balloon，避免长时间跑任务漏看阻塞
                foreach (var n in newlyArrived.Where(x => x.NeedsAttention))
                {
                    try
                    {
                        _ownerTodo?.ShowBalloon(
                            n.StatusKind == "error" ? "🚨 Agent 任务报错" : "⏳ 等待人工确认",
                            $"{n.AppName}：{n.Title}");
                    }
                    catch { }
                }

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
                    _userClosed = false; // 新通知自动弹出时覆盖手动关闭状态
                    Reposition();
                    if (!IsVisible) Show();
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.RecordStep("AgentNotice", $"自动弹出失败: {ex.Message}");
                }
            }));
        }

        /// <summary>
        /// 中键单击：打开通知对应的 Agent 会话。左键单击不再触发打开，彻底避免与
        /// 左键双击（标记已处理）混淆。用隧道事件 PreviewMouseDown 在 ListBoxItem /
        /// ScrollViewer 之前接住，并 e.Handled=true 阻止中键触发列表自动滚动。
        /// 数据项从命中元素的 DataContext 取，不依赖 SelectedItem 赋值时机。
        /// </summary>
        private void NoticeList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Middle || e.ButtonState != MouseButtonState.Pressed) return;

            AgentNotice? notice = null;
            if (e.OriginalSource is DependencyObject src)
            {
                DependencyObject? node = src;
                while (node != null && node is not System.Windows.Controls.ListBoxItem)
                    node = VisualTreeHelper.GetParent(node);
                notice = (node as System.Windows.Controls.ListBoxItem)?.DataContext as AgentNotice;
            }
            notice ??= NoticeList.SelectedItem as AgentNotice;
            if (notice == null) return;

            e.Handled = true; // 阻止中键自动滚动
            DiagnosticLogger.RecordStep("AgentNotice", $"中键单击打开: {notice.Title} ({notice.AppName})");
            AgentLaunchService.Open(notice);
        }

        private void NoticeList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // 左键双击：标记已处理并移除（中键单击才打开，二者不再冲突）
            if (NoticeList.SelectedItem is not AgentNotice notice) return;
            App.UndoRedo.Record($"确认通知「{notice.Title}」");
            _service.MarkHandled(notice.Id);
            AgentLaunchService.TryDismissSystemToast(notice);
            _notices.Remove(notice);
            CountText.Text = $"({_notices.Count})";
            EmptyPlaceholder.Visibility = _notices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            DiagnosticLogger.RecordStep("AgentNotice", $"标记已处理 Id={notice.Id}");
        }

        /// <summary>右键菜单：在终端 / IDE / 资源管理器中打开通知对应的项目目录</summary>
        private void OpenProject_Click(object sender, RoutedEventArgs e)
        {
            var menuItem = sender as System.Windows.Controls.MenuItem;
            string target = menuItem?.Tag?.ToString() ?? "explorer";
            var notice = NoticeList.SelectedItem as AgentNotice;
            if (notice == null) return;
            if (string.IsNullOrWhiteSpace(notice.ProjectPath))
            {
                System.Windows.MessageBox.Show("这条通知没有携带项目路径（仅 Webhook 通知支持）。\n可在 Claude Code / Cursor 的 hook 中 POST projectPath 字段。",
                    "无项目路径", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                return;
            }
            AgentLaunchService.OpenInProject(notice.ProjectPath, target);
        }

        private void MarkHandledMenu_Click(object sender, RoutedEventArgs e)
        {
            if (NoticeList.SelectedItem is not AgentNotice notice) return;
            App.UndoRedo.Record($"确认通知「{notice.Title}」");
            _service.MarkHandled(notice.Id);
            AgentLaunchService.TryDismissSystemToast(notice);
            _notices.Remove(notice);
            CountText.Text = $"({_notices.Count})";
            EmptyPlaceholder.Visibility = _notices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// 标题栏「清」按钮：一键把所有未处理通知标记为已处理并清空列表。
        /// 复用单条标记的同一份持久化文件，因此可被 Ctrl+Z 撤销/重做完整恢复。
        /// 清空后刷新定时器若发现系统库指纹没变就不会重新加回（标记已过滤）。
        /// </summary>
        private void ClearAllBtn_Click(object sender, RoutedEventArgs e)
        {
            // 无提示、无确认：点击即清空；误清空可用 Ctrl+Z 撤销
            if (_notices.Count > 0)
            {
                int count = _notices.Count;
                App.UndoRedo.Record($"清空 {count} 条 Agent 通知");
                // 先把当前所有 ID 记入"已弹出"集合：撤销恢复后这些通知重新出现时，
                // 不会被 AutoPopupFor 误判为"新到达"而重复弹窗打扰用户。
                foreach (var n in _notices) _poppedNoticeIds.Add(n.Id);
                int marked = _service.MarkHandledBatch(_notices.Select(n => n.Id));

                // 关闭对应的系统 toast（尽力而为，不影响本地清空）
                foreach (var n in _notices)
                {
                    try { AgentLaunchService.TryDismissSystemToast(n); } catch { }
                }

                _notices.Clear();
                // 更新指纹基线：清空不改变系统库，但强制下一轮全量刷新确保状态一致
                try { _lastDbFingerprint = _service.GetDbFingerprint(); } catch { }
                _ticksSinceFullRefresh = 0;

                CountText.Text = "(0)";
                EmptyPlaceholder.Visibility = Visibility.Visible;
                DiagnosticLogger.RecordStep("AgentNotice", $"一键清空：{count} 条（实际标记 {marked} 条）");
            }

            // 清空后立即隐藏整个 PinToDesk（主窗 + 通知栏 + 其他子窗口）。
            // 复用主窗 SafeHide：托盘常驻，Ctrl+D 可再次唤出；撤销恢复的通知不会自动弹出打扰。
            try
            {
                _ownerTodo?.SafeHide();
                DiagnosticLogger.RecordStep("AgentNotice", "清空按钮触发：主窗与通知栏已自动隐藏");
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("AgentNotice", $"清空后自动隐藏失败: {ex.Message}");
            }
        }

        private void RefreshBtn_Click(object sender, RoutedEventArgs e) => RefreshNotices();

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            // 仅收起侧边栏，不关闭待办主窗；下次主窗重新显示（Ctrl+D 唤出）时一起回来
            _userClosed = true;
            Hide();
        }

        // 拖动侧边栏时实时带动主窗：记录按下瞬间两窗位置与鼠标屏幕坐标，
        // 之后每次 MouseMove 用实时位移同步两窗，避免 DragMove 阻塞导致"松手主窗才跳过去"。
        private bool _draggingNotice = false;
        private System.Windows.Point _dragMouseScreen0;
        private double _dragNoticeLeft0, _dragNoticeTop0;
        private double _dragOwnerLeft0, _dragOwnerTop0;
        // 拖动期间的 DPI / 屏幕工作区缓存：一次拖动内通常不跨屏，缓存后每帧只需 PointToScreen，
        // 不再反复调用 GetScaleForPoint + Screen.FromPoint（拖动发涩的主因）。跨屏时才重算。
        private double _dragScale = 1.0;
        private bool _dragScreenCacheValid = false;
        private double _dragPhysL = 0, _dragPhysT = 0, _dragPhysR = 0, _dragPhysB = 0;
        private double _dragBoundL = 0, _dragBoundT = 0, _dragBoundR = 0, _dragBoundB = 0;

        /// <summary>
        /// 拖动侧边栏标题栏：按下即记录起点并捕获鼠标，MouseMove 中按实时位移
        /// 同时移动侧边栏与主窗，使两窗像一个整体一起走。主窗位移用 _syncingOwner 抑制回环定位。
        /// </summary>
        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            if (e.ClickCount >= 2) return; // 双击标题栏不做拖动
            if (_ownerTodo == null) { DragMove(); return; }

            _dragMouseScreen0 = PointToScreen(e.GetPosition(this));
            _dragNoticeLeft0 = Left;
            _dragNoticeTop0 = Top;
            _dragOwnerLeft0 = _ownerTodo.Left;
            _dragOwnerTop0 = _ownerTodo.Top;
            RefreshDragScreenCache(_dragMouseScreen0); // 拖动起点算一次，之后复用
            _draggingNotice = true;
            ((UIElement)sender).CaptureMouse();
            e.Handled = true;
        }

        /// <summary>
        /// 计算/刷新拖动用的物理屏幕边界与 DPI 缩放。仅当鼠标移出已缓存屏幕时才重算。
        /// 结果：_dragScale（物理→逻辑）、_dragBound*（逻辑工作区）、_dragPhys*（物理工作区，用于跨屏判定）。
        /// </summary>
        private void RefreshDragScreenCache(System.Windows.Point physCursor)
        {
            try
            {
                var screen = System.Windows.Forms.Screen.FromPoint(
                    new System.Drawing.Point((int)physCursor.X, (int)physCursor.Y));
                var wa = screen.WorkingArea;
                double areaScale = 1.0;
                try { areaScale = NativeMethods.GetScaleForPoint(wa.Left + 1, wa.Top + 1); } catch { }
                if (areaScale <= 0) areaScale = 1.0;

                _dragScale = areaScale;
                _dragPhysL = wa.Left; _dragPhysT = wa.Top; _dragPhysR = wa.Right; _dragPhysB = wa.Bottom;
                _dragBoundL = wa.Left / areaScale;   _dragBoundT = wa.Top / areaScale;
                _dragBoundR = wa.Right / areaScale;  _dragBoundB = wa.Bottom / areaScale;
                _dragScreenCacheValid = true;
            }
            catch
            {
                if (_dragScale <= 0) _dragScale = 1.0;
                _dragScreenCacheValid = false;
            }
        }

        private void TitleBar_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!_draggingNotice || _ownerTodo == null) return;
            if (e.LeftButton != MouseButtonState.Pressed) { EndNoticeDrag(); return; }

            // DPI 感知：PointToScreen 返回物理像素，窗口 Left/Top 是 WPF 逻辑像素，需要换算。
            // 每帧只有这一次 PointToScreen；缩放与屏幕边界走缓存，跨屏时才重算。
            var cur = PointToScreen(e.GetPosition(this));
            if (!_dragScreenCacheValid
                || cur.X < _dragPhysL || cur.X > _dragPhysR
                || cur.Y < _dragPhysT || cur.Y > _dragPhysB)
            {
                RefreshDragScreenCache(cur);
            }
            double scale = _dragScale;
            double dx = (cur.X - _dragMouseScreen0.X) / scale;
            double dy = (cur.Y - _dragMouseScreen0.Y) / scale;

            double targetNoticeLeft = _dragNoticeLeft0 + dx;
            double targetNoticeTop = _dragNoticeTop0 + dy;
            double targetOwnerLeft = _dragOwnerLeft0 + dx;
            double targetOwnerTop = _dragOwnerTop0 + dy;

            // 整体边界保护：把主窗 + 通知栏当作一个窗口组钳制在当前屏幕工作区内（用缓存边界）
            double noticeW = ActualWidth > 0 ? ActualWidth : Width;
            double noticeH = ActualHeight > 0 ? ActualHeight : Height;
            double ownerW = _ownerTodo.ActualWidth > 0 ? _ownerTodo.ActualWidth : _ownerTodo.Width;
            double ownerH = _ownerTodo.ActualHeight > 0 ? _ownerTodo.ActualHeight : _ownerTodo.Height;

            double groupLeft   = Math.Min(targetNoticeLeft, targetOwnerLeft);
            double groupTop    = Math.Min(targetNoticeTop, targetOwnerTop);
            double groupRight  = Math.Max(targetNoticeLeft + noticeW, targetOwnerLeft + ownerW);
            double groupBottom = Math.Max(targetNoticeTop + noticeH, targetOwnerTop + ownerH);

            double shiftX = 0;
            if (groupLeft < _dragBoundL) shiftX = _dragBoundL - groupLeft;
            else if (groupRight > _dragBoundR) shiftX = _dragBoundR - groupRight;

            double shiftY = 0;
            if (groupTop < _dragBoundT) shiftY = _dragBoundT - groupTop;
            else if (groupBottom > _dragBoundB) shiftY = _dragBoundB - groupBottom;

            targetNoticeLeft += shiftX; targetNoticeTop += shiftY;
            targetOwnerLeft  += shiftX; targetOwnerTop  += shiftY;

            Left = targetNoticeLeft;
            Top = targetNoticeTop;

            _syncingOwner = true;
            try
            {
                _ownerTodo.Left = targetOwnerLeft;
                _ownerTodo.Top = targetOwnerTop;
            }
            finally { _syncingOwner = false; }
            e.Handled = true;
        }

        private void TitleBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_draggingNotice) return;
            EndNoticeDrag();
        }

        private void EndNoticeDrag()
        {
            if (!_draggingNotice) return;
            _draggingNotice = false;
            try { ReleaseMouseCapture(); } catch { }
            // 拖动结束后补一次显隐对齐
            SyncVisibilityToOwner();
            DiagnosticLogger.RecordStep("AgentNotice", "拖动侧边栏结束，两窗位置已同步");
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
