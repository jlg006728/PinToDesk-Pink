using System;
using System.Collections.Generic;
using System.Linq;
using PinToDesk.Common;
using PinToDesk.Models;

namespace PinToDesk.Services
{
    /// <summary>
    /// 事件业务服务，基于 JsonLinesStorage 明文存储（events.jsonl）。
    /// </summary>
    public class EventService : IDisposable
    {
        private readonly JsonLinesStorage<EventItem> _storage;

        /// <summary>应用自身写盘前回调，用于抑制热重载误触发（由 App 注入）</summary>
        public static Action? SelfWriteSuppress;

        public EventService()
        {
            _storage = new JsonLinesStorage<EventItem>(AppPaths.Events);
        }

        /// <summary>加载全部事件，按发生日期 + 开始时间升序</summary>
        public List<EventItem> LoadEvents()
        {
            return _storage.Load()
                .OrderBy(e => e.EventDate)
                .ThenBy(e => e.StartTime)
                .ToList();
        }

        /// <summary>取指定日期的事件，按开始时间升序（不含重复展开）</summary>
        public List<EventItem> GetEventsOn(DateTime date)
        {
            return _storage.Load()
                .Where(e => e.EventDate.Date == date.Date)
                .OrderBy(e => e.StartTime)
                .ToList();
        }

        /// <summary>取从 start（含）起 count 天内发生的所有事件实例，含重复规则展开。
        /// 用于月历高亮与"今日日程预警条"，避免重复事件只在首次日期显示。</summary>
        public List<EventItem> GetExpanded(DateTime start, int days)
        {
            var result = new List<EventItem>();
            DateTime end = start.Date.AddDays(days - 1);
            foreach (var e in _storage.Load())
            {
                string rule = e.RepeatRule ?? "none";
                if (rule == "none")
                {
                    if (e.EventDate.Date >= start.Date && e.EventDate.Date <= end)
                        result.Add(e);
                    continue;
                }

                // 从事件首次日期开始，按规则生成落在 [start, end] 内的实例（最多回溯/前瞻 400 期保护）
                DateTime cursor = rule == "lunar"
                    ? LunarCalendar.LunarAnniversaryToSolar(
                        GetLunarMonth(e.EventDate), GetLunarDay(e.EventDate), start.Year)
                    : e.EventDate.Date;

                for (int i = 0; i < 400; i++)
                {
                    DateTime instance = rule switch
                    {
                        "weekly" => cursor.AddDays(7 * i),
                        "monthly" => cursor.AddMonths(i),
                        "yearly" => cursor.AddYears(i),
                        "lunar" => LunarCalendar.LunarAnniversaryToSolar(
                            GetLunarMonth(e.EventDate), GetLunarDay(e.EventDate), start.Year + i),
                        _ => cursor
                    };
                    if (instance.Date > end) break;
                    if (instance.Date >= start.Date)
                    {
                        // 复制实例，避免修改原始事件
                        var clone = CloneEvent(e, instance);
                        result.Add(clone);
                    }
                    if (rule == "lunar" && start.Year + i > 2100) break;
                }
            }
            return result.OrderBy(e => e.EventDate).ThenBy(e => e.StartTime).ToList();
        }

        private static int GetLunarMonth(DateTime date)
        {
            string label = LunarCalendar.GetLunarDay(date); // 如 "冬月初一" / "闰五月初三"
            if (label.StartsWith("闰")) label = label.Substring(1);
            int idx = label.IndexOf('月');
            if (idx <= 0) return 1;
            string m = label.Substring(0, idx);
            return m switch
            {
                "正" => 1, "冬" => 11, "腊" => 12,
                _ => int.TryParse(m, out var v) ? v : 1
            };
        }

        private static int GetLunarDay(DateTime date)
        {
            string label = LunarCalendar.GetLunarDay(date);
            int idx = label.LastIndexOf('月');
            if (idx < 0 || idx + 1 >= label.Length) return 1;
            string dayPart = label.Substring(idx + 1); // 如 "初一"
            int d = dayPart switch
            {
                "初一" => 1, "初二" => 2, "初三" => 3, "初四" => 4, "初五" => 5,
                "初六" => 6, "初七" => 7, "初八" => 8, "初九" => 9, "初十" => 10,
                "十一" => 11, "十二" => 12, "十三" => 13, "十四" => 14, "十五" => 15,
                "十六" => 16, "十七" => 17, "十八" => 18, "十九" => 19, "二十" => 20,
                "廿一" => 21, "廿二" => 22, "廿三" => 23, "廿四" => 24, "廿五" => 25,
                "廿六" => 26, "廿七" => 27, "廿八" => 28, "廿九" => 29, "三十" => 30,
                _ => 1
            };
            return d;
        }

        private static EventItem CloneEvent(EventItem src, DateTime newDate)
        {
            return new EventItem
            {
                Id = src.Id,
                Title = src.Title,
                EventDate = newDate,
                StartTime = src.StartTime,
                EndTime = src.EndTime,
                RemindDays = src.RemindDays,
                RemindHours = src.RemindHours,
                RemindMinutes = src.RemindMinutes,
                Notes = src.Notes,
                RepeatRule = src.RepeatRule,
                SeriesId = src.SeriesId,
                LinkedTodoId = src.LinkedTodoId,
                ReminderFired = src.ReminderFired,
                CompletedDates = new List<string>(src.CompletedDates ?? new List<string>()),
                CreatedAt = src.CreatedAt
            };
        }

        /// <summary>持久化保存全部事件</summary>
        public void SaveEvents(IEnumerable<EventItem> items)
        {
            if (items == null) return;
            SelfWriteSuppress?.Invoke();
            _storage.QueueSave(items, 300);
        }

        public void Flush() => _storage.Flush();

        public void Dispose() => _storage.Dispose();
    }
}
