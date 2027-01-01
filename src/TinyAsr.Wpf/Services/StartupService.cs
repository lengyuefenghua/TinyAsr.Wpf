using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace TinyAsr.Wpf.Services
{
    /// <summary>
    /// 管理员权限检测与开机自动启动：
    /// - 管理员模式开启时优先使用任务计划程序的登录任务（ONLOGON + HighestAvailable），登录时静默以管理员启动、不弹 UAC；
    /// - 普通权限或无法写入任务时退回当前用户的 HKCU\...\Run 启动项（登录时由程序自行请求提权）。
    /// 全部使用系统自带 API 与 schtasks.exe，不依赖任何第三方库。
    /// </summary>
    public static class StartupService
    {
        public const string TaskName = "SuishengTingxie";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "SuishengTingxie";

        public static string CurrentExePath
        {
            get
            {
                try
                {
                    var module = Process.GetCurrentProcess().MainModule;
                    if (module != null && !string.IsNullOrEmpty(module.FileName)) return module.FileName;
                }
                catch { }
                try
                {
                    var asm = System.Reflection.Assembly.GetEntryAssembly();
                    if (asm != null && !string.IsNullOrEmpty(asm.Location)) return asm.Location;
                }
                catch { }
                return "";
            }
        }

        /// <summary>当前进程是否以管理员身份运行。</summary>
        public static bool IsAdministrator()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    if (identity == null) return false;
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        /// <summary>登录启动任务是否存在。</summary>
        public static bool TaskExists()
        {
            string o, e;
            return RunSchtasks("/Query /TN \"" + TaskName + "\"", out o, out e) == 0;
        }

        /// <summary>当前用户 Run 启动项的命令行；不存在时返回 null。</summary>
        public static string GetRunCommand()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    return key == null ? null : key.GetValue(RunValueName) as string;
                }
            }
            catch { return null; }
        }

        /// <summary>
        /// 应用开机自动启动设置。
        /// preferAdminTask = true 且当前是管理员时写入免 UAC 的登录任务；否则写入当前用户 Run 启动项。
        /// 关闭时会同时清理任务与 Run 两项。
        /// </summary>
        public static bool ApplyAutoStart(bool enabled, bool preferAdminTask, out bool usedAdminTask, out string error)
        {
            usedAdminTask = false;
            error = null;
            string exe = CurrentExePath;

            if (!enabled)
            {
                string e1, e2;
                bool okRun = RemoveRunEntry(out e1);
                bool okTask = DeleteTask(out e2);
                if (!okRun || !okTask)
                {
                    error = e2 ?? e1 ?? "关闭开机自动启动失败";
                    return false;
                }
                return true;
            }

            if (string.IsNullOrEmpty(exe))
            {
                error = "无法确定程序路径";
                return false;
            }

            if (preferAdminTask && IsAdministrator())
            {
                string taskErr;
                if (CreateOrUpdateTask(exe, out taskErr))
                {
                    RemoveRunEntry(out _);
                    usedAdminTask = true;
                    return true;
                }
                // 任务计划不可用（例如被组策略禁用）时退回 Run 启动项，保证开机启动仍可用
                string runErr;
                if (SetRunEntry(exe, out runErr))
                {
                    usedAdminTask = false;
                    return true;
                }
                error = taskErr + "；" + runErr;
                return false;
            }

            string err;
            if (!SetRunEntry(exe, out err))
            {
                error = err;
                return false;
            }
            // 普通权限或关闭了管理员模式：使用 Run 启动项；如果当前恰好是管理员且存在旧的高权限任务，删掉避免重复启动
            if (IsAdministrator()) DeleteTask(out _);
            usedAdminTask = false;
            return true;
        }

        /// <summary>
        /// 启动时同步：仅当设置里开启了开机自启时，修正为与当前程序路径 / 权限模式一致的启动方式。
        /// 失败不弹窗打扰（设置页的开关仍会如实显示用户的意图）。
        /// </summary>
        public static void SyncOnStartup(bool autoStart, bool runAsAdmin)
        {
            if (!autoStart) return;
            try
            {
                bool usedTask;
                string err;
                ApplyAutoStart(true, runAsAdmin, out usedTask, out err);
            }
            catch { }
        }

        private static bool SetRunEntry(string exePath, out string error)
        {
            error = null;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null)
                    {
                        error = "无法打开当前用户的启动项注册表键";
                        return false;
                    }
                    key.SetValue(RunValueName, "\"" + exePath + "\" --autostart", RegistryValueKind.String);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "写入登录启动项失败：" + ex.Message;
                return false;
            }
        }

        private static bool RemoveRunEntry(out string error)
        {
            error = null;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key != null && key.GetValue(RunValueName) != null) key.DeleteValue(RunValueName, false);
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "移除登录启动项失败：" + ex.Message;
                return false;
            }
        }

        private static bool DeleteTask(out string error)
        {
            error = null;
            if (!TaskExists()) return true;
            string o, e;
            int code = RunSchtasks("/Delete /TN \"" + TaskName + "\" /F", out o, out e);
            if (code == 0 || !TaskExists()) return true;
            error = IsAdministrator()
                ? "删除开机启动任务失败：" + FirstLine(e, o)
                : "需要管理员权限才能关闭开机启动（当前存在管理员登录任务），请先以管理员身份重新启动";
            return false;
        }

        private static bool CreateOrUpdateTask(string exePath, out string error)
        {
            error = null;
            string xmlPath = Path.Combine(Path.GetTempPath(), "suisheng-autostart-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                string sid;
                using (var id = WindowsIdentity.GetCurrent())
                {
                    if (id == null || id.User == null) { error = "无法取得当前用户标识"; return false; }
                    sid = id.User.Value;
                }
                string cmd = SecurityElement.Escape(exePath);
                string sidXml = SecurityElement.Escape(sid);
                string xml =
                    "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                    "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                    "  <RegistrationInfo><Description>随声听写 登录时自动启动</Description></RegistrationInfo>\r\n" +
                    "  <Triggers>\r\n" +
                    "    <LogonTrigger>\r\n" +
                    "      <Enabled>true</Enabled>\r\n" +
                    "      <UserId>" + sidXml + "</UserId>\r\n" +
                    "      <Delay>PT5S</Delay>\r\n" +
                    "    </LogonTrigger>\r\n" +
                    "  </Triggers>\r\n" +
                    "  <Principals>\r\n" +
                    "    <Principal id=\"Author\">\r\n" +
                    "      <UserId>" + sidXml + "</UserId>\r\n" +
                    "      <LogonType>InteractiveToken</LogonType>\r\n" +
                    "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
                    "    </Principal>\r\n" +
                    "  </Principals>\r\n" +
                    "  <Settings>\r\n" +
                    "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                    "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                    "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                    "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                    "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                    "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                    "    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
                    "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                    "    <Enabled>true</Enabled>\r\n" +
                    "    <Hidden>false</Hidden>\r\n" +
                    "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                    "    <WakeToRun>false</WakeToRun>\r\n" +
                    "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                    "    <Priority>7</Priority>\r\n" +
                    "  </Settings>\r\n" +
                    "  <Actions Context=\"Author\">\r\n" +
                    "    <Exec>\r\n" +
                    "      <Command>" + cmd + "</Command>\r\n" +
                    "      <Arguments>--autostart</Arguments>\r\n" +
                    "    </Exec>\r\n" +
                    "  </Actions>\r\n" +
                    "</Task>\r\n";
                File.WriteAllText(xmlPath, xml, Encoding.Unicode);
                string o, e;
                int code = RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + xmlPath + "\" /F", out o, out e);
                if (code == 0) return true;
                error = "创建登录任务失败：" + FirstLine(e, o);
                return false;
            }
            catch (Exception ex)
            {
                error = "创建登录任务失败：" + ex.Message;
                return false;
            }
            finally
            {
                try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { }
            }
        }

        private static int RunSchtasks(string arguments, out string stdout, out string stderr)
        {
            stdout = "";
            stderr = "";
            try
            {
                var psi = new ProcessStartInfo("schtasks.exe", arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.Default,
                    StandardErrorEncoding = Encoding.Default,
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) { stderr = "无法启动 schtasks.exe"; return -1; }
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(15000))
                    {
                        try { p.Kill(); } catch { }
                        stderr = "schtasks.exe 超时";
                        return -1;
                    }
                    stdout = o;
                    stderr = e;
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                stderr = ex.Message;
                return -1;
            }
        }

        private static string FirstLine(string a, string b)
        {
            foreach (var s in new[] { a, b })
            {
                if (string.IsNullOrWhiteSpace(s)) continue;
                foreach (var line in s.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string t = line.Trim();
                    if (t.Length > 0) return t;
                }
            }
            return "未知错误";
        }
    }
}
