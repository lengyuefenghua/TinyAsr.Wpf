using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace TinyAsr.Updater
{
    internal sealed class UpdateArguments
    {
        public string ZipPath = "";
        public string TargetDir = "";
        public string ExpectedVersion = "";
        public string ExpectedSha256 = "";
        public int WaitPid;
        public bool OriginalAdmin;
        public bool ElevatedAttempt;
        public bool NoRelaunch;

        public static UpdateArguments Parse(string[] args)
        {
            var o = new UpdateArguments();
            if (args == null) throw new ArgumentException("缺少更新参数");
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                switch (a.ToLowerInvariant())
                {
                    case "--zip": o.ZipPath = Next(args, ref i, a); break;
                    case "--target": o.TargetDir = Next(args, ref i, a); break;
                    case "--version": o.ExpectedVersion = Next(args, ref i, a); break;
                    case "--sha256": o.ExpectedSha256 = Next(args, ref i, a); break;
                    case "--pid":
                        int pid;
                        if (!int.TryParse(Next(args, ref i, a), out pid) || pid < 0) throw new ArgumentException("--pid 无效");
                        o.WaitPid = pid;
                        break;
                    case "--original-admin": o.OriginalAdmin = IsTrue(Next(args, ref i, a)); break;
                    case "--elevated-attempt": o.ElevatedAttempt = true; break;
                    case "--no-relaunch": o.NoRelaunch = true; break;
                    default: throw new ArgumentException("未知参数：" + a);
                }
            }
            if (string.IsNullOrWhiteSpace(o.ZipPath)) throw new ArgumentException("缺少 --zip");
            if (string.IsNullOrWhiteSpace(o.TargetDir)) throw new ArgumentException("缺少 --target");
            return o;
        }

        private static string Next(string[] args, ref int i, string name)
        {
            i++;
            if (i >= args.Length) throw new ArgumentException(name + " 缺少参数值");
            return args[i] ?? "";
        }

        private static bool IsTrue(string value)
        {
            string s = (value ?? "").Trim().ToLowerInvariant();
            return s == "1" || s == "true" || s == "yes" || s == "on";
        }
    }

    internal static class UpdateLog
    {
        public static string FilePath
        {
            get
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(local, "TinyAsrWpf", "update.log");
            }
        }

        public static void Write(string message)
        {
            try
            {
                string path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                try
                {
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 256 * 1024) File.Delete(path);
                }
                catch { }
                File.AppendAllText(path,
                    "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + (message ?? "") + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch { }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            UpdateArguments opt;
            try { opt = UpdateArguments.Parse(args); }
            catch (Exception ex)
            {
                ShowError("更新参数不正确：" + ex.Message);
                return 2;
            }

            Action<string> log = UpdateLog.Write;
            try
            {
                log("==== 更新器启动 pid=" + Process.GetCurrentProcess().Id + " ====");
                if (!opt.ElevatedAttempt && opt.WaitPid > 0)
                {
                    if (!WaitForProcessExit(opt.WaitPid, 30000, log))
                    {
                        log("等待主程序退出超时，放弃更新");
                        ShowError("更新失败：等待主程序退出超时，未修改任何文件。\n\n日志：" + UpdateLog.FilePath);
                        return 1;
                    }
                }

                string targetDir = UpdateApplier.NormalizeDirectory(opt.TargetDir);
                string exePath = Path.Combine(targetDir, UpdateApplier.MainExeName);
                if (!Directory.Exists(targetDir))
                {
                    FailAndRelaunch(opt, targetDir, "程序目录不存在：" + targetDir, log, UpdateApplier.IsAdministrator());
                    return 1;
                }

                bool isAdmin = UpdateApplier.IsAdministrator();
                bool canWrite = UpdateApplier.CanWriteDirectory(targetDir);
                if (!canWrite)
                {
                    if (!isAdmin && !opt.ElevatedAttempt)
                    {
                        log("程序目录不可写，请求以管理员身份运行更新器");
                        try
                        {
                            string self = Process.GetCurrentProcess().MainModule.FileName;
                            var psi = new ProcessStartInfo
                            {
                                FileName = self,
                                Arguments = JoinArgs(args) + " --elevated-attempt",
                                UseShellExecute = true,
                                Verb = "runas",
                            };
                            Process.Start(psi);
                            log("已请求提权，父更新器退出");
                            return 0;
                        }
                        catch (Exception ex)
                        {
                            log("提权被取消或失败：" + ex.Message);
                            ShowError("更新需要管理员权限（程序目录不可写）。\n\n未进行任何修改，将继续使用当前版本。\n\n日志：" + UpdateLog.FilePath);
                            Relaunch(exePath, targetDir, opt.OriginalAdmin, false, log);
                            return 1;
                        }
                    }
                    FailAndRelaunch(opt, targetDir, "无法写入程序目录：" + targetDir + (isAdmin ? "" : "（需要管理员权限）"), log, isAdmin);
                    return 1;
                }

                log("目标目录：" + targetDir + "；原始管理员权限=" + opt.OriginalAdmin + "；当前管理员=" + isAdmin);
                var result = UpdateApplier.Apply(opt.ZipPath, targetDir, opt.ExpectedVersion, opt.ExpectedSha256, log);
                if (result.Success)
                {
                    if (opt.NoRelaunch)
                    {
                        log("更新成功（--no-relaunch 跳过启动主程序）");
                        return 0;
                    }
                    log("更新成功，启动新版本");
                    bool started = Relaunch(exePath, targetDir, opt.OriginalAdmin, isAdmin, log);
                    if (!started)
                    {
                        ShowError("更新已完成，但无法自动启动新版本，请手动运行：\n" + exePath);
                        return 1;
                    }
                    return 0;
                }

                log("更新失败：" + result.Error + "；已回滚=" + result.RolledBack);
                ShowError("更新失败：" + result.Error
                    + (result.RolledBack ? "\n\n已恢复原来的文件，将继续使用当前版本。" : "\n\n部分文件可能未恢复，请查看日志并手动重新解压完整包。")
                    + "\n\n日志：" + UpdateLog.FilePath);
                if (!opt.NoRelaunch) Relaunch(exePath, targetDir, opt.OriginalAdmin, isAdmin, log);
                return 1;
            }
            catch (Exception ex)
            {
                log("更新器异常：" + ex);
                ShowError("更新器发生错误：" + ex.Message + "\n\n日志：" + UpdateLog.FilePath);
                try
                {
                    if (!opt.NoRelaunch && !string.IsNullOrWhiteSpace(opt.TargetDir))
                    {
                        string targetDir = UpdateApplier.NormalizeDirectory(opt.TargetDir);
                        Relaunch(Path.Combine(targetDir, UpdateApplier.MainExeName), targetDir, opt.OriginalAdmin, UpdateApplier.IsAdministrator(), log);
                    }
                }
                catch { }
                return 1;
            }
        }

        private static void FailAndRelaunch(UpdateArguments opt, string targetDir, string message, Action<string> log, bool isAdmin)
        {
            log(message);
            ShowError("更新失败：" + message + "\n\n将继续使用当前版本。\n\n日志：" + UpdateLog.FilePath);
            if (!opt.NoRelaunch) Relaunch(Path.Combine(targetDir, UpdateApplier.MainExeName), targetDir, opt.OriginalAdmin, isAdmin, log);
        }

        private static bool WaitForProcessExit(int pid, int timeoutMs, Action<string> log)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    if (!p.HasExited)
                    {
                        log("等待主程序退出（PID " + pid + "）");
                        if (!p.WaitForExit(timeoutMs))
                        {
                            log("等待主程序退出超时（" + timeoutMs + " ms）");
                            return false;
                        }
                    }
                    return true;
                }
            }
            catch (ArgumentException)
            {
                return true; // 进程已经退出
            }
            catch (Exception ex)
            {
                log("等待主程序退出时发生异常（继续尝试）：" + ex.Message);
                return true;
            }
        }

        private static bool Relaunch(string exePath, string targetDir, bool originalAdmin, bool currentAdmin, Action<string> log)
        {
            try
            {
                if (!File.Exists(exePath))
                {
                    log("无法重启：找不到 " + exePath);
                    return false;
                }
                // 原来主程序是标准权限、更新器为写受保护目录临时提权：通过资源管理器以标准权限重新启动
                if (currentAdmin && !originalAdmin)
                {
                    log("以标准权限重新启动主程序（资源管理器）");
                    try
                    {
                        var viaExplorer = new ProcessStartInfo
                        {
                            FileName = "explorer.exe",
                            Arguments = "\"" + exePath + "\"",
                            UseShellExecute = true,
                        };
                        Process.Start(viaExplorer);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        log("通过资源管理器启动失败，改为直接启动：" + ex.Message);
                    }
                }
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = targetDir,
                    UseShellExecute = true,
                };
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                log("启动主程序失败：" + ex.Message);
                return false;
            }
        }

        private static string JoinArgs(string[] args)
        {
            var sb = new StringBuilder();
            if (args == null) return "";
            for (int i = 0; i < args.Length; i++)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(QuoteArg(args[i]));
            }
            return sb.ToString();
        }

        private static string QuoteArg(string arg)
        {
            string a = arg ?? "";
            if (a.Length == 0) return "\"\"";
            if (a.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return a;
            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < a.Length; i++)
            {
                char c = a[i];
                if (c == '\\') { backslashes++; continue; }
                if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                    continue;
                }
                if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
                sb.Append(c);
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        private static void ShowError(string message)
        {
            try
            {
                MessageBox.Show(message, "随声听写 · 更新", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }
    }
}
