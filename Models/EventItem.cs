using System;
using System.ComponentModel;
using System.Text.Json.Serialization;

namespace PinToDesk.Models
{
    /// <summary>
    /// 事件：按"发生日期"展示的日程项，与待办（按紧急程度/截止时间）区分。
    /// 属性：发生日期、开始时间、停止时间、提前提醒量（天/小时/分）。
    /// </summary>
    public class EventItem : INotifyPropertyChanged
    {
        private string _title = string.Empty;
        private DateTime _eventDate = DateTime.Today;
        private TimeSpan _startTime = new TimeSpan(9, 0, 0);
        private TimeSpan _endTime = new TimeSpan(10, 0, 0);
        private int _remindDays = 0;
        private int _remindHours = 0;
        private int _remindMinutes = 30;
        private string _notes = string.Empty;

        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>事件标题</summary>
        public string Title
        {
            get => _title;
            set
            {
                if (_title != value)
                {
                    _title = value;
                    OnPropertyChanged(nameof(Title));
                }
            }
        }

        /// <summary>发生日期（只取日期部分，时间由开始/停止时间决定）</summary>
        public DateTime EventDate
        {
            get => _eventDate;
            set
            {
                if (_eventDate.Date != value.Date)
                {
                    _eventDate = value.Date;
                    OnPropertyChanged(nameof(EventDate));
                    OnPropertyChanged(nameof(DateText));
                }
            }
        }

        /// <summary>开始时间</summary>
        public TimeSpan StartTime
        {
            get => _startTime;
            set
            {
                if (_startTime != value)
                {
                    _startTime = value;
                    OnPropertyChanged(nameof(StartTime));
                    OnPropertyChanged(nameof(TimeRangeText));
                }
            }
        }

        /// <summary>停止时间</summary>
        public TimeSpan EndTime
        {
            get => _endTime;
            set
            {
                if (_endTime != value)
                {
                    _endTime = value;
                    OnPropertyChanged(nameof(EndTime));
                    OnPropertyChanged(nameof(TimeRangeText));
                }
            }
        }

        /// <summary>提前提醒：天</summary>
        public int RemindDays
        {
            get => _remindDays;
            set
            {
                if (_remindDays != value)
                {
                    _remindDays = Math.Max(0, value);
                    OnPropertyChanged(nameof(RemindDays));
                    OnPropertyChanged(nameof(RemindText));
                }
            }
        }

        /// <summary>提前提醒：小时</summary>
        public int RemindHours
        {
            get => _remindHours;
            set
            {
                if (_remindHours != value)
                {
                    _remindHours = Math.Max(0, value);
                    OnPropertyChanged(nameof(RemindHours));
                    OnPropertyChanged(nameof(RemindText));
                }
            }
        }

        /// <summary>提前提醒：分钟</summary>
        public int RemindMinutes
        {
            get => _remindMinutes;
            set
            {
                if (_remindMinutes != value)
                {
                    _remindMinutes = Math.Max(0, value);
                    OnPropertyChanged(nameof(RemindMinutes));
                    OnPropertyChanged(nameof(RemindText));
                }
            }
        }

        /// <summary>备注</summary>
        public string Notes
        {
            get => _notes;
            set
            {
                if (_notes != value)
                {
                    _notes = value;
                    OnPropertyChanged(nameof(Notes));
                }
            }
        }

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        // ── 仅供界面显示的计算属性（不写入数据文件） ──────────

        [JsonIgnore]
        public string DateText => _eventDate.ToString("M月d日");

        [JsonIgnore]
        public string TimeRangeText => $"{_startTime:hh\\:mm} – {_endTime:hh\\:mm}";

        [JsonIgnore]
        public string RemindText
        {
            get
            {
                var parts = new System.Collections.Generic.List<string>();
                if (_remindDays > 0) parts.Add($"{_remindDays}天");
                if (_remindHours > 0) parts.Add($"{_remindHours}小时");
                if (_remindMinutes > 0) parts.Add($"{_remindMinutes}分");
                return parts.Count == 0 ? "不提醒" : "提前 " + string.Join(" ", parts);
            }
        }

        /// <summary>提醒触发的绝对时刻（开始时间 - 提前量）</summary>
        [JsonIgnore]
        public DateTime RemindAt => _eventDate.Add(_startTime)
            - TimeSpan.FromDays(_remindDays)
            - TimeSpan.FromHours(_remindHours)
            - TimeSpan.FromMinutes(_remindMinutes);

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
