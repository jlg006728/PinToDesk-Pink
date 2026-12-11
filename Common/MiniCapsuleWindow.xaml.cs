using System;
using System.Windows;
using System.Windows.Input;
using PinToDesk.Models;

namespace PinToDesk.Common
{
    /// <summary>
    /// 悬浮迷你胶囊：主面板隐藏（Ctrl+D）时，在屏幕角落显示当前计时任务的剩余/已用时间与暂停按钮，
    /// 防止进入心流后忘记时间节点。拖动可移动位置。
    /// </summary>
    public partial class MiniCapsuleWindow : Window
    {
        private TodoItem? _current;
        private readonly MainWindow _ownerTodo;

        public MiniCapsuleWindow(MainWindow owner)
        {
            _ownerTodo = owner;
            InitializeComponent();
            PlaceAtCorner();
        }

        /// <summary>放到主屏幕右下角（避开任务栏），物理坐标感知 DPI</summary>
        private void PlaceAtCorner()
        {
            try
            {
                double w = System.Windows.SystemParameters.WorkArea.Width;
                double h = System.Windows.SystemParameters.WorkArea.Height;
                double left = System.Windows.SystemParameters.WorkArea.Left;
                double top = System.Windows.SystemParameters.WorkArea.Top;
                Left = left + w - Width - 24;
                Top = top + h - Height - 24;
            }
            catch { }
        }

        /// <summary>绑定当前计时任务；null 表示隐藏胶囊</summary>
        public void Bind(TodoItem? item)
        {
            _current = item;
            if (item == null || !item.HasTimer)
            {
                Hide();
                return;
            }
            TaskTitle.Text = item.Title;
            UpdateText();
            if (!IsVisible) Show();
        }

        /// <summary>每秒刷新计时文本</summary>
        public void Tick()
        {
            if (_current == null || !IsVisible) return;
            UpdateText();
        }

        private void UpdateText()
        {
            if (_current == null) return;
            if (_current.TimerMode == "countdown")
            {
                TimeText.Text = _current.TimerText.Replace("⏳ ", "").Replace("⏰ ", "");
            }
            else
            {
                TimeText.Text = _current.TimerText.Replace("⏱ ", "");
            }
            PauseBtn.Content = _current.TimerRunning ? "⏸" : "▶";
        }

        private void PauseBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_current == null || !_current.HasTimer) return;
            _current.ToggleTimer();
            _ownerTodo.PersistTimerState();
            UpdateText();
        }

        private void Capsule_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            e.Cancel = true;
            Hide();
        }

        public void CloseSilently()
        {
            try { Close(); } catch { }
        }
    }
}
