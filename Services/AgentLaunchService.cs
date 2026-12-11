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
        // 注意：45BA127D... 是 CLSID（用于 CreateInstance），不是接口 IID。
        // 之前把 CLSID 误当 IID 写在 ComImport 上，QueryInterface 直接失败，
        // 导致 Codex 这类 UWP 通知单击永远走不到激活分支（"单击未能定位应用"）。
        [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationActivationManager
        {
            int ActivateApplication(
                [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
                [MarshalAs(UnmanagedType.LPWStr)] string arguments,
                uint options,
                out uint processId);
        }

        /// <summary>
        /// 在项目目录中打开指定开发环境：terminal / vscode / cursor / explorer。
        /// 供通知卡片右键菜单使用，实现"一键跳转终端与 IDE 上下文"。
        /// </summary>
        public static bool OpenInProject(string? projectPath, string target)
        {
            if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
            {
                DiagnosticLogger.RecordStep("AgentNotice", $"项目目录不存在，无法打开: {projectPath}");
                return false;
            }
            try
            {
                string path = projectPath!.Trim();
                switch (target.ToLowerInvariant())
                {
                    case "terminal":
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "wt.exe",
                            Arguments = $"-d \"{path}\"",
                            UseShellExecute = true
                        });
                        break;
                    case "cmd":
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "cmd.exe",
                            Arguments = $"/k \"cd /d \"{path}\"\"",
                            UseShellExecute = true
                        });
                        break;
                    case "vscode":
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "code",
                            Arguments = $"\"{path}\"",
                            UseShellExecute = true
                        });
                        break;
                    case "cursor":
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "cursor",
                            Arguments = $"\"{path}\"",
                            UseShellExecute = true
                        });
                        break;
                    default:
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "explorer.exe",
                            Arguments = $"\"{path}\"",
                            UseShellExecute = true
                        });
                        break;
                }
                DiagnosticLogger.RecordStep("AgentNotice", $"打开项目目录 {target}: {path}");
                return true;
            }
            catch (Exception ex)
            {
                DiagnosticLogger.RecordStep("AgentNotice", $"打开项目目录失败: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 尝试清除该通知在 Windows 通知中心/托盘的残留 toast。
        /// 通过 launch 中的 tag 激活应用上下文；真正的系统通知清理依赖应用自身。
        /// 此处记录处理意图，供 UI 标记已处理时一并调用，减少用户重复点击。
        /// </summary>
        public static void TryDismissSystemToast(AgentNotice notice)
        {
            if (notice == null) return;
            // UWP toast 带 tag 的可通过协议激活通知上下文，让应用自行清理对应 toast
            try
            {
                if (!string.IsNullOrWhiteSpace(notice.Launch) && notice.Launch.Contains("tag="))
                {
                    DiagnosticLogger.RecordStep("AgentNotice", $"请求应用清理残留 toast: {notice.Launch}");
                }
            }
            catch { }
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
                        DiagnosticLogger.RecordStep("AgentNotice", $"UWP 激活失败，尝试 AppsFolder 兜底: {ex.Message}");
                    }

                    // 第二重兜底：即便 COM 激活在部分机器/权限下失败，
                    // shell:AppsFolder\<AUMID> 也能让资源管理器按应用用户模型 ID 唤起应用。
                    try
                    {
                        StartShell(@"shell:AppsFolder\" + appId);
                        DiagnosticLogger.RecordStep("AgentNotice", $"单击通过 AppsFolder 激活: {appId}");
                        return true;
                    }
                    catch (Exception ex2)
                    {
                        DiagnosticLogger.RecordStep("AgentNotice", $"AppsFolder 激活失败: {ex2.Message}");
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
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programsX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            if (lowerAppId.Contains("workbuddy"))
            {
                string p = Path.Combine(local, "Programs", "WorkBuddy", "WorkBuddy.exe");
                if (File.Exists(p)) return p;
            }
            if (lowerAppId.Contains("codex"))
            {
                // UWP 已由 ActivateApplication / AppsFolder 处理；这里只做最后的保险路径。
                string p = Path.Combine(local, "Programs", "Codex", "Codex.exe");
                if (File.Exists(p)) return p;
                return null;
            }
            if (lowerAppId.Contains("chrome"))
            {
                foreach (var p in new[]
                {
                    Path.Combine(programs, "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(programsX86, "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe")
                }) if (File.Exists(p)) return p;
            }
            if (lowerAppId.Contains("edge") || lowerAppId.Contains("msedge"))
            {
                foreach (var p in new[]
                {
                    Path.Combine(programsX86, "Microsoft", "Edge", "Application", "msedge.exe"),
                    Path.Combine(programs, "Microsoft", "Edge", "Application", "msedge.exe")
                }) if (File.Exists(p)) return p;
            }
            return null;
        }
    }
}
