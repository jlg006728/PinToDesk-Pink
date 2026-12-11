using System.ComponentModel;
using System.Text.Json.Serialization;

namespace PinToDesk.Models
{
    /// <summary>
    /// 轻量级子任务检查项（挂在 TodoItem 下，展开显示 2~3 个即可）
    /// </summary>
    public class SubTask : INotifyPropertyChanged
    {
        private string _title = string.Empty;
        private bool _isCompleted;

        public string Title
        {
            get => _title;
            set
            {
                if (_title != value) { _title = value; OnPropertyChanged(nameof(Title)); }
            }
        }

        public bool IsCompleted
        {
            get => _isCompleted;
            set
            {
                if (_isCompleted != value) { _isCompleted = value; OnPropertyChanged(nameof(IsCompleted)); }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
