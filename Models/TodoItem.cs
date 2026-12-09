using System;
using System.ComponentModel;
using System.Text.Json.Serialization;
using PinToDesk.Common;

namespace PinToDesk.Models
{
    public class TodoItem : INotifyPropertyChanged
    {
        private string _title = string.Empty;
        private int _order = 0;
        private DateTime? _dueDate = null;
        private bool _isCompleted = false;
        private string _priority = "medium";
        private string _repeatRule = "none";
        private bool _reminderEnabled = false;
        private DateTime? _completedAt = null;
        // ── 计时器（正计时 / 倒计时）──────────────────────
        private string _timerMode = "none";       // none / countup / countdown
        private DateTime? _timerStart = null;     // 本次计时开始时刻
        private long _timerAccumulatedSec = 0;    // 累计秒数（暂停时保存）
        private long _timerTargetSec = 0;         // 倒计时目标时长（秒）
        private bool _timerRunning = false;       // 是否正在计时

        public Guid Id { get; set; } = Guid.NewGuid();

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

        public DateTime CreatedAt { get; set; } = DateTime.Now;

        public int Order
        {
            get => _order;
            set
            {
                if (_order != value)
                {
                    _order = value;
                    OnPropertyChanged(nameof(Order));
                }
            }
        }

        /// <summary>截止日期（null 表示无截止日期）</summary>
        public DateTime? DueDate
        {
            get => _dueDate;
            set
            {
                if (_dueDate != value)
                {
                    _dueDate = value;
                    OnPropertyChanged(nameof(DueDate));
                    OnPropertyChanged(nameof(CountdownText));
                    OnPropertyChanged(nameof(IsOverdue));
                    OnPropertyChanged(nameof(MoodEmoji));
                }
            }
        }

        /// <summary>是否已完成</summary>
        public bool IsCompleted
        {
            get => _isCompleted;
            set
            {
                if (_isCompleted != value)
                {
                    _isCompleted = value;
                    // 记录完成时刻（以凌晨4点为界的"哪一天"由此决定）；取消勾选则清空
                    _completedAt = value ? DateTime.Now : (DateTime?)null;
                    OnPropertyChanged(nameof(IsCompleted));
                    OnPropertyChanged(nameof(CompletedAt));
                    OnPropertyChanged(nameof(CountdownText));
                    OnPropertyChanged(nameof(MoodEmoji));
                }
            }
        }

        /// <summary>完成时刻（null 表示未完成或旧数据未完成）。归档以凌晨4点为界判断归属日。</summary>
        public DateTime? CompletedAt
        {
            get => _completedAt;
            set
            {
                if (_completedAt != value)
                {
                    _completedAt = value;
                    OnPropertyChanged(nameof(CompletedAt));
                }
            }
        }

        /// <summary>优先级：high / medium / low</summary>
        public string Priority
        {
            get => _priority;
            set
            {
                if (_priority != value)
                {
                    _priority = value;
                    OnPropertyChanged(nameof(Priority));
                    OnPropertyChanged(nameof(MoodEmoji));
                }
            }
        }

        /// <summary>重复规则：none / daily / weekly / monthly</summary>
        public string RepeatRule
        {
            get => _repeatRule;
            set
            {
                if (_repeatRule != value)
                {
                    _repeatRule = value;
                    OnPropertyChanged(nameof(RepeatRule));
                    OnPropertyChanged(nameof(RepeatText));
                }
            }
        }

        /// <summary>是否开启到期提醒</summary>
        public bool ReminderEnabled
        {
            get => _reminderEnabled;
            set
            {
                if (_reminderEnabled != value)
                {
                    _reminderEnabled = value;
                    OnPropertyChanged(nameof(ReminderEnabled));
                }
            }
        }

        // ── 计时器属性（正计时 / 倒计时）────────────────────

        /// <summary>计时模式：none / countup（正计时） / countdown（倒计时）</summary>
        public string TimerMode
        {
            get => _timerMode;
            set
            {
                if (_timerMode != value)
                {
                    _timerMode = value;
                    OnPropertyChanged(nameof(TimerMode));
                    OnPropertyChanged(nameof(TimerText));
                    OnPropertyChanged(nameof(HasTimer));
                }
            }
        }

        public DateTime? TimerStart
        {
            get => _timerStart;
            set { _timerStart = value; OnPropertyChanged(nameof(TimerStart)); }
        }

        /// <summary>累计秒数（暂停时定格）</summary>
        public long TimerAccumulatedSec
        {
            get => _timerAccumulatedSec;
            set { _timerAccumulatedSec = value; OnPropertyChanged(nameof(TimerAccumulatedSec)); }
        }

        /// <summary>倒计时目标秒数</summary>
        public long TimerTargetSec
        {
            get => _timerTargetSec;
            set
            {
                _timerTargetSec = value;
                OnPropertyChanged(nameof(TimerTargetSec));
                OnPropertyChanged(nameof(TimerText));
            }
        }

        public bool TimerRunning
        {
            get => _timerRunning;
            set { _timerRunning = value; OnPropertyChanged(nameof(TimerRunning)); }
        }

        [JsonIgnore] public bool HasTimer => _timerMode != "none";

        /// <summary>当前已运行秒数（含正在计时部分）</summary>
        public long GetElapsedSeconds()
        {
            long sec = _timerAccumulatedSec;
            if (_timerRunning && _timerStart.HasValue)
                sec += (long)(DateTime.Now - _timerStart.Value).TotalSeconds;
            return Math.Max(0, sec);
        }

        /// <summary>倒计时是否结束</summary>
        [JsonIgnore]
        public bool IsTimerFinished => _timerMode == "countdown" && _timerTargetSec > 0
                                       && GetElapsedSeconds() >= _timerTargetSec;

        /// <summary>计时显示文本</summary>
        [JsonIgnore]
        public string TimerText
        {
            get
            {
                if (_timerMode == "none") return string.Empty;
                if (_timerMode == "countdown")
                {
                    if (IsTimerFinished) return "⏰ 时间到！";
                    long remain = Math.Max(0, _timerTargetSec - GetElapsedSeconds());
                    return $"⏳ {FormatDuration(remain)}";
                }
                // 正计时精确到秒，固定显示 时:分:秒
                return $"⏱ {FormatCountup(GetElapsedSeconds())}";
            }
        }

        private static string FormatDuration(long sec)
        {
            if (sec < 0) sec = 0;
            long h = sec / 3600, m = (sec % 3600) / 60, s = sec % 60;
            return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
        }

        /// <summary>正计时格式：固定 时:分:秒（精确到秒）</summary>
        private static string FormatCountup(long sec)
        {
            if (sec < 0) sec = 0;
            long h = sec / 3600, m = (sec % 3600) / 60, s = sec % 60;
            return $"{h:00}:{m:00}:{s:00}";
        }

        /// <summary>切换计时开始/暂停，返回切换后是否运行中</summary>
        public bool ToggleTimer()
        {
            if (_timerMode == "none") return false;
            if (_timerRunning)
            {
                if (_timerStart.HasValue)
                {
                    _timerAccumulatedSec += (long)(DateTime.Now - _timerStart.Value).TotalSeconds;
                    _timerStart = null;
                }
                _timerRunning = false;
            }
            else
            {
                _timerStart = DateTime.Now;
                _timerRunning = true;
            }
            OnPropertyChanged(nameof(TimerRunning));
            OnPropertyChanged(nameof(TimerText));
            return _timerRunning;
        }

        /// <summary>重置计时为 0，保持运行/暂停状态</summary>
        public void ResetTimer()
        {
            _timerAccumulatedSec = 0;
            _timerStart = _timerRunning ? DateTime.Now : (DateTime?)null;
            OnPropertyChanged(nameof(TimerText));
        }

        // ── 仅供界面显示的计算属性（不写入数据文件） ──────────

        [JsonIgnore]
        public bool IsOverdue => DueDate.HasValue && !IsCompleted && DueDate.Value.Date < DateTime.Today;

        [JsonIgnore]
        public bool IsDueToday => DueDate.HasValue && !IsCompleted && DueDate.Value.Date == DateTime.Today;

        [JsonIgnore]
        public string CountdownText
        {
            get
            {
                if (!DueDate.HasValue) return string.Empty;
                if (IsCompleted) return "✓ 已完成";
                int days = (DueDate.Value.Date - DateTime.Today).Days;
                if (days < 0) return $"⚠ 逾期 {-days} 天";
                if (days == 0) return "⏰ 今天到期";
                if (days == 1) return "⏰ 明天到期";
                return $"🌸 还剩 {days} 天";
            }
        }

        /// <summary>
        /// 优先级图标：统一粉色系花朵/爱心，视觉大小接近、风格协调。
        /// 重要 💖 / 普通 🌸 / 次要 🌼 / 已完成 💗
        /// </summary>
        [JsonIgnore]
        public string MoodEmoji => IsCompleted
            ? "💗"
            : Priority == "high" ? "💖" : Priority == "low" ? "🌼" : "🌸";

        /// <summary>归档历史：完成日标签（按凌晨4点归属的自然日）</summary>
        [JsonIgnore]
        public string CompletedDayLabel => CompletedAt.HasValue
            ? DayBoundary.DayLabel(DayBoundary.DayOf(CompletedAt.Value))
            : "";

        /// <summary>归档历史：完成时刻文本</summary>
        [JsonIgnore]
        public string CompletedTimeText => CompletedAt?.ToString("HH:mm") ?? "";

        /// <summary>仅用于历史列表分组显示</summary>
        [JsonIgnore]
        public bool IsDayHeader { get; set; }

        [JsonIgnore]
        public string RepeatText => RepeatRule switch
        {
            "daily" => "🔁 每天",
            "weekly" => "🔁 每周",
            "monthly" => "🔁 每月",
            _ => string.Empty
        };

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        /// <summary>强制刷新倒计时/计时器等计算属性（跨天、每秒由定时器调用）</summary>
        public void RaiseRefresh()
        {
            OnPropertyChanged(nameof(CountdownText));
            OnPropertyChanged(nameof(IsOverdue));
            OnPropertyChanged(nameof(IsDueToday));
            OnPropertyChanged(nameof(MoodEmoji));
            OnPropertyChanged(nameof(TimerText));
            OnPropertyChanged(nameof(IsTimerFinished));
        }

        /// <summary>按重复规则把截止日推进到下一次</summary>
        public DateTime? GetNextDueDate()
        {
            if (!DueDate.HasValue || RepeatRule == "none") return DueDate;
            return RepeatRule switch
            {
                "daily" => DueDate.Value.AddDays(1),
                "weekly" => DueDate.Value.AddDays(7),
                "monthly" => DueDate.Value.AddMonths(1),
                _ => DueDate
            };
        }
    }
}
