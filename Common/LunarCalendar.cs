using System;
using System.Collections.Generic;

namespace PinToDesk.Common
{
    /// <summary>
    /// 轻量农历/节气/节日工具：为月历格子生成"冬月初一""大雪""圣诞节"这类标注文本。
    /// 采用通用 1900–2100 农历数据表与节气近似公式，误差在日历展示可接受范围内。
    /// </summary>
    public static class LunarCalendar
    {
        // 每年农历信息：低4位=闰月大小(有闰月时)，bit4-15=12个月大小(1=30天,0=29天)，bit16-19=闰月月份
        private static readonly int[] LunarInfo = {
            0x04bd8,0x04ae0,0x0a570,0x054d5,0x0d260,0x0d950,0x16554,0x056a0,0x09ad0,0x055d2,//1900-1909
            0x04ae0,0x0a5b6,0x0a4d0,0x0d250,0x1d255,0x0b540,0x0d6a0,0x0ada2,0x095b0,0x14977,//1910-1919
            0x04970,0x0a4b0,0x0b4b5,0x06a50,0x06d40,0x1ab54,0x02b60,0x09570,0x052f2,0x04970,//1920-1929
            0x06566,0x0d4a0,0x0ea50,0x06e95,0x05ad0,0x02b60,0x186e3,0x092e0,0x1c8d7,0x0c950,//1930-1939
            0x0d4a0,0x1d8a6,0x0b550,0x056a0,0x1a5b4,0x025d0,0x092d0,0x0d2b2,0x0a950,0x0b557,//1940-1949
            0x06ca0,0x0b550,0x15355,0x04da0,0x0a5d0,0x14573,0x052d0,0x0a9a8,0x0e950,0x06aa0,//1950-1959
            0x0aea6,0x0ab50,0x04b60,0x0aae4,0x0a570,0x05260,0x0f263,0x0d950,0x05b57,0x056a0,//1960-1969
            0x096d0,0x04dd5,0x04ad0,0x0a4d0,0x0d4d4,0x0d250,0x0d558,0x0b540,0x0b5a0,0x195a6,//1970-1979
            0x095b0,0x049b0,0x0a974,0x0a4b0,0x0b27a,0x06a50,0x06d40,0x0af46,0x0ab60,0x09570,//1980-1989
            0x04af5,0x04970,0x064b0,0x074a3,0x0ea50,0x06b58,0x05ac0,0x0ab60,0x096d5,0x092e0,//1990-1999
            0x0c960,0x0d954,0x0d4a0,0x0da50,0x07552,0x056a0,0x0abb7,0x025d0,0x092d0,0x0cab5,//2000-2009
            0x0a950,0x0b4a0,0x0baa4,0x0ad50,0x055d9,0x04ba0,0x0a5b0,0x15176,0x052b0,0x0a930,//2010-2019
            0x07954,0x06aa0,0x0ad50,0x05b52,0x04b60,0x0a6e6,0x0a4e0,0x0d260,0x0ea65,0x0d530,//2020-2029
            0x05aa0,0x076a3,0x096d0,0x04afb,0x04ad0,0x0a4d0,0x1d0b6,0x0d250,0x0d520,0x0dd45,//2030-2039
            0x0b5a0,0x056d0,0x055b2,0x049b0,0x0a577,0x0a4b0,0x0aa50,0x1b255,0x06d20,0x0ada0,//2040-2049
            0x14b63,0x09370,0x049f8,0x04970,0x064b0,0x168a6,0x0ea50,0x06b20,0x1a6c4,0x0aae0,//2050-2059
            0x0a2e0,0x0d2e3,0x0c960,0x0d557,0x0d4a0,0x0da50,0x05d55,0x056a0,0x0a6d0,0x055d4,//2060-2069
            0x052d0,0x0a9b8,0x0a950,0x0b4a0,0x0b6a6,0x0ad50,0x055a0,0x0aba4,0x0a5b0,0x052b0,//2070-2079
            0x0b273,0x06930,0x07337,0x06aa0,0x0ad50,0x14b55,0x04b60,0x0a570,0x054e4,0x0d160,//2080-2089
            0x0e968,0x0d520,0x0daa0,0x16aa6,0x056d0,0x04ae0,0x0a9d4,0x0a2d0,0x0d150,0x0f252,//2090-2099
            0x0d520 //2100
        };

        private static readonly string[] LunarMonths = {
            "正","二","三","四","五","六","七","八","九","十","冬","腊"
        };
        private static readonly string[] LunarDays = {
            "初一","初二","初三","初四","初五","初六","初七","初八","初九","初十",
            "十一","十二","十三","十四","十五","十六","十七","十八","十九","二十",
            "廿一","廿二","廿三","廿四","廿五","廿六","廿七","廿八","廿九","三十"
        };
        private static readonly string[] HeavenlyStems = { "甲", "乙", "丙", "丁", "戊", "己", "庚", "辛", "壬", "癸" };
        private static readonly string[] EarthlyBranches = { "子", "丑", "寅", "卯", "辰", "巳", "午", "未", "申", "酉", "戌", "亥" };
        private static readonly string[] Zodiacs = { "鼠", "牛", "虎", "兔", "龙", "蛇", "马", "羊", "猴", "鸡", "狗", "猪" };

        private static readonly DateTime BaseDate = new DateTime(1900, 1, 31);

        private static int LeapMonth(int year) => LunarInfo[year - 1900] & 0xf;
        private static int LeapDays(int year)
        {
            if ((LunarInfo[year - 1900] & 0x10000) != 0)
                return (LunarInfo[year - 1900] & 0xf) != 0 ? 30 : 29;
            return 0;
        }
        private static int MonthDays(int year, int month)
            => (LunarInfo[year - 1900] & (0x10000 >> month)) != 0 ? 30 : 29;
        private static int YearDays(int year)
        {
            int sum = 348;
            for (int i = 0x8000; i > 0x8; i >>= 1)
                sum += (LunarInfo[year - 1900] & i) != 0 ? 1 : 0;
            return sum + LeapDays(year);
        }

        /// <summary>公历日期 → (农历年, 月, 日, 是否闰月)</summary>
        private static (int Year, int Month, int Day, bool Leap) ToLunar(DateTime date)
        {
            if (date.Year < 1900 || date.Year > 2100) return (date.Year, 1, 1, false);

            TimeSpan offset = date.Date - new DateTime(1900, 1, 31);
            int days = (int)offset.TotalDays;
            int year = 1900, temp = 0;

            for (year = 1900; year < 2101 && days > 0; year++)
            {
                temp = YearDays(year);
                if (days < temp) break;
                days -= temp;
            }
            if (year > 2100) return (2100, 12, 1, false);

            int leap = LeapMonth(year);
            bool isLeap = false;
            int month;
            for (month = 1; month < 13 && days >= 0; month++)
            {
                if (leap > 0 && month == leap + 1 && !isLeap)
                {
                    month--; // 回到闰月前
                    isLeap = true;
                    temp = LeapDays(year);
                }
                else
                {
                    temp = ((LunarInfo[year - 1900] & (0x10000 >> month)) == 0) ? 29 : 30;
                }
                if (isLeap && month == leap + 1) isLeap = false; // 闰月处理完
                days -= temp;
                if (days < 0) break;
            }
            if (days < 0) days += temp;
            int day = days + 1;
            if (month > 12) month = 12;
            return (year, month, day, isLeap);
        }

        private static readonly string[] MonthNames = { "正", "二", "三", "四", "五", "六", "七", "八", "九", "十", "冬", "腊" };
        private static readonly string[] DayNames = {
            "初一","初二","初三","初四","初五","初六","初七","初八","初九","初十",
            "十一","十二","十三","十四","十五","十六","十七","十八","十九","二十",
            "廿一","廿二","廿三","廿四","廿五","廿六","廿七","廿八","廿九","三十"
        };

        /// <summary>农历日文本，如"冬月初一"</summary>
        public static string GetLunarDay(DateTime date)
        {
            var (_, month, day, leap) = ToLunar(date);
            return (leap ? "闰" : "") + MonthNames[month - 1] + "月" + DayNames[day - 1];
        }

        // 固定公历节日
        private static readonly Dictionary<string, string> SolarFestivals = new()
        {
            {"1-1", "元旦"}, {"2-14", "情人节"}, {"3-8", "妇女节"}, {"3-12", "植树节"},
            {"4-1", "愚人节"}, {"5-1", "劳动节"}, {"5-4", "青年节"}, {"6-1", "儿童节"},
            {"7-1", "建党节"}, {"8-1", "建军节"}, {"9-10", "教师节"}, {"10-1", "国庆节"},
            {"11-11", "双十一"}, {"12-24", "平安夜"}, {"12-25", "圣诞节"}
        };

        // 固定农历节日
        private static readonly Dictionary<string, string> LunarFestivals = new()
        {
            {"1-1", "春节"}, {"1-15", "元宵"}, {"2-2", "龙抬头"}, {"5-5", "端午"},
            {"7-7", "七夕"}, {"7-15", "中元"}, {"8-15", "中秋"}, {"9-9", "重阳"},
            {"12-8", "腊八"}
        };

        // 二十四节气近似：每月两个节气，索引 [月-1][0=上半月,1=下半月]，通用日期偏移
        private static readonly int[][] SolarTermDays = {
            new[]{5,20}, new[]{4,19}, new[]{5,20}, new[]{5,20}, new[]{5,21}, new[]{5,21},
            new[]{7,22}, new[]{7,23}, new[]{8,23}, new[]{8,24}, new[]{7,22}, new[]{7,21}
        };
        private static readonly string[] SolarTermNames = {
            "小寒","大寒","立春","雨水","惊蛰","春分","清明","谷雨","立夏","小满","芒种","夏至",
            "小暑","大暑","立秋","处暑","白露","秋分","寒露","霜降","立冬","小雪","大雪","冬至"
        };

        /// <summary>取得某日期在月历格子里显示的标注文本（节日/节气优先，否则农历）</summary>
        public static string GetDayLabel(DateTime date)
        {
            string solarKey = $"{date.Month}-{date.Day}";
            if (SolarFestivals.TryGetValue(solarKey, out var sf)) return sf;

            var (_, lm, ld, _) = ToLunar(date);
            string lunarKey = $"{lm}-{ld}";
            if (LunarFestivals.TryGetValue(lunarKey, out var lf)) return lf;

            // 节气（用近似公式：日期 = 基准 + (年-1900)*0.2422 - 闰年修正）
            int[] termInfo = GetSolarTermDay(date.Year, date.Month);
            if (date.Day == termInfo[0]) return SolarTermNames[(date.Month - 1) * 2];
            if (date.Day == termInfo[1]) return SolarTermNames[(date.Month - 1) * 2 + 1];

            return GetLunarDay(date);
        }

        /// <summary>计算某年某月两个节气的日期（1900-2100 近似公式）</summary>
        private static int[] GetSolarTermDay(int year, int month)
        {
            if (year < 1900 || year > 2100)
                return SolarTermDays[month - 1];

            double[] cValues = {
                5.4055,20.12,3.87,18.73,5.63,20.646,4.81,20.1,5.52,21.04,5.678,22.011,
                7.108,22.83,7.5,23.13,7.646,23.042,8.318,23.438,7.438,22.36,7.18,21.94
            };
            int result0 = 0, result1 = 0;
            for (int k = 0; k < 2; k++)
            {
                int idx = (month - 1) * 2 + k;
                double y = (year - 1900) % 100;
                double d = cValues[idx] + y * 0.2422;
                int leapAdjust = (int)((y - cValues[idx] / 100) / 4); // 简易闰年修正
                int day = (int)d - leapAdjust;
                // 20世纪个别节气特例修正（常见表）
                if (idx == 10 && year == 2014) day = 6;  // 2014芒种
                if (idx == 12 && year == 2015) day = 8;  // 2015小暑
                if (idx == 18 && year == 2016) day = 9;  // 2016寒露
                if (day < 1) day = 1;
                if (k == 0) result0 = day; else result1 = day;
            }
            return new[] { result0, result1 };
        }

        /// <summary>
        /// 农历 anniversary（月/日）在指定公历年份中对应的公历日期。
        /// 用于"每年农历生日/纪念日"重复事件。若该农历年有闰月且目标日落在闰月，取闰月对应日。
        /// </summary>
        public static DateTime LunarAnniversaryToSolar(int lunarMonth, int lunarDay, int solarYear)
        {
            if (solarYear < 1900 || solarYear > 2100) solarYear = DateTime.Today.Year;
            try
            {
                DateTime start = new DateTime(solarYear, 1, 1);
                DateTime end = new DateTime(solarYear, 12, 31);
                for (DateTime d = start; d <= end; d = d.AddDays(1))
                {
                    var (_, m, day, _) = ToLunar(d);
                    if (m == lunarMonth && day == lunarDay) return d;
                }
            }
            catch { }
            // 找不到则退化为原始公历日期同月日
            return new DateTime(solarYear, Math.Max(1, Math.Min(12, lunarMonth)), Math.Max(1, Math.Min(28, lunarDay)));
        }

        /// <summary>生肖</summary>
        public static string GetZodiac(int lunarYear)
        {
            string[] zodiacs = { "鼠","牛","虎","兔","龙","蛇","马","羊","猴","鸡","狗","猪" };
            return zodiacs[((lunarYear - 4) % 12 + 12) % 12];
        }
    }
}
