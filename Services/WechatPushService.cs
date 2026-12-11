using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using PinToDesk.Common;

namespace PinToDesk.Services
{
    /// <summary>
    /// 微信提醒推送服务：走 Server酱官方 HTTP 接口。
    /// SendKey 只存本机 settings.jsonl，不写入日志、不打印到控制台；
    /// 全部异常在内部吞掉并转成结果元组，绝不因推送失败影响主程序提醒。
    /// </summary>
    public static class WechatPushService
    {
        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        /// <summary>发送一条微信推送；返回 (是否成功, 结果说明)。</summary>
        public static async Task<(bool Ok, string Message)> SendAsync(
            AppSettings settings, string title, string content)
        {
            if (settings == null || !settings.WechatPushEnabled ||
                string.IsNullOrWhiteSpace(settings.WechatPushKey))
            {
                return (false, "未启用或未配置 SendKey");
            }

            string key = settings.WechatPushKey.Trim();
            try
            {
                return await SendServerChanAsync(key, title, content).ConfigureAwait(false);
            }
            catch (TaskCanceledException)
            {
                return (false, "推送请求超时");
            }
            catch (Exception ex)
            {
                // 异常信息中不含密钥，可安全返回给用户
                return (false, "推送失败：" + ex.Message);
            }
        }

        // ── Server酱 ─────────────────────────────────────────────
        private static async Task<(bool Ok, string Message)> SendServerChanAsync(
            string key, string title, string content)
        {
            string url;
            if (key.StartsWith("sctp", StringComparison.OrdinalIgnoreCase))
            {
                // 兼容 Server酱³ SendKey：https://{uid}.push.ft07.com/send/{key}.send
                int t = key.IndexOf('t', 4);
                string uid = t > 4 ? key.Substring(4, t - 4) : "";
                url = string.IsNullOrEmpty(uid)
                    ? "https://sctapi.ftqq.com/" + key + ".send"
                    : "https://" + uid + ".push.ft07.com/send/" + key + ".send";
            }
            else
            {
                // 常用：Server酱 Turbo，SCT 开头 SendKey，推送到微信服务号
                url = "https://sctapi.ftqq.com/" + key + ".send";
            }

            string body = JsonSerializer.Serialize(new
            {
                title = SanitizeTitle(title),
                desp = content
            });

            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            using var response = await Client.SendAsync(request).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

            using var doc = JsonDocument.Parse(text);
            int code = doc.RootElement.TryGetProperty("code", out var c) && c.TryGetInt32(out int cv)
                ? cv : -1;
            string msg = doc.RootElement.TryGetProperty("message", out var m)
                ? m.GetString() ?? "" : "";
            return code == 0
                ? (true, "已推送到微信")
                : (false, "Server酱返回：" + (string.IsNullOrEmpty(msg) ? "code=" + code : msg));
        }

        /// <summary>Server酱要求标题不能含换行</summary>
        private static string SanitizeTitle(string s)
        {
            if (string.IsNullOrEmpty(s)) return "PinToDesk 提醒";
            return s.Replace('\r', ' ').Replace('\n', ' ');
        }
    }
}
