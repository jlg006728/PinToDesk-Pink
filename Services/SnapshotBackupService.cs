using System;
using System.IO;
using System.Linq;
using PinToDesk.Common;

namespace PinToDesk.Services
{
    /// <summary>
    /// 自动快照备份：每天首次运行时把 Data 目录下的 *.jsonl / settings 复制一份到
    /// Data/backups/yyyy-MM-dd/，并自动清理超过保留天数（默认 7 天）的旧快照。
    /// 适合把整个文件夹放进 OneDrive / 坚果云的用户，避免多端冲突覆盖后无法找回。
    /// </summary>
    public class SnapshotBackupService
    {
        private const int RetentionDays = 7;
        private static readonly string[] SnapshotFiles =
        {
            "todos.jsonl", "events.jsonl", "settings.jsonl", "recycle_bin.jsonl",
            "todo_archive.jsonl", "agent_notices_handled.txt", "agent_webhook.jsonl"
        };

        /// <summary>若今天尚未备份则执行快照；返回是否新建了快照</summary>
        public bool EnsureTodaySnapshot()
        {
            try
            {
                string day = DateTime.Now.ToString("yyyy-MM-dd");
                string dayDir = Path.Combine(AppPaths.Backups, day);

                // 清理过期快照
                CleanupOldSnapshots();

                if (Directory.Exists(dayDir) && Directory.EnumerateFiles(dayDir).Any())
                    return false; // 今天已备份

                Directory.CreateDirectory(dayDir);
                int copied = 0;
                foreach (var name in SnapshotFiles)
                {
                    var src = Path.Combine(AppPaths.AppData, name);
                    if (!File.Exists(src)) continue;
                    try
                    {
                        File.Copy(src, Path.Combine(dayDir, name), overwrite: true);
                        copied++;
                    }
                    catch { }
                }

                DiagnosticLogger.RecordStep("Backup", $"创建 {day} 快照，备份 {copied} 个文件");
                return copied > 0;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Backup", $"快照失败: {ex.Message}");
                return false;
            }
        }

        private static void CleanupOldSnapshots()
        {
            try
            {
                if (!Directory.Exists(AppPaths.Backups)) return;
                var cutoff = DateTime.Today.AddDays(-RetentionDays);
                foreach (var dir in Directory.EnumerateDirectories(AppPaths.Backups))
                {
                    var name = Path.GetFileName(dir);
                    if (!DateTime.TryParse(name, out var day)) continue;
                    if (day.Date < cutoff)
                    {
                        try { Directory.Delete(dir, true); } catch { }
                    }
                }
            }
            catch { }
        }
    }
}
