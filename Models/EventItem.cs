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
        private string _repeatRule = "none";       // none/weekly/monthly/yearly/lunar
        private Guid? _linkedTodoId = null;        // 关联待办（双向）
        private bool _reminderFired = false;       // 提醒是否已触发（用于"一键转待办"）
        private Guid _seriesId = Guid.Empty;       // 重复序列 Id（同一规则的事件共享）
        private System.Collections.Generic.List<string> _completedDates = new(); // 已完成的实例日期（yyyy-MM-dd），重复事件按次独立完成

        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>重复规则：none / weekly / monthly / yearly / lunar(农历每年)</summary>
        public string RepeatRule
        {
            get => _repeatRule;
            set
            {
                if (_repeatRule != value) { _repeatRule = value ?? "none"; OnPropertyChanged(nameof(RepeatRule)); OnPropertyChanged(nameof(RepeatText)); }
            }
        }

        /// <summary>关联待办 Id（双向关联）</summary>
        public Guid? LinkedTodoId
        {
            get => _linkedTodoId;
            set { _linkedTodoId = value; OnPropertyChanged(nameof(LinkedTodoId)); }
        }

        /// <summary>提醒是否已触发（提醒后未处理，可一键转为今日重要待办）</summary>
        public bool ReminderFired
        {
            get => _reminderFired;
            set { _reminderFired = value; OnPropertyChanged(nameof(ReminderFired)); }
        }

        /// <summary>重复序列 Id（编辑/删除某次实例时用于定位整组）</summary>
        public Guid SeriesId
        {
            get => _seriesId;
            set { _seriesId = value; OnPropertyChanged(nameof(SeriesId)); }
        }

        /// <summary>已完成的实例日期列表（yyyy-MM-dd）。重复事件按发生日期分别标记完成。</summary>
        public System.Collections.Generic.List<string> CompletedDates
        {
            get => _completedDates;
            set
            {
                _completedDates = value ?? new System.Collections.Generic.List<string>();
                OnPropertyChanged(nameof(CompletedDates));
                OnPropertyChanged(nameof(IsCompleted));
            }
        }

        /// <summary>本实例（按其发生日期）是否已完成</summary>
        [JsonIgnore]
        public bool IsCompleted => _completedDates.Contains(_eventDate.ToString("yyyy-MM-dd"));

        /// <summary>切换本实例完成状态，返回切换后是否为已完成</summary>
        public bool ToggleCompleted()
        {
            string key = _eventDate.ToString("yyyy-MM-dd");
            bool nowCompleted;
            if (_completedDates.Contains(key))
            {
                _completedDates.Remove(key);
                nowCompleted = false;
            }
            else
            {
                _completedDates.Add(key);
                nowCompleted = true;
            }
            OnPropertyChanged(nameof(IsCompleted));
            return nowCompleted;
        }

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
                    OnPropertyChanged(nameof(IsCompleted));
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

        [JsonIgnore]
        public string RepeatText => _repeatRule switch
        {
            "weekly" => "🔁 每周",
            "monthly" => "🔁 每月",
            "yearly" => "🔁 每年",
            "lunar" => "🏮 农历每年",
            _ => string.Empty
        };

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
