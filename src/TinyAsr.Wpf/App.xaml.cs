using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using TinyAsr.Wpf.Models;
using TinyAsr.Wpf.Services;

namespace TinyAsr.Wpf
{
    public partial class App : Application
    {
        private const string MutexName = "TinyAsr.Wpf.SingleInstance";
        private Mutex _mutex;
        private bool _ownsMutex;
        private DispatcherTimer _cleanupTimer;

        // 给任务栏 / 任务管理器一个稳定的应用身份
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

        /// <summary>本次启动是否来自开机自启 / --minimized（收进托盘，不弹主窗口）。</summary>
        public static bool StartMinimized { get; private set; }

        /// <summary>本次启动时自动请求管理员权限被用户取消（继续以标准权限运行）。</summary>
        public static bool ElevationDeclined { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try { SetCurrentProcessExplicitAppUserModelID("SuishengTingxie.Desktop"); } catch { }

            string[] args = e.Args ?? new string[0];
            StartMinimized = HasArg(args, "--autostart") || HasArg(args, "--minimized");
            ElevationDeclined = false;
            bool noElevate = HasArg(args, "--no-elevate");

            bool created;
            try
            {
                _mutex = new Mutex(true, MutexName, out created);
                _ownsMutex = created;
            }
            catch (UnauthorizedAccessException)
            {
                // 已有一个管理员实例在运行（高完整性进程创建的互斥量普通进程无权打开）
                created = false;
            }

            if (!created)
            {
                MessageBox.Show("随声听写 已经在运行，请在系统托盘查看。", "随声听写",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            AppSettings settings = null;
            try { settings = AppSettings.Load(); } catch { }
            if (!noElevate && settings != null && settings.RunAsAdmin && !StartupService.IsAdministrator())
            {
                // 释放互斥量后以管理员身份重新启动自己（会弹一次 UAC）；如果用户取消，则继续以标准权限运行
                ReleaseOwnedMutex();
                if (TryStartElevated(args))
                {
                    Shutdown();
                    return;
                }
                ElevationDeclined = true;
                if (!ReacquireMutex())
                {
                    MessageBox.Show("随声听写 已经在运行，请在系统托盘查看。", "随声听写",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    Shutdown();
                    return;
                }
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;

            // 自动更新完成后清理上一次更新留下的临时更新器/工作目录与下载缓存；
            // 刚重启时更新器进程可能还没完全退出，2 秒后再补一次清理。
            try { UpdateChecker.CleanupStaleArtifacts(); } catch { }
            try
            {
                _cleanupTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                _cleanupTimer.Tick += (s, tickArgs) =>
                {
                    try { _cleanupTimer.Stop(); } catch { }
                    try { UpdateChecker.CleanupStaleArtifacts(); } catch { }
                };
                _cleanupTimer.Start();
            }
            catch { }

            try
            {
                var window = new MainWindow();
                MainWindow = window;
                if (StartMinimized)
                {
                    // 自启动：完成加载与初始化后收进托盘，不弹主窗口
                    window.ShowInTaskbar = false;
                    window.Show();
                    window.Hide();
                    window.ShowInTaskbar = true;
                }
                else
                {
                    window.Show();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("启动失败：\n" + ex.Message, "随声听写", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
            }
        }

        /// <summary>
        /// 以管理员身份重新启动一个新实例。成功后调用方应退出当前实例；失败（用户取消 UAC 等）时恢复互斥量并返回 false。
        /// </summary>
        public bool RelaunchElevated(string[] args)
        {
            ReleaseOwnedMutex();
            if (TryStartElevated(args ?? new string[0])) return true;
            ReacquireMutex();
            return false;
        }
        // 备注：重新获取失败（极端的并发启动）时仍返回 false，由调用方决定是否继续

        private static bool TryStartElevated(string[] args)
        {
            try
            {
                string exe = StartupService.CurrentExePath;
                if (string.IsNullOrEmpty(exe)) return false;
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = JoinArgs(args),
                    UseShellExecute = true,
                    Verb = "runas",
                };
                try { psi.WorkingDirectory = Path.GetDirectoryName(exe) ?? ""; } catch { }
                Process.Start(psi);
                return true;
            }
            catch
            {
                // 用户在 UAC 对话框点了「否」或系统禁止提权
                return false;
            }
        }

        private static string JoinArgs(string[] args)
        {
            if (args == null || args.Length == 0) return "";
            var sb = new StringBuilder();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                if (sb.Length > 0) sb.Append(' ');
                if (a.Length == 0) { sb.Append("\"\""); continue; }
                if (a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) { sb.Append(a); continue; }
                sb.Append('"').Append(a.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
            }
            return sb.ToString();
        }

        private static bool HasArg(string[] args, string name)
        {
            if (args == null) return false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private void ReleaseOwnedMutex()
        {
            if (_mutex == null || !_ownsMutex) return;
            try { _mutex.ReleaseMutex(); } catch { }
            try { _mutex.Dispose(); } catch { }
            _mutex = null;
            _ownsMutex = false;
        }

        private bool ReacquireMutex()
        {
            try
            {
                bool created;
                _mutex = new Mutex(true, MutexName, out created);
                _ownsMutex = created;
                return created;
            }
            catch
            {
                _mutex = null;
                _ownsMutex = false;
                return false;
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            // 界面线程未处理异常：提示后继续运行，避免听写过程中被意外带崩
            e.Handled = true;
            try
            {
                var mw = MainWindow as TinyAsr.Wpf.MainWindow;
                if (mw != null) mw.ShowError("发生错误：" + e.Exception.Message);
            }
            catch { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { if (_cleanupTimer != null) _cleanupTimer.Stop(); } catch { }
            ReleaseOwnedMutex();
            base.OnExit(e);
        }
    }
}
