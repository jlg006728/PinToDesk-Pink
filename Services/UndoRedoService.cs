using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using PinToDesk.Common;

namespace PinToDesk.Services
{
    /// <summary>
    /// 通用撤销/重做服务：以"数据快照"方式工作。
    /// 在执行"完成待办 / 变更事件 / 确认 Agent 通知"等动作前记录数据文件快照，
    /// Ctrl+Z 恢复上一快照，Ctrl+Y 重做。对三类操作统一生效，无需改动各自的数据模型。
    /// </summary>
    public sealed class UndoRedoService
    {
        private sealed class Snapshot
        {
            public string Description = string.Empty;
            public DateTime CreatedAt;
            public readonly Dictionary<string, byte[]> Files = new();
        }

        private readonly Stack<Snapshot> _undo = new();
        private readonly Stack<Snapshot> _redo = new();
        private const int MaxHistory = 50;

        /// <summary>数据被恢复后触发，供各窗口重新加载界面</summary>
        public event Action? Restored;

        private static string[] TrackedFiles => new[]
        {
            AppPaths.Todos,
            AppPaths.Events,
            AgentNoticeService.HandledFilePath
        };

        private static Snapshot CaptureCurrent(string description)
        {
            var snap = new Snapshot { Description = description, CreatedAt = DateTime.Now };
            foreach (var path in TrackedFiles)
            {
                try
                {
                    if (File.Exists(path)) snap.Files[path] = File.ReadAllBytes(path);
                }
                catch { }
            }
            return snap;
        }

        /// <summary>在动作执行"之前"调用，记录一份可回退的快照</summary>
        public void Record(string description)
        {
            _undo.Push(CaptureCurrent(description));
            if (_undo.Count > MaxHistory)
            {
                // 丢弃最旧的记录（栈无法从底删除，重建一次）
                var keep = new List<Snapshot>();
                int skip = _undo.Count - MaxHistory;
                foreach (var s in _undo) { if (skip-- > 0) continue; keep.Add(s); }
                _undo.Clear();
                for (int i = keep.Count - 1; i >= 0; i--) _undo.Push(keep[i]);
            }
            _redo.Clear();
        }

        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        /// <summary>Ctrl+Z：撤销最近一次动作</summary>
        public string? Undo()
        {
            if (_undo.Count == 0) return null;
            var current = CaptureCurrent(_undo.Peek().Description);
            var target = _undo.Pop();
            Restore(target);
            _redo.Push(current);
            Restored?.Invoke();
            return target.Description;
        }

        /// <summary>Ctrl+Y：重做已撤销的动作</summary>
        public string? Redo()
        {
            if (_redo.Count == 0) return null;
            var current = CaptureCurrent(_redo.Peek().Description);
            var target = _redo.Pop();
            Restore(target);
            _undo.Push(current);
            Restored?.Invoke();
            return target.Description;
        }

        private static void Restore(Snapshot snapshot)
        {
            foreach (var path in TrackedFiles)
            {
                try
                {
                    if (snapshot.Files.TryGetValue(path, out var bytes))
                        File.WriteAllText(path, Encoding.UTF8.GetString(bytes), Encoding.UTF8);
                    else if (File.Exists(path))
                        File.Delete(path);
                }
                catch { }
            }
        }
    }
}
