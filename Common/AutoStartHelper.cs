using System;
using Microsoft.Win32;

namespace PinToDesk.Common
{
    /// <summary>
    /// 开机启动项配置助手（含路径移动自动校准）
    /// </summary>
    public static class AutoStartHelper
    {
        private const string AppName = "PinToDesk";
        private const string RegistryKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

        /// <summary>
        /// 开启或关闭开机自启
        /// </summary>
        public static void SetAutoStart(bool enable) => SetAutoStartEnabled(enable);

        /// <summary>
        /// 检查是否已设置开机自启
        /// </summary>
        public static bool IsAutoStartEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RegistryKey, false);
                if (key == null) return false;

                var value = key.GetValue(AppName) as string;
                if (string.IsNullOrWhiteSpace(value)) return false;

                string currentExe = Environment.ProcessPath ?? string.Empty;
                if (string.IsNullOrWhiteSpace(currentExe)) return false;

                string registeredPath = StripArgs(value);
                return string.Equals(registeredPath, currentExe, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AutoStartHelper: 注册表读取失败 - {ex.Message}");
                return false;
            }
        }

        /// <summary>从带参数的 Run 值里提取 exe 路径部分</summary>
        private static string ExtractPath(string value)
        {
            value = value.Trim();
            if (value.StartsWith("\""))
            {
                int end = value.IndexOf('"', 1);
                return end > 0 ? value.Substring(1, end - 1) : value.Trim('"');
            }
            int space = value.IndexOf(' ');
            return space > 0 ? value.Substring(0, space) : value;
        }

        /// <summary>去掉参数，仅保留 exe 路径（兼容旧版 IsAutoStartEnabled 调用）</summary>
        private static string StripArgs(string value) => ExtractPath(value);

        /// <summary>
        /// 检查并校准自启路径：
        /// 自启值始终指向「守护模式」（exe --guard）。守护进程负责常驻托盘、独占 Ctrl+D、自动拉起主程序。
        /// 路径不一致时自动更新，并保留守护参数。
        /// </summary>
        public static void CheckAndSyncPath()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RegistryKey, true);
                if (key == null) return;

                var value = key.GetValue(AppName) as string;
                if (string.IsNullOrWhiteSpace(value)) return;

                string currentExe = Environment.ProcessPath ?? string.Empty;
                if (string.IsNullOrWhiteSpace(currentExe)) return;

                string registeredPath = ExtractPath(value);
                string desired = $"\"{currentExe}\" --guard";
                if (!string.Equals(registeredPath, currentExe, StringComparison.OrdinalIgnoreCase)
                    || value.IndexOf("--guard", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    key.SetValue(AppName, desired);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AutoStartHelper: 校准自启路径失败 - {ex.Message}");
            }
        }

        /// <summary>设置开机自启（守护模式，常驻托盘 + Ctrl+D + 自动拉起主程序）</summary>
        public static void SetAutoStartEnabled(bool enabled)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RegistryKey, true);
                if (key == null) return;
                if (enabled)
                {
                    string? exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe))
                        key.SetValue(AppName, $"\"{exe}\" --guard");
                }
                else
                {
                    key.DeleteValue(AppName, false);
                }
            }
            catch { }
        }
    }
}
