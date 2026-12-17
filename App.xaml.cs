using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using PinToDesk.Common;
using PinToDesk.Services;

namespace PinToDesk
{
    public partial class App : System.Windows.Application
    {
        public static bool IsExiting { get; set; } = false;
        private static Mutex? _singleInstanceMutex;

        private SettingsManager?     _settingsManager;
        private KeyboardHookService? _keyboardHookService;
        private TrayHelper?          _trayHelper;
        private MainWindow?          _todoWindow;
        private AgentNoticeWindow?   _agentNoticeWindow;
        private QuickCaptureWindow?  _quickCaptureWindow;
        private AgentWebhookService? _webhookService;
        private SnapshotBackupService? _snapshotService;
        private DataWatchService?    _dataWatchService;
        private UndoRedoService?     _undoRedo;
        private GuardService?        _guardService;
        // 守护进程通过文件信号请求 Ctrl+D toggle（守护用 Win32 直接操作窗口会绕过 WPF
        // IsVisibleChanged，导致通知栏不同步）。主程序轻量轮询该文件，变化即切换两窗。
        private DispatcherTimer?     _toggleSignalTimer;
        private string               _lastToggleSignal = string.Empty;

        public KeyboardHookService? KeyboardHookService => _keyboardHookService;
        /// <summary>全局撤销/重做服务（完成待办 / 变更事件 / 确认通知统一快照）</summary>
        public static UndoRedoService UndoRedo { get; } = new();

        /// <summary>
        /// Ctrl+Z / Ctrl+Y 是否应由本应用拦截。
        /// 只有当前台窗口属于本进程、且键盘焦点不在文本输入框时，才拦截用于数据撤销/重做；
        /// 否则放行给系统，避免全局键盘钩子劫持其他应用的撤销快捷键。
        /// </summary>
        private static bool ShouldInterceptUndoRedo()
        {
            try
            {
                // 1. 前台窗口必须属于本进程（主窗/事件窗/通知栏/编辑框等任一子窗口均可）
                IntPtr fg = NativeMethods.GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;
                NativeMethods.GetWindowThreadProcessId(fg, out uint fgPid);
                if (fgPid != (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return false;

                // 2. 焦点在文本输入框时放行，让用户能用输入框自带的文字撤销（撤销刚打的字）
                var focused = System.Windows.Input.Keyboard.FocusedElement;
                if (focused is System.Windows.Controls.Primitives.TextBoxBase) return false;

                return true;
            }
            catch
            {
                // 判断失败一律放行，绝不因本应用异常而吞掉其他应用的快捷键
                return false;
            }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            // 0. 全局未捕获异常守卫与日志记录
            SetupExceptionHandling();
            DispatcherUnhandledException += App_DispatcherUnhandledException;

            // 0.0 守护进程模式：常驻系统托盘、独占全局 Ctrl+D、主程序掉了自动拉起
            bool isGuardMode = e.Args.Any(a =>
                string.Equals(a, "--guard", StringComparison.OrdinalIgnoreCase));
            if (isGuardMode)
            {
                StartGuardMode(e);
                return;
            }

            // 0.1 系统级单实例互斥锁
            // 注意：Mutex 被"遗留/假活"进程占用时，createdNew 也会是 false。
            // 如果此时直接弹 AlreadyRunningWindow 再退出，就会出现"进程在、窗口无、
            // 零日志、Ctrl+D 无响应"的假活态（守护写信号却没人消费）。
            // 因此这里先判断锁的真实持有者是否仍在：读握手文件里的 PID，若该 PID
            // 的进程已不存在，则视为遗留锁—— Dispose 掉并重新抢占，继续正常启动。
            const string mutexName = "PinToDesk_SingleInstance_Mutex_li5bo5";
            _singleInstanceMutex = new Mutex(true, mutexName, out bool createdNew);
            if (!createdNew && !IsMutexOwnerAlive())
            {
                // 遗留/假活锁：释放本地句柄后重新独占
                try { _singleInstanceMutex.Close(); } catch { }
                _singleInstanceMutex = null;
                try
                {
                    // 清理可能残留的握手文件，避免下一轮判断误用
                    if (System.IO.File.Exists(AppPaths.MainReady))
                        System.IO.File.Delete(AppPaths.MainReady);
                }
                catch { }
                _singleInstanceMutex = new Mutex(true, mutexName, out createdNew);
            }
            if (!createdNew)
            {
                // 确实有活跃主程序实例：加载配置以确保提示窗匹配主题设置（浅色/深色）
                try
                {
                    _settingsManager = new SettingsManager();
                    ThemeManager.Initialize(_settingsManager);
                }
                catch { }

                var alreadyRunningDialog = new AlreadyRunningWindow();
                alreadyRunningDialog.ShowDialog();
                Shutdown();
                return;
            }

            base.OnStartup(e);

            // 0.2 启动异常诊断与崩溃前操作轨迹服务
            DiagnosticLogger.Initialize();
            SessionEnding += (s, ev) =>
            {
                IsExiting = true;
                _todoWindow?.FlushAndDispose();
                DiagnosticLogger.Shutdown("SessionEnding");
            };

            // 1. 初始化统一配置管理器、全局主题引擎与开机自启路径自校准
            _settingsManager = new SettingsManager();
            ThemeManager.Initialize(_settingsManager);
            AutoStartHelper.CheckAndSyncPath();

            // 2. 实例化待办主窗口与 Fluent 系统托盘
            _todoWindow = new MainWindow(_settingsManager);
            _trayHelper = new TrayHelper(this, _settingsManager, _todoWindow);
            _todoWindow.SetTray(_trayHelper);

            // 2.1 Agent 任务通知中枢：Webhook 接收端 + 侧边栏
            var curSettings = _settingsManager.Settings;
            if (curSettings.WebhookEnabled)
            {
                _webhookService = new AgentWebhookService(curSettings.WebhookPort, curSettings.WebhookAutoPopup);
                _webhookService.Start();
            }
            _agentNoticeWindow = new AgentNoticeWindow(_settingsManager, _webhookService);
            _agentNoticeWindow.BindOwner(_todoWindow);

            // 2.1.1 撤销/重做：数据恢复后让待办、事件、通知三处界面统一刷新
            _undoRedo = UndoRedo;
            _undoRedo.Restored += () =>
            {
                try
                {
                    _todoWindow?.ReloadFromDiskIfChanged();
                    _agentNoticeWindow?.NotifyDataRestored();
                    DiagnosticLogger.RecordStep("UndoRedo", "数据快照已恢复并刷新界面");
                }
                catch { }
            };

            // 2.2 自动快照备份：每天首次启动备份 Data/*.jsonl，保留最近 7 天
            if (curSettings.SnapshotBackupEnabled)
            {
                _snapshotService = new SnapshotBackupService();
                _snapshotService.EnsureTodaySnapshot();
            }

            // 2.3 热重载：外部同步工具更新 jsonl 后自动无感刷新界面
            if (curSettings.HotReloadEnabled)
            {
                _dataWatchService = new DataWatchService();
                _dataWatchService.ReloadRequested += () =>
                {
                    try { Dispatcher.BeginInvoke(new Action(() => _todoWindow?.ReloadFromDiskIfChanged())); } catch { }
                };
                _dataWatchService.Start();
            }
            // 应用自身写盘前抑制热重载误触发
            TodoService.SelfWriteSuppress = () => _dataWatchService?.SuppressSelfWrite();
            EventService.SelfWriteSuppress = () => _dataWatchService?.SuppressSelfWrite();

            // 3. 开启低级键盘钩子，注册全局快捷键并监听偏好设置热重载
            _keyboardHookService = new KeyboardHookService();
            RegisterAllHotkeys();
            _trayHelper.SubscribeHotkeysChanged(ReloadHotkeys);

            // 3.1 监听守护进程写来的 Ctrl+D toggle 信号（守护进程独占全局热键时）
            StartToggleSignalWatcher();

            // 4. 默认展现待办主窗口
            _todoWindow.Show();
            _todoWindow.Activate();

            // 4.1 写"已就绪"握手文件：告诉守护进程主程序已真正初始化完成。
            // 守护据此区分"活着且能用"与"进程在但假活"，避免误判导致 Ctrl+D 无响应。
            WriteMainReady();

            // 5. 在主消息泵进入空闲态后，二次确保托盘图标稳定显现
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                _trayHelper?.EnsureVisibleWithRetry();
            });
        }

        /// <summary>判断单实例 Mutex 的持有者是否真的是一个活着的主程序实例。</summary>
        private static bool IsMutexOwnerAlive()
        {
            try
            {
                if (!System.IO.File.Exists(AppPaths.MainReady)) return false;
                string raw = System.IO.File.ReadAllText(AppPaths.MainReady).Trim();
                var first = raw.Split('\n')[0];
                if (!int.TryParse(first, out int pid) || pid <= 0) return false;
                using var p = System.Diagnostics.Process.GetProcessById(pid);
                return !p.HasExited;
            }
            catch
            {
                // 进程不存在 / 文件读取失败 → 视为遗留锁
                return false;
            }
        }

        /// <summary>写入主程序"已就绪"握手文件（PID + UTC ticks）。</summary>
        private static void WriteMainReady()
        {
            try
            {
                AppPaths.EnsureDirectories();
                string tmp = AppPaths.MainReady + ".tmp";
                System.IO.File.WriteAllText(tmp,
                    System.Diagnostics.Process.GetCurrentProcess().Id + "\n" + DateTime.UtcNow.Ticks);
                System.IO.File.Move(tmp, AppPaths.MainReady, true);
                DiagnosticLogger.RecordStep("App", "已写主程序就绪握手文件");
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("App", $"写就绪握手失败: {ex.Message}");
            }
        }

        /// <summary>删除主程序"已就绪"握手文件（正常退出时）。</summary>
        private static void ClearMainReady()
        {
            try { if (System.IO.File.Exists(AppPaths.MainReady)) System.IO.File.Delete(AppPaths.MainReady); }
            catch { }
        }

        // ══════════════════════════════════════════════
        // 守护进程模式（--guard）：常驻托盘、独占系统级 Ctrl+D、自动拉起主程序
        // ══════════════════════════════════════════════
        private void StartGuardMode(StartupEventArgs e)
        {
            base.OnStartup(e);
            _guardService = new GuardService();
            if (!_guardService.CreatedNew)
            {
                // 已有守护进程在跑，本实例直接退出，避免两个托盘/两个热键
                DiagnosticLogger.Initialize();
                DiagnosticLogger.RecordStep("Guard", "已有守护进程，重复实例退出");
                Shutdown();
                return;
            }
            DiagnosticLogger.Initialize();
            DiagnosticLogger.RecordStep("Guard", "守护进程启动");
            _guardService.Start();

            // 守护进程 ShutdownMode=OnExplicitShutdown，无窗口也不会退出；
            // 此处挂一个空闲回调兜底确保消息泵持续运行。
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => { });
        }

        // ══════════════════════════════════════════════
        // 监听守护进程的 Ctrl+D toggle 信号
        // ══════════════════════════════════════════════
        private void StartToggleSignalWatcher()
        {
            try
            {
                // 先记录当前信号内容作为基线，避免守护进程刚启动写的历史信号导致主程序一开就切换
                _lastToggleSignal = GuardService.ToggleSignalPath != null && File.Exists(GuardService.ToggleSignalPath)
                    ? File.ReadAllText(GuardService.ToggleSignalPath)
                    : string.Empty;

                _toggleSignalTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(80)
                };
                _toggleSignalTimer.Tick += (_, _) =>
                {
                    try
                    {
                        if (!File.Exists(GuardService.ToggleSignalPath)) return;
                        string current = File.ReadAllText(GuardService.ToggleSignalPath);
                        if (string.IsNullOrEmpty(current) || current == _lastToggleSignal) return;
                        _lastToggleSignal = current;
                        DiagnosticLogger.RecordStep("Guard", "主程序收到 toggle 信号，切换两窗");
                        _todoWindow?.ToggleMainAndNotices();
                    }
                    catch { }
                };
                _toggleSignalTimer.Start();
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Guard", $"启动 toggle 信号监听失败: {ex.Message}");
            }
        }

        // ══════════════════════════════════════════════
        // 注册 / 热重载全局快捷键
        // ══════════════════════════════════════════════
        private void RegisterAllHotkeys()
        {
            if (_keyboardHookService == null || _settingsManager == null) return;

            _keyboardHookService.UnregisterAll();
            var settings = _settingsManager.Settings;

            // 唤出 / 隐藏待办清单（默认 Ctrl+D）
            // 守护进程在跑时它已独占系统级 Ctrl+D，此处不再注册，避免两个进程抢同一热键导致行为错乱；
            // 守护未启动（例如用户直接双击 exe）时，由主程序自己兜底响应。
            bool guardActive = GuardService.IsGuardRunning();
            if (!guardActive)
            {
                _keyboardHookService.RegisterHotkey(settings.HotkeyTodoTopToggle, () =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        _todoWindow?.ToggleMainAndNotices();
                    });
                });
            }

            // 撤销 / 重做：Ctrl+Z 撤销，Ctrl+Y 重做（三类数据操作统一快照）
            // 关键：必须用 Func<bool> 的"按需拦截"重载——只有本应用窗口在前台、
            // 且焦点不在文本输入框时才拦截；否则放行，绝不劫持其他应用的 Ctrl+Z/Y。
            _keyboardHookService.RegisterHotkey("Ctrl+Z", () =>
            {
                if (!ShouldInterceptUndoRedo()) return false; // 放行给系统/其他应用
                Dispatcher.BeginInvoke(() =>
                {
                    string? desc = UndoRedo.Undo();
                    if (desc != null) _trayHelper?.ShowBalloon("↶ 已撤销", desc);
                });
                return true; // 本应用消费该按键
            });
            _keyboardHookService.RegisterHotkey("Ctrl+Y", () =>
            {
                if (!ShouldInterceptUndoRedo()) return false;
                Dispatcher.BeginInvoke(() =>
                {
                    string? desc = UndoRedo.Redo();
                    if (desc != null) _trayHelper?.ShowBalloon("↷ 已重做", desc);
                });
                return true;
            });

            // 全局极速录入浮窗（默认 Alt+Space）：在任何全屏应用上方弹出
            if (settings.QuickCaptureEnabled)
            {
                _keyboardHookService.RegisterHotkey(settings.HotkeyQuickCapture, () =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_todoWindow == null) return;
                        if (_quickCaptureWindow == null)
                            _quickCaptureWindow = new QuickCaptureWindow(_todoWindow);
                        _quickCaptureWindow.ShowCapture();
                    });
                });
            }
        }

        private void ReloadHotkeys()
        {
            Dispatcher.BeginInvoke(RegisterAllHotkeys);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            IsExiting = true;
            DiagnosticLogger.RecordStep("App", "OnExit 正常退出");
            ClearMainReady();

            if (_singleInstanceMutex != null)
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
            }

            ThemeManager.Dispose();
            try { _toggleSignalTimer?.Stop(); } catch { }
            _keyboardHookService?.Dispose();
            _dataWatchService?.Dispose();
            _webhookService?.Dispose();
            _guardService?.Dispose();
            _trayHelper?.Dispose();
            _agentNoticeWindow?.CloseSilently();
            _quickCaptureWindow?.CloseSilently();
            _todoWindow?.FlushAndDispose();
            DiagnosticLogger.Shutdown("OnExit");

            base.OnExit(e);
        }

        private static void SetupExceptionHandling()
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                LogCrash("AppDomain.UnhandledException", e.ExceptionObject as Exception);
            };

            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                LogCrash("TaskScheduler.UnobservedTaskException", e.Exception);
                e.SetObserved();
            };
        }

        private long _uiExceptionWindowStartMs;
        private int _uiExceptionCountInWindow;

        private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogCrash("DispatcherUnhandledException", e.Exception);

            // 致命内存异常不强行吞掉，避免进入不可恢复状态
            if (e.Exception is OutOfMemoryException)
            {
                e.Handled = false;
                return;
            }

            // 频次熔断：若 5 秒内连续爆发超过 10 次未处理 UI 异常，停止吞异常以防陷入无限报错死循环
            long nowMs = Environment.TickCount64;
            if (nowMs - _uiExceptionWindowStartMs > 5000)
            {
                _uiExceptionWindowStartMs = nowMs;
                _uiExceptionCountInWindow = 1;
            }
            else
            {
                _uiExceptionCountInWindow++;
            }

            e.Handled = _uiExceptionCountInWindow <= 10;
        }

        private static void LogCrash(string source, Exception? ex)
        {
            if (ex == null) return;
#if PTD_DIAG
            DiagnosticLogger.LogException(source, ex);
#else
            try
            {
                AppPaths.EnsureDirectories();
                string content = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex.GetType().FullName}: {ex.Message}\r\n{ex.StackTrace}\r\n";
                if (ex.InnerException != null)
                {
                    content += $"InnerException: {ex.InnerException.GetType().FullName}: {ex.InnerException.Message}\r\n{ex.InnerException.StackTrace}\r\n";
                }
                content += new string('-', 80) + "\r\n";
                File.AppendAllText(AppPaths.CrashLog, content);
            }
            catch
            {
                // 静默保底
            }
#endif
        }
    }
}
