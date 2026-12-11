using System;
using System.IO;
using System.Linq;
using System.Threading;
using PinToDesk.Common;

namespace PinToDesk.Services
{
    /// <summary>
    /// 热重载：监听 Data 目录下 *.jsonl 的外部变化（OneDrive / 坚果云同步回来时），
    /// 触发 ReloadRequested 让 UI 无感刷新，避免多端冲突时界面显示旧数据。
    /// 应用自身保存文件也会触发，需通过标记抑制抖动。
    /// </summary>
    public class DataWatchService : IDisposable
    {
        private FileSystemWatcher? _watcher;
        private System.Threading.Timer? _debounceTimer;
        private int _selfWriteSuppressUntilMs;
        private readonly object _lock = new();

        /// <summary>检测到外部文件变化后触发（UI 线程订阅）</summary>
        public event Action? ReloadRequested;

        /// <summary>应用自身即将写盘，调用此方法在短时间内抑制热重载误触发</summary>
        public void SuppressSelfWrite(int milliseconds = 1500)
        {
            long until = Environment.TickCount64 + milliseconds;
            Volatile.Write(ref _selfWriteSuppressUntilMs, until > int.MaxValue ? int.MaxValue : (int)until);
        }

        public void Start()
        {
            try
            {
                if (!Directory.Exists(AppPaths.AppData)) return;
                _watcher = new FileSystemWatcher(AppPaths.AppData)
                {
                    IncludeSubdirectories = false,
                    Filter = "*.jsonl",
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
                };
                _watcher.Changed += OnFileChanged;
                _watcher.Created += OnFileChanged;
                _watcher.Deleted += OnFileChanged;
                _watcher.Renamed += OnFileChanged;
                _watcher.EnableRaisingEvents = true;
                _debounceTimer = new System.Threading.Timer(FlushPending, null, Timeout.Infinite, Timeout.Infinite);
                DiagnosticLogger.RecordStep("Watch", "Data 目录热重载监听已启动");
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Watch", $"启动失败: {ex.Message}");
            }
        }

        private void OnFileChanged(object sender, FileSystemEventArgs e)
        {
            // 抑制应用自身写盘触发的抖动
            if (Environment.TickCount64 < Volatile.Read(ref _selfWriteSuppressUntilMs)) return;
            // 防抖：500ms 内多次变化合并为一次刷新
            try { _debounceTimer?.Change(500, Timeout.Infinite); } catch { }
        }

        private void FlushPending(object? state)
        {
            try { ReloadRequested?.Invoke(); } catch { }
        }

        public void Dispose()
        {
            try { if (_watcher != null) _watcher.EnableRaisingEvents = false; } catch { }
            _watcher?.Dispose();
            _debounceTimer?.Dispose();
        }
    }
}
