using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PinToDesk.Common;
using PinToDesk.Models;

namespace PinToDesk.Services
{
    /// <summary>
    /// 单击 Agent 通知时，把通知还原到来源应用并尽量定位到对应的任务/会话/项目。
    /// - WorkBuddy：launch 是 workbuddy://task-notification?sessionId=xxx 深链，直接打开对应会话。
    /// - UWP 应用（Codex 等）：调用 Windows IApplicationActivationManager，带 launch 参数激活，
    ///   使应用进入对应 toast 的上下文（type=click&amp;tag=xxx）。
    /// - 兜底：按 AppId 猜应用安装位置，直接启动。
    /// </summary>
    public static class AgentLaunchService
    {
        // IApplicationActivationManager（Win8+）：按 AppUserModelId + 参数激活应用
        [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationActivationManager
        {
            int ActivateApplication(
                [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
                [MarshalAs(UnmanagedType.LPWStr)] string arguments,
                uint options,
                out uint processId);
        }

        /// <summary>打开通知对应的应用与项目，返回是否成功发起。</summary>
        public static bool Open(AgentNotice notice)
        {
            if (notice == null) return false;
            string launch = notice.Launch ?? string.Empty;
            string appId = notice.AppId ?? string.Empty;
            string lower = appId.ToLowerInvariant();

            try
            {
                // 1) WorkBuddy 深链：workbuddy://task-notification?sessionId=xxx
                if (lower.Contains("workbuddy") && launch.StartsWith("workbuddy://", StringComparison.OrdinalIgnoreCase))
                {
                    StartShell(launch);
                    DiagnosticLogger.RecordStep("AgentNotice", $"单击打开 WorkBuddy 会话: {launch}");
                    return true;
                }

                // 2) 任意协议深链（如 xxx://...），交给系统已注册的协议处理器
                if (IsScheme(launch))
                {
                    StartShell(launch);
                    DiagnosticLogger.RecordStep("AgentNotice", $"单击打开协议深链: {launch}");
                    return true;
                }

                // 3) UWP 应用（AppId 含 !App）：带 launch 参数激活，进入对应通知上下文
                if (appId.Contains("!"))
                {
                    try
                    {
                        var mgr = (IApplicationActivationManager)Activator.CreateInstance(
                            Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"))!)!;
                        int hr = mgr.ActivateApplication(appId, launch, 0, out _);
                        if (hr >= 0)
                        {
                            DiagnosticLogger.RecordStep("AgentNotice", $"单击激活 UWP 应用: {appId} args={launch}");
                            return true;
                        }
                    }
                    catch (Exception ex)
                    {
                        DiagnosticLogger.RecordStep("AgentNotice", $"UWP 激活失败，尝试兜底: {ex.Message}");
                    }
                }

                // 4) 兜底：按应用名启动程序
                string? exe = GuessExecutable(lower);
                if (exe != null && File.Exists(exe))
                {
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                    DiagnosticLogger.RecordStep("AgentNotice", $"单击兜底启动应用: {exe}");
                    return true;
                }

                DiagnosticLogger.RecordStep("AgentNotice", $"单击未能定位应用: AppId={appId} Launch={launch}");
                return false;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("AgentNotice", $"单击打开应用失败: {ex.Message}");
                return false;
            }
        }

        private static void StartShell(string target)
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }

        private static bool IsScheme(string s)
        {
            return Regex.IsMatch(s ?? string.Empty, @"^[A-Za-z][A-Za-z0-9+.\-]*://");
        }

        private static string? GuessExecutable(string lowerAppId)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (lowerAppId.Contains("workbuddy"))
            {
                string p = Path.Combine(local, "Programs", "WorkBuddy", "WorkBuddy.exe");
                if (File.Exists(p)) return p;
            }
            if (lowerAppId.Contains("codex"))
            {
                // UWP 已由上述激活处理；若失败，可通过 shell:AppsFolder 打开
                return null;
            }
            return null;
        }
    }
}
