using System;

namespace PinToDesk.Common
{
    /// <summary>
    /// PinToDesk 统一配置模型类
    /// </summary>
    public class AppSettings
    {
        // ── TodoList 待办设置 ──────────────────────────
        public bool TodoIsPinned { get; set; } = false;
        public bool TodoIsPassThrough { get; set; } = false;

        /// <summary>待办事项展开显示（true: 完全展开自动换行; false: 默认3行折叠）</summary>
        public bool TodoExpandedDisplay { get; set; } = false;

        /// <summary>双击托盘图标唤出/隐藏 TodoList</summary>
        public bool TrayDoubleClickTodoEnabled { get; set; } = true;

        /// <summary>待办历史记录保留天数，默认 60 天，超过自动清理</summary>
        public int RecycleBinRetentionDays { get; set; } = 60;

        /// <summary>记录的 Todo 窗口 X 坐标（WPF 逻辑像素，null 表示未记录或使用默认值）</summary>
        public double? TodoWindowLeft { get; set; } = null;

        /// <summary>记录的 Todo 窗口 Y 坐标（WPF 逻辑像素，null 表示未记录或使用默认值）</summary>
        public double? TodoWindowTop { get; set; } = null;

        /// <summary>记录的 Todo 窗口宽度（WPF 逻辑像素，null 表示未记录或使用默认值）</summary>
        public double? TodoWindowWidth { get; set; } = null;

        /// <summary>记录的 Todo 窗口高度（WPF 逻辑像素，null 表示未记录或使用默认值）</summary>
        public double? TodoWindowHeight { get; set; } = null;

        // ── 常规与外观设置 ──────────────────────────────
        /// <summary>颜色主题模式：Pink(少女粉，默认), System(跟随系统), Light(浅色), Dark(深色)</summary>
        public string ThemeMode { get; set; } = "Pink";

        /// <summary>窗口不透明度（40 ~ 100）</summary>
        public int WindowOpacity { get; set; } = 100;

        // ── 自定义快捷键设置 ────────────────────────────
        /// <summary>唤出 / 隐藏待办清单窗口（默认 Ctrl+D）</summary>
        public string HotkeyTodoTopToggle { get; set; } = "Ctrl+D";

        // ── Agent 任务通知设置 ──────────────────────────
        /// <summary>Agent 有新任务通知时自动唤出主窗口与侧边通知栏（默认开启）</summary>
        public bool AgentNoticeAutoPopup { get; set; } = true;

        // ── 1. Agent 通知中枢：Webhook 接收端 ────────────
        /// <summary>启用本地 Webhook 接收端（供 Claude Code / Cursor / 构建脚本 POST 结构化通知）</summary>
        public bool WebhookEnabled { get; set; } = true;
        /// <summary>本地 Webhook 监听端口（仅绑定 127.0.0.1）</summary>
        public int WebhookPort { get; set; } = 17532;
        /// <summary>收到 Webhook 后是否自动弹出通知栏</summary>
        public bool WebhookAutoPopup { get; set; } = true;

        // ── 2. 待办↔日历打通 ─────────────────────────────
        /// <summary>显示主面板"今日日程预警条"（下一事件倒计时）</summary>
        public bool AgendaBarEnabled { get; set; } = true;
        /// <summary>日程预警条提前多少分钟开始提示</summary>
        public int AgendaBarLeadMinutes { get; set; } = 60;

        // ── 3. 计时器与心流 ──────────────────────────────
        /// <summary>互斥计时锁：开始一个待办计时时自动暂停其他正在计时的条目</summary>
        public bool FocusLockEnabled { get; set; } = true;
        /// <summary>主面板隐藏时显示悬浮迷你胶囊（当前计时任务剩余时间 + 暂停）</summary>
        public bool MiniCapsuleEnabled { get; set; } = true;

        // ── 4. 快捷捕获与交互 ────────────────────────────
        /// <summary>启用全局极速录入浮窗热键（默认 Alt+Space）</summary>
        public bool QuickCaptureEnabled { get; set; } = true;
        /// <summary>极速录入热键</summary>
        public string HotkeyQuickCapture { get; set; } = "Alt+Space";

        // ── 5. 数据安全与同步 ────────────────────────────
        /// <summary>按天自动快照 Data/*.jsonl，保留最近 7 天</summary>
        public bool SnapshotBackupEnabled { get; set; } = true;
        /// <summary>监听 Data 目录 jsonl 变化，外部同步工具更新后自动无感刷新</summary>
        public bool HotReloadEnabled { get; set; } = true;
        /// <summary>计时器 UI 每秒跳动时持久化节流间隔（秒）；0 表示仅关键操作/退出落盘</summary>
        public int PersistThrottleSeconds { get; set; } = 15;

        // ── 6. 微信提醒推送（Server酱 Turbo） ──────
        /// <summary>提醒时除本机托盘气泡外，另发一条到微信（默认关闭）</summary>
        public bool WechatPushEnabled { get; set; } = false;
        /// <summary>已弃用：固定使用 Server酱，仅为兼容旧配置文件保留</summary>
        public string WechatPushProvider { get; set; } = "ServerChan";
        /// <summary>Server酱 SendKey（仅存本机 Data/settings.jsonl）</summary>
        public string WechatPushKey { get; set; } = "";
    }
}
