using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using PinToDesk.Common;
using PinToDesk.Models;

namespace PinToDesk.Services
{
    /// <summary>
    /// Agent 任务完成通知服务：从 Windows 通知中心数据库读取各 Agent 应用（WorkBuddy/Codex 等）
    /// 的 toast 通知，按完成时间升序返回；双击"处理"后仅在本地记录已处理，不改动系统通知中心。
    /// </summary>
    public class AgentNoticeService
    {
        // Windows 通知中心数据库三件套
        private static readonly string WpnDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Windows", "Notifications");
        private static readonly string WpnDb = Path.Combine(WpnDir, "wpndatabase.db");

        // 本地"已处理"标记文件（绿色便携，放程序 Data 目录）
        private static readonly string HandledPath = Path.Combine(AppPaths.AppData, "agent_notices_handled.txt");

        private readonly HashSet<long> _handled = new();
        private readonly object _lock = new();
        private int _lastLoggedCount = -1;

        public AgentNoticeService()
        {
            LoadHandled();
            // 构造即读一次，便于诊断日志确认服务链路可用（与窗口显示时序解耦）
            var probe = ReadNotices();
            DiagnosticLogger.RecordStep("AgentNotice", $"服务初始化完成，探测到 {probe.Count} 条未处理通知");
        }

        private void LoadHandled()
        {
            try
            {
                if (!File.Exists(HandledPath)) return;
                foreach (var line in File.ReadAllLines(HandledPath))
                {
                    if (long.TryParse(line.Trim(), out var id)) _handled.Add(id);
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("AgentNotice", $"加载已处理标记失败: {ex.Message}");
            }
        }

        /// <summary>把某条通知标记为"已处理"（双击后调用），写入本地文件</summary>
        public void MarkHandled(long id)
        {
            lock (_lock)
            {
                if (!_handled.Add(id)) return;
                try
                {
                    AppPaths.EnsureDirectories();
                    File.AppendAllText(HandledPath, id.ToString(CultureInfo.InvariantCulture) + "\n", Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.RecordStep("AgentNotice", $"保存已处理标记失败: {ex.Message}");
                }
            }
        }

        /// <summary>读取未处理的 Agent 通知，按完成时间升序（最早在前）</summary>
        public List<AgentNotice> ReadNotices()
        {
            var result = new List<AgentNotice>();
            string? tmpDir = null;
            try
            {
                if (!File.Exists(WpnDb)) return result;

                // 复制数据库三件套到临时目录（原库被 WpnUserService 独占，直接读会锁）
                tmpDir = Path.Combine(Path.GetTempPath(), "ptd_wpn_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tmpDir);
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    var src = WpnDb + suffix;
                    if (File.Exists(src))
                    {
                        File.Copy(src, Path.Combine(tmpDir, "wpndatabase.db" + suffix), true);
                    }
                }

                var copyDb = Path.Combine(tmpDir, "wpndatabase.db");
                var handlers = LoadHandlers(copyDb);

                using var conn = new SqliteConnection($"Data Source={copyDb};Mode=ReadOnly;");
                conn.Open();

                using var cmd = conn.CreateCommand();
                cmd.CommandText =
                    "SELECT \"Id\", \"HandlerId\", \"ArrivalTime\", \"Payload\", \"Tag\" " +
                    "FROM \"Notification\" WHERE \"Type\" = 'toast' ORDER BY \"ArrivalTime\" ASC";

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    try
                    {
                        long id = reader.GetInt64(0);
                        lock (_lock)
                        {
                            if (_handled.Contains(id)) continue;
                        }

                        long handlerId = reader.IsDBNull(1) ? 0 : reader.GetInt64(1);
                        long arrival = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);
                        // Payload 实际以 BLOB(bytes) 存储（UTF-8 XML），按字节读取再解码，
                        // 直接 GetString 在 Microsoft.Data.Sqlite 下可能得到乱码导致解析失败。
                        string payload;
                        if (reader.IsDBNull(3)) payload = "";
                        else
                        {
                            long len = reader.GetBytes(3, 0, null, 0, 0);
                            var buf = new byte[len];
                            reader.GetBytes(3, 0, buf, 0, buf.Length);
                            payload = Encoding.UTF8.GetString(buf);
                        }
                        var tag = reader.IsDBNull(4) ? "" : reader.GetString(4);

                        handlers.TryGetValue(handlerId, out var appId);
                        appId ??= "";

                        var texts = ParseToastTexts(payload);
                        if (texts.Count == 0) continue;

                        // 只保留 Agent 应用的通知（或带"任务"状态短语的系统友好提示）
                        bool isAgent = IsAgentApp(appId);
                        string first = texts[0];
                        bool hasTaskStatus = texts.Any(t => t.Contains("任务已完成") || t.Contains("任务中断")
                                                            || t.Contains("任务等待确认") || t.Contains("任务等待"));
                        if (!isAgent && !hasTaskStatus) continue;

                        var notice = new AgentNotice
                        {
                            Id = id,
                            AppId = appId,
                            AppName = FriendlyAppName(appId),
                            ArrivedAt = FromFileTime(arrival),
                            StatusText = first,
                            Title = texts.Count > 1 ? texts[1] : first,
                            Detail = texts.Count > 2 ? texts[2] : (texts.Count > 1 ? texts[1] : ""),
                        };

                        // 若第一条是纯状态词（如"任务已完成"），标题取第二条、状态仍用第一条；
                        // 若第一条本身是任务标题（Codex 风格），状态置空由 UI 用 💗 兜底
                        if (texts.Count >= 2 && IsStatusPhrase(first))
                        {
                            notice.StatusText = first;
                            notice.Title = texts[1];
                            notice.Detail = texts.Count > 2 ? texts[2] : "";
                        }
                        else
                        {
                            notice.StatusText = hasTaskStatus ? texts.First(t => IsStatusPhrase(t)) : "任务通知";
                            notice.Title = first;
                            notice.Detail = texts.Count > 1 ? texts[1] : "";
                        }

                        result.Add(notice);
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.RecordStep("AgentNotice", $"解析单条通知失败: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("AgentNotice", $"读取通知中心失败: {ex.Message}");
            }
            finally
            {
                if (tmpDir != null)
                {
                    try { Directory.Delete(tmpDir, true); } catch { }
                }
            }

            // 时间升序（最早完成的排最前），再按 Id 兜底稳定排序
            var ordered = result.OrderBy(n => n.ArrivedAt).ThenBy(n => n.Id).ToList();
            if (ordered.Count != _lastLoggedCount)
            {
                _lastLoggedCount = ordered.Count;
                DiagnosticLogger.RecordStep("AgentNotice", $"读取完成: 共 {ordered.Count} 条未处理通知");
            }
            return ordered;
        }

        private static Dictionary<long, string> LoadHandlers(string dbPath)
        {
            var dict = new Dictionary<long, string>();
            try
            {
                using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;");
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT \"RecordId\", \"PrimaryId\" FROM \"NotificationHandler\"";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    long id = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                    string pid;
                    if (reader.IsDBNull(1)) pid = "";
                    else
                    {
                        long len = reader.GetBytes(1, 0, null, 0, 0);
                        var buf = new byte[len];
                        reader.GetBytes(1, 0, buf, 0, buf.Length);
                        pid = Encoding.UTF8.GetString(buf);
                    }
                    dict[id] = pid;
                }
            }
            catch { }
            return dict;
        }

        private static List<string> ParseToastTexts(string payload)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(payload)) return list;

            try
            {
                var doc = XDocument.Parse(payload);
                foreach (var el in doc.Descendants())
                {
                    if (el.Name.LocalName == "text")
                    {
                        var v = System.Net.WebUtility.HtmlDecode(el.Value).Trim();
                        if (!string.IsNullOrWhiteSpace(v)) list.Add(v);
                    }
                }
            }
            catch
            {
                // 兜底：正则提取 <text>...</text>
                foreach (Match m in Regex.Matches(payload, @"<text[^>]*>(.*?)</text>", RegexOptions.Singleline))
                {
                    var v = System.Net.WebUtility.HtmlDecode(
                        Regex.Replace(m.Groups[1].Value, "<[^>]+>", "")).Trim();
                    if (!string.IsNullOrWhiteSpace(v)) list.Add(v);
                }
            }

            return list;
        }

        private static bool IsStatusPhrase(string text)
        {
            return text.Contains("任务已完成") || text.Contains("任务中断") || text.Contains("任务等待确认")
                   || text.Contains("任务等待") || text == "已完成" || text.Contains("请重试") || text.Contains("请处理");
        }

        private static bool IsAgentApp(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId)) return false;
            var s = appId.ToLowerInvariant();
            foreach (var name in new[]
            {
                "workbuddy", "codex", "claude", "cursor", "gemini", "copilot",
                "cline", "roocode", "windsurf", "trae", "devin", "aider", "kimi", "qwen"
            })
            {
                if (s.Contains(name)) return true;
            }
            return false;
        }

        private static string FriendlyAppName(string appId)
        {
            if (string.IsNullOrWhiteSpace(appId)) return "Agent";
            var s = appId.ToLowerInvariant();
            if (s.Contains("workbuddy")) return "WorkBuddy";
            if (s.Contains("codex")) return "Codex";
            if (s.Contains("claude")) return "Claude";
            if (s.Contains("cursor")) return "Cursor";
            if (s.Contains("gemini")) return "Gemini";
            if (s.Contains("copilot")) return "Copilot";
            if (s.Contains("trae")) return "Trae";
            // 取 "!" 前的包名首段
            var head = appId.Split('!')[0];
            var seg = head.Split(new[] { '_', '.' }, StringSplitOptions.RemoveEmptyEntries);
            return seg.Length > 0 ? seg[0] : head;
        }

        private static DateTime FromFileTime(long fileTime)
        {
            if (fileTime <= 0) return DateTime.MinValue;
            try
            {
                return DateTime.FromFileTime(fileTime).ToLocalTime();
            }
            catch
            {
                return DateTime.MinValue;
            }
        }
    }
}
