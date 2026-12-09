using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PinToDesk.Common;
using PinToDesk.Models;

namespace PinToDesk.Services
{
    /// <summary>
    /// 已完成任务归档服务：
    /// 完成当天待办保留在列表里（划线显示）；跨过次日凌晨 4:00 后，
    /// 已完成任务从待办列表移出，写入 todo_archive.jsonl，可按天回查。
    /// </summary>
    public class TodoArchiveService
    {
        private static readonly string ArchivePath = Path.Combine(AppPaths.AppData, "todo_archive.jsonl");
        private readonly object _lock = new();

        /// <summary>
        /// 从待办列表中挑出"完成日已过去"（完成时刻不属于以凌晨4点为界的今天）的项，
        /// 写入归档并从原列表移除。返回被归档的项数。
        /// </summary>
        public int ArchiveFinished(IList<TodoItem> items)
        {
            var today = DayBoundary.DayOf(DateTime.Now);
            var toArchive = items
                .Where(i => i.IsCompleted && i.CompletedAt.HasValue
                            && DayBoundary.DayOf(i.CompletedAt.Value) != today)
                .ToList();

            if (toArchive.Count == 0) return 0;

            lock (_lock)
            {
                try
                {
                    AppPaths.EnsureDirectories();
                    using var fs = new FileStream(ArchivePath, FileMode.Append, FileAccess.Write, FileShare.Read);
                    using var sw = new StreamWriter(fs, new System.Text.UTF8Encoding(false));
                    foreach (var item in toArchive)
                        sw.WriteLine(JsonSerializer.Serialize(item));
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.RecordStep("TodoArchive", $"写入归档失败: {ex.Message}");
                    return 0; // 写失败则不从列表移除，避免任务丢失
                }
            }

            foreach (var item in toArchive) items.Remove(item);
            DiagnosticLogger.RecordStep("TodoArchive", $"归档 {toArchive.Count} 条已完成任务");
            return toArchive.Count;
        }

        /// <summary>读取全部归档任务，按完成时刻倒序（最近在前）</summary>
        public List<TodoItem> GetArchived()
        {
            var list = new List<TodoItem>();
            lock (_lock)
            {
                try
                {
                    if (!File.Exists(ArchivePath)) return list;
                    foreach (var line in File.ReadAllLines(ArchivePath))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            var item = JsonSerializer.Deserialize<TodoItem>(line);
                            if (item != null) list.Add(item);
                        }
                        catch (Exception ex)
                        {
                            DiagnosticLogger.RecordStep("TodoArchive", $"解析归档失败: {ex.Message}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.RecordStep("TodoArchive", $"读取归档失败: {ex.Message}");
                }
            }
            return list.OrderByDescending(i => i.CompletedAt ?? DateTime.MinValue).ToList();
        }
    }
}
