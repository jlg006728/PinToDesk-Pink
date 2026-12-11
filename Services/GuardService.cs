using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Windows.Threading;
using PinToDesk.Common;

namespace PinToDesk.Services
{
    /// <summary>
    /// 常驻守护进程（以 --guard 启动）：
    /// - 独占系统级 Ctrl+D 全局热键（RegisterHotKey，登录后由 Run 项拉起，独立于任何助手会话，不会被清理）
    /// - 主程序在跑：广播注册消息让主窗强制唤出
    /// - 主程序未运行：自动拉起（用户主动从托盘退出时尊重其选择，但 Ctrl+D 随时可重新打开）
    /// </summary>
    public sealed class GuardService : IDisposable
    {
        public const string GuardMutexName = "PinToDesk_Guard_Mutex_li5bo5";
        private const string MainMutexName = "PinToDesk_SingleInstance_Mutex_li5bo5";

        // 使用应用私有范围的固定消息号（WM_APP+1），
        // 守护进程与主程序各自独立注册，无需依赖 RegisterWindowMessage 的跨进程一致性。
        private const int WM_FORCE_SHOW = 0x8001;
        /// <summary>主程序订阅此消息后强制唤出主窗</summary>
        public static int ForceShowMessage => WM_FORCE_SHOW;

        /// <summary>用户主动从托盘退出时写入，守护进程据此不再自动拉起</summary>
        public static readonly string UserQuitFlag = Path.Combine(AppPaths.AppData, "guard.userquit");

        /// <summary>
        /// Ctrl+D toggle 信号文件：守护进程不直接操作主窗（Win32 ShowWindow 会绕过 WPF
        /// 的 IsVisibleChanged，导致主窗动了、通知栏不动），而是写入带时间戳的信号，
        /// 由主程序的轻量计时器读取并调用 ToggleMainAndNotices()，让两窗用 WPF 原生方式
        /// 一起显示/隐藏，从而保持同步。
        /// </summary>
        public static readonly string ToggleSignalPath = Path.Combine(AppPaths.AppData, "guard.toggle.signal");

        /// <summary>写入 toggle 信号（内容为首行时间戳 + GUID，保证每次唯一）</summary>
        public static void WriteToggleSignal()
        {
            try
            {
                AppPaths.EnsureDirectories();
                // 先写临时文件再原子替换，避免主程序读到写入中的半成品内容
                string tmp = ToggleSignalPath + ".tmp";
                File.WriteAllText(tmp, DateTime.UtcNow.Ticks + "\n" + Guid.NewGuid().ToString("N"));
                File.Move(tmp, ToggleSignalPath, true);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Guard", $"写 toggle 信号失败: {ex.Message}");
            }
        }

        private readonly Mutex _guardMutex;
        private readonly bool _createdNew;
        private readonly DispatcherTimer _watchTimer;
        private HotKeyWindow? _hotKeyWindow;
        private NotifyIcon? _tray;
        private bool _disposed;
        // 最近一次拉起主程序的时刻：宽限期内不做"假活"清理，避免把正在初始化的主程序误杀。
        private static long _lastStartTickMs;
        private const long StartGraceMs = 12000;

        public GuardService()
        {
            _guardMutex = new Mutex(true, GuardMutexName, out _createdNew);
            _watchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        }

        public bool CreatedNew => _createdNew;

        public void Start()
        {
            if (!_createdNew) return;

            AppPaths.EnsureDirectories();

            // 系统级全局热键：Ctrl+D
            try
            {
                var cp = new CreateParams { Caption = "PinToDeskGuardHotKey" };
                _hotKeyWindow = new HotKeyWindow(this);
                _hotKeyWindow.CreateHandle(cp);
                bool ok = NativeMethods.RegisterHotKey(
                    _hotKeyWindow.Handle, 1, NativeMethods.MOD_CONTROL, NativeMethods.VK_KEY_D);
                DiagnosticLogger.RecordStep("Guard", $"注册系统热键 Ctrl+D: {ok}");
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Guard", $"注册热键失败: {ex.Message}");
            }

            // 托盘图标：让用户看得见守护进程，可手动打开主窗 / 退出守护
            try
            {
                _tray = new NotifyIcon
                {
                    Icon = ExtractIcon(),
                    Text = "PinToDesk 守护中 · Ctrl+D 唤出",
                    Visible = true
                };
                var menu = new ContextMenuStrip();
                menu.Items.Add("🌸 显示 / 隐藏小日程", null, (_, _) => OnHotKey());
                menu.Items.Add("退出守护", null, (_, _) => ShutdownGuard());
                _tray.ContextMenuStrip = menu;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Guard", $"托盘初始化失败: {ex.Message}");
            }

            // 定时巡检：主程序意外消失时自动拉起
            _watchTimer.Tick += (_, _) => WatchTick();
            _watchTimer.Start();

            // 启动时若主程序未运行，立即拉起
            WatchTick();
        }

        private static Icon ExtractIcon()
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    var icon = Icon.ExtractAssociatedIcon(exe);
                    if (icon != null) return icon;
                }
            }
            catch { }
            return SystemIcons.Application;
        }

        private void WatchTick()
        {
            try
            {
                // 主程序进程在、且握手文件确认它已初始化完成 → 真正活着，跳过
                if (IsMainReadyAlive()) return;

                bool inGrace = Environment.TickCount64 - _lastStartTickMs < StartGraceMs;

                // 宽限期内只要还有主程序进程在初始化，就绝不再拉起第二个
                // （初始化期间 mutex/握手都可能还没建立，重复拉起会造成两个主程序实例）
                if (inGrace && HasMainProcess()) return;

                // 进程在（持有单实例锁）但握手文件不存在/PID 不匹配 → 假活态：
                // 这种进程不会消费 Ctrl+D toggle 信号，且占着锁让新实例起不来。先清掉它。
                if (IsMainRunning())
                {
                    DiagnosticLogger.RecordStep("Guard", "检测到主程序假活（有锁无握手），清理后重启");
                    KillFrozenMainAndClearLock();
                    StartMainProcess("假活清理后重拉");
                    return;
                }

                // 用户主动从托盘退出：尊重选择，不自动拉起（Ctrl+D 仍可重新打开）
                // 注意：Ctrl+D 会删除该标记，所以假活自愈不受影响（假活不是用户主动退出）。
                if (File.Exists(UserQuitFlag)) return;
                StartMainProcess("巡检自动拉起");
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Guard", $"巡检异常: {ex.Message}");
            }
        }

        /// <summary>是否还存在非守护的 PinToDesk 进程（主程序/假活主程序）。</summary>
        private static bool HasMainProcess()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("PinToDesk"))
                {
                    if (p.Id != Environment.ProcessId) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// 主程序是否"真正活着"：握手文件存在、PID 对应进程存活且确实是主程序（非 --guard）。
        /// 单靠 Mutex 被占用无法区分正常实例与假活进程，必须结合握手文件。
        /// </summary>
        private static bool IsMainReadyAlive()
        {
            try
            {
                if (!File.Exists(AppPaths.MainReady)) return false;
                string raw = File.ReadAllText(AppPaths.MainReady).Trim();
                var first = raw.Split('\n')[0];
                if (!int.TryParse(first, out int pid) || pid <= 0) return false;
                using var p = Process.GetProcessById(pid);
                if (p.HasExited) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>清理假活主程序进程及其单实例锁，让下一轮能干净重启。</summary>
        private static void KillFrozenMainAndClearLock()
        {
            try
            {
                // 只杀"非守护"的 PinToDesk 进程。守护只有一个（本进程持 GuardMutex），
                // 因此除自己之外同名的进程就是主程序（或假活主程序）；绝不能误杀自己，
                // 否则会出现"守护自杀 → 无人拉起 → Ctrl+D 彻底失效"。
                foreach (var p in Process.GetProcessesByName("PinToDesk"))
                {
                    try
                    {
                        if (p.Id == Environment.ProcessId) continue; // 守护自身，保留
                        p.Kill();
                        DiagnosticLogger.RecordStep("Guard", $"已清理假活主程序 PID={p.Id}");
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Guard", $"清理假活进程异常: {ex.Message}");
            }
            try { if (File.Exists(AppPaths.MainReady)) File.Delete(AppPaths.MainReady); } catch { }
            System.Threading.Thread.Sleep(400);
        }

        private void OnHotKey()
        {
            try
            {
                // 用户按 Ctrl+D = 明确想打开，清除"主动退出"标记
                try { if (File.Exists(UserQuitFlag)) File.Delete(UserQuitFlag); } catch { }

                if (IsMainReadyAlive())
                {
                    // 关键：不再用 Win32 ShowWindow 直接操作主窗——那样会绕过 WPF 的
                    // IsVisibleChanged，通知栏无法跟随主窗显隐（视频里"日程动了、通知栏不动"的根因），
                    // 而且只能强制显示、无法隐藏。改为写 toggle 信号文件，由主程序自己用
                    // WPF 原生方式切换主窗 + 通知栏，一起显示或一起隐藏。
                    WriteToggleSignal();
                    DiagnosticLogger.RecordStep("Guard", "Ctrl+D：写入 toggle 信号，交由主程序切换两窗");
                }
                else if (IsMainRunning())
                {
                    // 进程在但假活：写信号没人消费，Ctrl+D 看起来"失效"。先清掉假活进程再重拉。
                    DiagnosticLogger.RecordStep("Guard", "Ctrl+D：主程序假活，清理重开");
                    KillFrozenMainAndClearLock();
                    StartMainProcess("Ctrl+D 假活后重开");
                }
                else
                {
                    StartMainProcess("Ctrl+D 重新打开");
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Guard", $"热键处理异常: {ex.Message}");
            }
        }

        /// <summary>
        /// 从守护进程侧直接把一个窗口强制显示、还原、置顶、激活。
        /// 不依赖目标进程的消息钩子，确保 Ctrl+D 一定能唤出。
        /// </summary>
        private static void ForceShowWindow(IntPtr hwnd)
        {
            const int SW_SHOW = 5;
            const int SW_RESTORE = 9;
            if (NativeMethods.IsIconic(hwnd))
                NativeMethods.ShowWindow(hwnd, SW_RESTORE);
            else
                NativeMethods.ShowWindow(hwnd, SW_SHOW);

            const uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_SHOWWINDOW;
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, flags);
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
            NativeMethods.ForceSetForegroundWindow(hwnd);
        }

        /// <summary>检测守护进程是否在运行（主程序据此决定是否让出 Ctrl+D）</summary>
        public static bool IsGuardRunning()
        {
            try
            {
                using var m = Mutex.OpenExisting(GuardMutexName);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>检测主程序是否在运行：其单实例 Mutex 被持有即为在跑</summary>
        public static bool IsMainRunning()
        {
            try
            {
                using var m = Mutex.OpenExisting(MainMutexName);
                try
                {
                    bool acquired = m.WaitOne(0);
                    if (acquired)
                    {
                        m.ReleaseMutex();
                        return false; // Mutex 存在但无人持有 = 主程序已退出
                    }
                    return true; // 被主程序持有
                }
                catch (AbandonedMutexException)
                {
                    return false; // 主程序崩溃遗留
                }
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>启动主程序（同一 exe，不带 --guard 参数）</summary>
        private static void StartMainProcess(string reason)
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return;
            try
            {
                _lastStartTickMs = Environment.TickCount64;
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                DiagnosticLogger.RecordStep("Guard", $"{reason}：已启动主程序");
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Guard", $"{reason}失败: {ex.Message}");
            }
        }

        private void ShutdownGuard()
        {
            try
            {
                _watchTimer.Stop();
                if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            }
            catch { }
            System.Windows.Application.Current?.Shutdown();
        }

        private sealed class HotKeyWindow : NativeWindow
        {
            private readonly GuardService _owner;
            public HotKeyWindow(GuardService owner) => _owner = owner;

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == 1)
                    _owner.OnHotKey();
                base.WndProc(ref m);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _watchTimer.Stop(); } catch { }
            try
            {
                if (_hotKeyWindow?.Handle != IntPtr.Zero && _hotKeyWindow != null)
                    NativeMethods.UnregisterHotKey(_hotKeyWindow.Handle, 1);
                _hotKeyWindow?.DestroyHandle();
            }
            catch { }
            try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } } catch { }
            try { _guardMutex.Dispose(); } catch { }
        }
    }
}
