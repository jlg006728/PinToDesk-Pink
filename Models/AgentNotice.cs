using System;

namespace PinToDesk.Models
{
    /// <summary>
    /// 来自 Windows 通知中心的 Agent 任务完成通知（侧边通知面板的一条记录）
    /// </summary>
    public class AgentNotice
    {
        /// <summary>Windows 通知数据库中的通知 Id（用于去重与"已处理"标记）</summary>
        public long Id { get; set; }

        /// <summary>来源应用原始标识，如 WorkBuddy.WorkBuddy / OpenAI.Codex_xxx!App</summary>
        public string AppId { get; set; } = string.Empty;

        /// <summary>友好应用名，如 WorkBuddy / Codex</summary>
        public string AppName { get; set; } = string.Empty;

        /// <summary>状态短语，如 "任务已完成" / "任务中断，请重试" / "任务等待确认，请处理"</summary>
        public string StatusText { get; set; } = string.Empty;

        /// <summary>任务标题</summary>
        public string Title { get; set; } = string.Empty;

        /// <summary>任务详情摘要（可能很长，UI 做截断 + ToolTip 全文）</summary>
        public string Detail { get; set; } = string.Empty;

        /// <summary>通知到达时间（本地时间）</summary>
        public DateTime ArrivedAt { get; set; }

        /// <summary>通知的激活参数/深链（来自 toast launch 属性），单击时用于打开对应应用与项目。
        /// 例：workbuddy://task-notification?sessionId=xxx 或 type=click&amp;tag=xxx</summary>
        public string Launch { get; set; } = string.Empty;

        /// <summary>状态对应的图标（少女风 emoji）</summary>
        public string StatusIcon
        {
            get
            {
                var s = StatusText ?? string.Empty;
                if (s.Contains("中断") || s.Contains("重试")) return "⚠️";
                if (s.Contains("等待确认") || s.Contains("请处理")) return "⏳";
                if (s.Contains("完成")) return "✅";
                return "💗";
            }
        }

        /// <summary>显示用的完成时间（时:分）</summary>
        public string TimeText => ArrivedAt.ToString("HH:mm");

        /// <summary>显示用的完整时间</summary>
        public string FullTimeText => ArrivedAt.ToString("yyyy-MM-dd HH:mm:ss");
    }
}
