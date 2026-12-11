using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using PinToDesk.Models;

namespace PinToDesk.Services
{
    /// <summary>
    /// 极速录入自然语言解析器：把一行文本拆解为标题 / 截止时间 / 优先级 / 倒计时。
    ///
    /// 支持语法（可任意组合、顺序不限）：
    ///   日期：今天 / 明天 / 后天 / 大后天 / x月x日 / x/x / 周一~周日 / YYYY-MM-DD
    ///   时间：15:00 / 下午3点 / 晚上8点半 / 9am / 3pm
    ///   优先级：!重要 / !高 / !低 / !!!（多个感叹号=高）
    ///   倒计时：#45m / #1h30m / #25 / #2h
    ///   重复：每天 / 每周 / 每月
    ///
    /// 例："明天 15:00 提交实验报告 !重要 #45m" → 标题"提交实验报告"，明天15:00截止，high，45分钟倒计时
    /// </summary>
    public class QuickCaptureParseResult
    {
        public string Title { get; set; } = string.Empty;
        public DateTime? DueDate { get; set; }
        public string Priority { get; set; } = "medium";
        public bool ReminderEnabled { get; set; }
        public string RepeatRule { get; set; } = "none";
        public string TimerMode { get; set; } = "none";
        public long TimerTargetSec { get; set; }
        public List<SubTask> SubTasks { get; set; } = new();

        /// <summary>是否应作为"事件"创建（而非待办）。带日程类关键词且有日期/时间时置 true。</summary>
        public bool IsEvent { get; set; }
        /// <summary>解析出的事件发生日期（IsEvent 时有效）</summary>
        public DateTime? EventDate { get; set; }
        /// <summary>解析出的事件开始时间（IsEvent 时有效）</summary>
        public TimeSpan EventStartTime { get; set; } = new(9, 0, 0);
        /// <summary>解析出的事件结束时间（IsEvent 时有效）</summary>
        public TimeSpan EventEndTime { get; set; } = new(10, 0, 0);
    }

    public static class QuickCaptureParser
    {
        public static QuickCaptureParseResult Parse(string input)
        {
            var result = new QuickCaptureParseResult();
            if (string.IsNullOrWhiteSpace(input)) return result;

            string text = input.Trim();
            var consumed = new List<(int Start, int Length)>();

            // ── 子任务 [子1,子2,子3] ──
            var subMatch = Regex.Match(text, @"\[([^\]]+)\]");
            if (subMatch.Success)
            {
                foreach (var part in subMatch.Groups[1].Value.Split(new[] { ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var st = part.Trim();
                    if (!string.IsNullOrWhiteSpace(st))
                        result.SubTasks.Add(new SubTask { Title = st });
                }
                consumed.Add((subMatch.Index, subMatch.Length));
            }

            // ── 倒计时 #45m / #1h30m / #25（纯数字默认分钟）──
            var timerMatch = Regex.Match(text, @"#\s*(\d+(?:\.\d+)?)\s*(h|hour|小时|m|min|分钟|s|秒)?", RegexOptions.IgnoreCase);
            if (timerMatch.Success)
            {
                double value = double.Parse(timerMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                string unit = timerMatch.Groups[2].Value.ToLowerInvariant();
                long sec = unit switch
                {
                    "h" or "hour" or "小时" => (long)(value * 3600),
                    "s" or "秒" => (long)value,
                    _ => (long)(value * 60) // m/min/分钟 或无单位默认分钟
                };
                if (sec > 0)
                {
                    result.TimerMode = "countdown";
                    result.TimerTargetSec = sec;
                    consumed.Add((timerMatch.Index, timerMatch.Length));
                }
            }

            // ── 优先级 !重要 / !高 / !低 / !!! ──
            var prioMatch = Regex.Match(text, @"!\s*(重要|高|低|中|low|high|medium)?", RegexOptions.IgnoreCase);
            if (prioMatch.Success)
            {
                string p = prioMatch.Groups[1].Value.ToLowerInvariant();
                if (p == "低" || p == "low") result.Priority = "low";
                else result.Priority = "high"; // !重要/!高/!!!/! 都视为高
                consumed.Add((prioMatch.Index, prioMatch.Length));
            }
            else if (text.Contains("重要"))
            {
                result.Priority = "high";
                consumed.Add((text.IndexOf("重要"), 2));
            }

            // ── 重复 ──
            foreach (var (word, rule) in new[] { ("每天", "daily"), ("每周", "weekly"), ("每月", "monthly") })
            {
                int idx = text.IndexOf(word, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    result.RepeatRule = rule;
                    consumed.Add((idx, word.Length));
                    break;
                }
            }

            // ── 日期 ──
            DateTime? date = null;
            int dateLen = 0, dateIdx = -1;
            var today = DateTime.Today;

            // 相对日
            var relMatch = Regex.Match(text, @"(今天|今日|明天|明日|后天|大后天)");
            if (relMatch.Success)
            {
                int offset = relMatch.Groups[1].Value switch
                {
                    "今天" or "今日" => 0,
                    "明天" or "明日" => 1,
                    "后天" => 2,
                    "大后天" => 3,
                    _ => 0
                };
                date = today.AddDays(offset);
                dateLen = relMatch.Length;
                dateIdx = relMatch.Index;
            }

            // 周几
            if (date == null)
            {
                var weekMatch = Regex.Match(text, @"(下)?周([一二三四五六日天1-7])");
                if (weekMatch.Success)
                {
                    int target = WeekdayToInt(weekMatch.Groups[2].Value);
                    int delta = (target - (int)today.DayOfWeek + 7) % 7;
                    if (delta == 0) delta = 7; // "周一"默认指下一个周一
                    if (weekMatch.Groups[1].Success) delta += 7;
                    date = today.AddDays(delta);
                    dateLen = weekMatch.Length;
                    dateIdx = weekMatch.Index;
                }
            }

            // 绝对日期：YYYY-MM-DD / x月x日 / x/x
            if (date == null)
            {
                var absMatch = Regex.Match(text, @"(\d{4})[-/](\d{1,2})[-/](\d{1,2})");
                if (absMatch.Success && DateTime.TryParse($"{absMatch.Groups[1]}-{absMatch.Groups[2]}-{absMatch.Groups[3]}", out var d1))
                {
                    date = d1.Date; dateLen = absMatch.Length; dateIdx = absMatch.Index;
                }
                else
                {
                    var cnMatch = Regex.Match(text, @"(\d{1,2})月(\d{1,2})[日号]?");
                    if (cnMatch.Success && DateTime.TryParse($"{today.Year}-{cnMatch.Groups[1]}-{cnMatch.Groups[2]}", out var d2))
                    {
                        date = d2.Date; dateLen = cnMatch.Length; dateIdx = cnMatch.Index;
                    }
                }
            }

            // ── 时间 ──
            TimeSpan? time = null;
            int timeLen = 0, timeIdx = -1;

            var colonMatch = Regex.Match(text, @"(\d{1,2}):(\d{2})");
            if (colonMatch.Success
                && !colonMatch.Value.Contains("/") // 排除日期里的分隔符误匹配
                && (dateIdx < 0 || colonMatch.Index != dateIdx))
            {
                if (int.TryParse(colonMatch.Groups[1].Value, out int hh) && int.TryParse(colonMatch.Groups[2].Value, out int mm)
                    && hh < 24 && mm < 60)
                {
                    time = new TimeSpan(hh, mm, 0);
                    timeLen = colonMatch.Length; timeIdx = colonMatch.Index;
                }
            }

            if (time == null)
            {
                var cnTimeMatch = Regex.Match(text, @"(上午|中午|下午|晚上|早上)?\s*(\d{1,2})\s*[点时](\d{1,2})?\s*分?半?");
                if (cnTimeMatch.Success)
                {
                    string period = cnTimeMatch.Groups[1].Value;
                    if (int.TryParse(cnTimeMatch.Groups[2].Value, out int hh))
                    {
                        int mm = cnTimeMatch.Groups[3].Success && int.TryParse(cnTimeMatch.Groups[3].Value, out var m) ? m : 0;
                        if (cnTimeMatch.Value.EndsWith("半")) mm = 30;
                        bool isPm = period == "下午" || period == "晚上";
                        bool isAm = period == "上午" || period == "早上";
                        if (isPm && hh < 12) hh += 12;
                        if (period == "中午" && hh < 11) hh += 12;
                        if (hh < 24 && mm < 60)
                        {
                            time = new TimeSpan(hh, mm, 0);
                            timeLen = cnTimeMatch.Length; timeIdx = cnTimeMatch.Index;
                        }
                    }
                }
            }

            if (time == null)
            {
                var ampmMatch = Regex.Match(text, @"(\d{1,2})\s*(am|pm)", RegexOptions.IgnoreCase);
                if (ampmMatch.Success && int.TryParse(ampmMatch.Groups[1].Value, out int hh))
                {
                    bool pm = ampmMatch.Groups[2].Value.ToLowerInvariant() == "pm";
                    if (pm && hh < 12) hh += 12;
                    time = new TimeSpan(hh % 24, 0, 0);
                    timeLen = ampmMatch.Length; timeIdx = ampmMatch.Index;
                }
            }

            if (date.HasValue)
            {
                result.DueDate = date.Value.Add(time ?? new TimeSpan(23, 59, 0));
                result.ReminderEnabled = true;
                consumed.Add((dateIdx, dateLen));
            }
            else if (time.HasValue)
            {
                // 只有时间没日期：默认今天，若已过则明天
                var candidate = today.Add(time.Value);
                if (candidate <= DateTime.Now) candidate = candidate.AddDays(1);
                result.DueDate = candidate;
                result.ReminderEnabled = true;
                consumed.Add((timeIdx, timeLen));
            }
            else
            {
                // 无日期无时间，只提供时间时也要消费（上面已消费）；这里仅消费未被消费的时间
                if (timeIdx >= 0) consumed.Add((timeIdx, timeLen));
            }

            // ── 生成标题：移除所有已消费片段并清理 ──
            consumed.Sort((a, b) => a.Start.CompareTo(b.Start));
            var sb = new System.Text.StringBuilder();
            int cursor = 0;
            foreach (var (start, length) in consumed)
            {
                if (start < cursor) continue;
                sb.Append(text.Substring(cursor, start - cursor));
                cursor = start + length;
            }
            sb.Append(text.Substring(cursor));

            string title = Regex.Replace(sb.ToString(), @"\s+", " ").Trim(' ', '-', ',', '，', '。', '.');
            result.Title = string.IsNullOrWhiteSpace(title) ? input.Trim() : title;

            // ── 事件判定 ──
            // 规则：文本里带"日程类关键词"（比赛/会议/生日/节日/演出/航班/考试…）且解析出了
            // 具体日期或时间，则视为"在某一时刻发生的事件"，而不是"要做完的待办"。
            // 这样 "大后天中午有羽毛球赛" 会进事件日历，而非待办列表。
            string[] eventWords =
            {
                "赛", "比赛", "球赛", "会", "会议", "开会", "聚餐", "聚会", "约", "约会", "生日", "寿宴",
                "节", "节日", "演出", "电影", "航班", "高铁", "火车", "车次", "考试", "面试", "体检",
                "课", "上课", "讲座", "汇报", "答辩", "婚礼", "典礼", "活动", "旅游", "出发", "见面",
                "纪念日", "deadline", "截止", "预约"
            };
            bool hasEventWord = eventWords.Any(w => input.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            if (hasEventWord && (date.HasValue || time.HasValue))
            {
                result.IsEvent = true;
                var evDate = date ?? (time.HasValue ? DateTime.Today : DateTime.Today);
                result.EventDate = evDate.Date;
                var st = time ?? new TimeSpan(9, 0, 0);
                result.EventStartTime = st;
                result.EventEndTime = st.Add(TimeSpan.FromHours(1));
                result.ReminderEnabled = true;
            }

            return result;
        }

        private static int WeekdayToInt(string s) => s switch
        {
            "一" or "1" => 1,
            "二" or "2" => 2,
            "三" or "3" => 3,
            "四" or "4" => 4,
            "五" or "5" => 5,
            "六" or "6" => 6,
            "日" or "天" or "7" => 0,
            _ => 1
        };
    }
}
