using System;

namespace PinToDesk.Common
{
    /// <summary>
    /// "一天"的边界：每日凌晨 04:00 为新一天起点。
    /// 例如 2026-12-09 03:59 属于 12-08；2026-12-09 04:00 属于 12-09。
    /// </summary>
    public static class DayBoundary
    {
        public static readonly TimeSpan Cutoff = TimeSpan.FromHours(4);

        /// <summary>取得某个时间所属的"自然日"（以凌晨4点为界）</summary>
        public static DateTime DayOf(DateTime time)
        {
            var adjusted = time - Cutoff;
            return adjusted.Date;
        }

        /// <summary>两个时间是否属于同一个"自然日"</summary>
        public static bool IsSameDay(DateTime a, DateTime b) => DayOf(a) == DayOf(b);

        /// <summary>显示用的日期文字，如 "12月09日 周二"</summary>
        public static string DayLabel(DateTime day)
        {
            string week = day.DayOfWeek switch
            {
                DayOfWeek.Monday => "周一",
                DayOfWeek.Tuesday => "周二",
                DayOfWeek.Wednesday => "周三",
                DayOfWeek.Thursday => "周四",
                DayOfWeek.Saturday => "周六",
                DayOfWeek.Sunday => "周日",
                _ => "周五",
            };
            return $"{day.Month}月{day.Day:00}日 {week}";
        }

        /// <summary>该日区间的起始时刻</summary>
        public static DateTime DayStart(DateTime day) => day.Add(Cutoff);
    }
}
