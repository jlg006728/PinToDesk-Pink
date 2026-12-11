using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using PinToDesk.Common;
using PinToDesk.Models;

namespace PinToDesk.Services
{
    /// <summary>
    /// 本地 Webhook 接收端：仅绑定 127.0.0.1，接收 Agent（Claude Code Stop/Notification Hooks、
    /// Cursor、本地构建脚本）POST 的结构化 JSON 通知，落盘到 agent_webhook.jsonl 供通知面板读取。
    ///
    /// 请求体示例：
    /// {
    ///   "app": "Claude Code", "status": "任务已完成", "title": "重构支付模块",
    ///   "detail": "全部测试通过", "projectPath": "D:\\work\\pay", "elapsed": "3m20s",
    ///   "kind": "success"   // success/pending/error，可省略由文本推断
    /// }
    ///
    /// 用法（Claude Code hooks，.stop / .notification）：
    /// curl -s -X POST http://127.0.0.1:17532/notify -H "Content-Type: application/json" -d "{%22status%22:%22任务已完成%22,%22title%22:%22...%22}"
    /// </summary>
    public class AgentWebhookService : IDisposable
    {
        private HttpListener? _listener;
        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private readonly int _port;
        private readonly bool _autoPopup;
        private readonly object _fileLock = new();
        private readonly JsonSerializerOptions _jsonOpts = new()
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
            PropertyNameCaseInsensitive = true
        };

        /// <summary>收到新 Webhook 通知时触发（UI 线程订阅，用于自动弹出）</summary>
        public event Action<AgentNotice>? NotificationReceived;

        public bool IsRunning => _listener?.IsListening ?? false;

        private sealed class WebhookPayload
        {
            public string? App { get; set; }
            public string? Status { get; set; }
            public string? Title { get; set; }
            public string? Detail { get; set; }
            public string? ProjectPath { get; set; }
            public string? Project { get; set; }
            public string? Elapsed { get; set; }
            public string? Kind { get; set; }
            public string? Message { get; set; }
        }

        public AgentWebhookService(int port, bool autoPopup)
        {
            _port = port > 0 && port < 65536 ? port : 17532;
            _autoPopup = autoPopup;
        }

        public void Start()
        {
            if (IsRunning) return;
            try
            {
                _listener = new HttpListener();
                // 仅本地回环，杜绝局域网暴露
                _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
                _listener.Prefixes.Add($"http://localhost:{_port}/");
                _listener.Start();
                _cts = new CancellationTokenSource();
                _loopTask = Task.Run(() => ListenLoopAsync(_cts.Token));
                DiagnosticLogger.RecordStep("Webhook", $"本地接收端已启动 http://127.0.0.1:{_port}/notify");
            }
            catch (Exception ex)
            {
                // 端口被占用等：静默降级，不影响主功能
                DiagnosticLogger.RecordStep("Webhook", $"启动失败（端口可能被占用）: {ex.Message}");
                _listener = null;
            }
        }

        private async Task ListenLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested && _listener != null)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.RecordStep("Webhook", $"监听异常: {ex.Message}");
                    await Task.Delay(500, token).ContinueWith(_ => { }, token);
                    break;
                }

                _ = Task.Run(() => HandleRequest(ctx));
            }
        }

        private void HandleRequest(HttpListenerContext ctx)
        {
            try
            {
                var req = ctx.Request;
                var resp = ctx.Response;

                // 仅接受 POST，且仅本机
                if (req.HttpMethod != "POST" || !IsLocal(req.RemoteEndPoint))
                {
                    resp.StatusCode = 405;
                    WriteResponse(resp, "{\"ok\":false,\"error\":\"POST only / local only\"}");
                    return;
                }

                string body;
                // 强制 UTF-8 读取：多数 hook（curl / Claude Code）POST JSON 不带 charset，
                // 依赖 req.ContentEncoding 会按 Latin1 解析导致中文乱码
                using (var reader = new StreamReader(req.InputStream, Encoding.UTF8))
                    body = reader.ReadToEnd();

                if (string.IsNullOrWhiteSpace(body))
                {
                    resp.StatusCode = 400;
                    WriteResponse(resp, "{\"ok\":false,\"error\":\"empty body\"}");
                    return;
                }

                WebhookPayload? payload;
                try { payload = JsonSerializer.Deserialize<WebhookPayload>(body, _jsonOpts); }
                catch (JsonException ex)
                {
                    resp.StatusCode = 400;
                    WriteResponse(resp, $"{{\"ok\":false,\"error\":\"bad json: {Escape(ex.Message)}\"}}");
                    return;
                }

                if (payload == null)
                {
                    resp.StatusCode = 400;
                    WriteResponse(resp, "{\"ok\":false,\"error\":\"null payload\"}");
                    return;
                }

                var notice = new AgentNotice
                {
                    Id = DateTime.UtcNow.Ticks, // Webhook 用时间戳作 Id，与系统通知 Id 区分
                    AppId = "webhook",
                    AppName = string.IsNullOrWhiteSpace(payload.App) ? "Webhook" : payload.App!.Trim(),
                    ArrivedAt = DateTime.Now,
                    StatusText = FirstNonEmpty(payload.Status, payload.Kind, "任务通知"),
                    Title = FirstNonEmpty(payload.Title, payload.Message, payload.Status, "Agent 通知"),
                    Detail = FirstNonEmpty(payload.Detail, payload.Message, string.Empty),
                    ProjectPath = FirstNonEmpty(payload.ProjectPath, payload.Project, string.Empty),
                    ElapsedText = payload.Elapsed ?? string.Empty,
                    Launch = string.Empty,
                    Source = "webhook"
                };

                // 显式 kind 优先级最高，写进 StatusText 让 StatusKind 能识别
                if (!string.IsNullOrWhiteSpace(payload.Kind))
                {
                    string k = payload.Kind!.Trim().ToLowerInvariant();
                    if (k == "error" && !notice.StatusText.Contains("报错")) notice.StatusText = "任务执行报错 " + notice.StatusText;
                    else if (k == "pending" && !notice.StatusText.Contains("等待")) notice.StatusText = "等待人工确认 " + notice.StatusText;
                    // success 时 StatusText 通常已是"任务已完成"，无需再加前缀
                }

                AppendToFile(notice);
                resp.StatusCode = 200;
                WriteResponse(resp, "{\"ok\":true}");

                DiagnosticLogger.RecordStep("Webhook", $"收到通知 App={notice.AppName} Title={notice.Title} Kind={notice.StatusKind}");

                if (_autoPopup)
                {
                    try { NotificationReceived?.Invoke(notice); } catch { }
                }
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("Webhook", $"处理请求失败: {ex.Message}");
                try { ctx.Response.StatusCode = 500; WriteResponse(ctx.Response, "{\"ok\":false}"); } catch { }
            }
            finally
            {
                try { ctx.Response.Close(); } catch { }
            }
        }

        private static bool IsLocal(IPEndPoint? ep)
        {
            if (ep == null) return true;
            var ip = ep.Address;
            return IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any);
        }

        private static string FirstNonEmpty(params string?[] values)
        {
            foreach (var v in values)
                if (!string.IsNullOrWhiteSpace(v)) return v!.Trim();
            return string.Empty;
        }

        private void AppendToFile(AgentNotice notice)
        {
            lock (_fileLock)
            {
                try
                {
                    AppPaths.EnsureDirectories();
                    var dto = new WebhookNoticeRecord
                    {
                        Id = notice.Id,
                        AppName = notice.AppName,
                        StatusText = notice.StatusText,
                        Title = notice.Title,
                        Detail = notice.Detail,
                        ProjectPath = notice.ProjectPath,
                        ElapsedText = notice.ElapsedText,
                        ArrivedAt = notice.ArrivedAt
                    };
                    var line = JsonSerializer.Serialize(dto, _jsonOpts);
                    File.AppendAllText(AppPaths.AgentWebhook, line + Environment.NewLine, Encoding.UTF8);

                    // 只保留最近 500 条，防止无限增长
                    var lines = File.ReadAllLines(AppPaths.AgentWebhook);
                    if (lines.Length > 500)
                    {
                        File.WriteAllLines(AppPaths.AgentWebhook, lines.Skip(lines.Length - 500), Encoding.UTF8);
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.RecordStep("Webhook", $"落盘失败: {ex.Message}");
                }
            }
        }

        /// <summary>读取尚未被标记处理的 Webhook 通知（由通知窗口合并显示）</summary>
        public List<AgentNotice> ReadPending(HashSet<long> handledIds)
        {
            var result = new List<AgentNotice>();
            lock (_fileLock)
            {
                try
                {
                    if (!File.Exists(AppPaths.AgentWebhook)) return result;
                    foreach (var line in File.ReadAllLines(AppPaths.AgentWebhook))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            var r = JsonSerializer.Deserialize<WebhookNoticeRecord>(line, _jsonOpts);
                            if (r == null || handledIds.Contains(r.Id)) continue;
                            result.Add(new AgentNotice
                            {
                                Id = r.Id,
                                AppId = "webhook",
                                AppName = r.AppName,
                                StatusText = r.StatusText,
                                Title = r.Title,
                                Detail = r.Detail,
                                ProjectPath = r.ProjectPath,
                                ElapsedText = r.ElapsedText,
                                ArrivedAt = r.ArrivedAt,
                                Source = "webhook"
                            });
                        }
                        catch { }
                    }
                }
                catch (Exception ex)
                {
                    DiagnosticLogger.RecordStep("Webhook", $"读取失败: {ex.Message}");
                }
            }
            return result.OrderBy(n => n.ArrivedAt).ToList();
        }

        private sealed class WebhookNoticeRecord
        {
            public long Id { get; set; }
            public string AppName { get; set; } = "Webhook";
            public string StatusText { get; set; } = "任务通知";
            public string Title { get; set; } = "Agent 通知";
            public string Detail { get; set; } = string.Empty;
            public string ProjectPath { get; set; } = string.Empty;
            public string ElapsedText { get; set; } = string.Empty;
            public DateTime ArrivedAt { get; set; }
        }

        private static void WriteResponse(HttpListenerResponse resp, string json)
        {
            try
            {
                var buf = Encoding.UTF8.GetBytes(json);
                resp.ContentType = "application/json; charset=utf-8";
                resp.ContentLength64 = buf.Length;
                resp.OutputStream.Write(buf, 0, buf.Length);
            }
            catch { }
        }

        private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

        public void Dispose()
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            try { _listener?.Close(); } catch { }
            try { _loopTask?.Wait(TimeSpan.FromSeconds(1)); } catch { }
            _cts?.Dispose();
            _listener = null;
        }
    }
}
