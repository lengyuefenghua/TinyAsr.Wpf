using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using TinyAsr.Wpf.Native;

namespace TinyAsr.Wpf.Services
{
    public enum InjectOutcome
    {
        Typed,
        Copied,
        PermissionDenied,
        Failed,
    }

    /// <summary>一次文本注入的结果（在注入线程触发，调用方自行切回 UI 线程）。</summary>
    public sealed class InjectFeedback
    {
        public InjectOutcome Outcome { get; set; }
        public string Message { get; set; } = "";
        public string Method { get; set; } = "";
        public string Text { get; set; } = "";
        /// <summary>对应的识别记录文本（不含自动追加的尾随空格）。</summary>
        public string RecordText { get; set; } = "";
    }

    /// <summary>
    /// 文本注入队列（独立 STA 线程）：
    ///   keysym    —— SendInput Unicode 逐字直接打字，不碰剪贴板
    ///   paste     —— 临时写入剪贴板 + Ctrl+V，等目标窗口处理完（约 380 ms）后恢复原剪贴板文本
    ///   clipboard —— 只写入剪贴板，不发送按键
    /// 粘贴与直接打字都会发送模拟按键；目标窗口以管理员身份运行而本程序是标准权限时，
    /// 会被 Windows UIPI 拦截，需要切换到管理员模式。
    /// </summary>
    public sealed class TextInjector : IDisposable
    {
        private const int ErrorAccessDenied = 5;
        private sealed class InjectPermissionException : Exception
        {
            public InjectPermissionException(string message) : base(message) { }
        }

        private readonly BlockingCollection<Action> _queue = new BlockingCollection<Action>();
        private readonly Thread _thread;
        private bool _disposed;

        /// <summary>注入完成后的反馈（成功 / 仅复制 / 需要管理员权限 / 其它失败）；在注入线程触发。</summary>
        public event Action<InjectFeedback> Feedback;

        public TextInjector()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "tinyasr-injector" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        public void EnqueueText(string text, string method, string recordText = null)
        {
            if (string.IsNullOrEmpty(text) || _disposed) return;
            try
            {
                _queue.Add(() =>
                {
                    string record = recordText ?? text;
                    try
                    {
                        if (method == "clipboard")
                        {
                            SetClipboardText(text.TrimEnd());
                            Raise(InjectOutcome.Copied, "", method, text, record);
                            return;
                        }
                        // 发送模拟按键前先看前台窗口是否提权：若目标是管理员窗口而本程序是标准权限，
                        // 直接给出“需要管理员权限”，不再写剪贴板 / 发无效按键。
                        string blockReason;
                        if (IsBlockedByElevation(out blockReason))
                        {
                            Raise(InjectOutcome.PermissionDenied, blockReason, method, text, record);
                            return;
                        }
                        if (method == "paste")
                        {
                            PasteViaClipboard(text);
                            Raise(InjectOutcome.Typed, "", method, text, record);
                        }
                        else
                        {
                            SendUnicode(text);
                            Raise(InjectOutcome.Typed, "", method, text, record);
                        }
                    }
                    catch (InjectPermissionException ex)
                    {
                        Raise(InjectOutcome.PermissionDenied, ex.Message, method, text, record);
                    }
                    catch (Exception ex)
                    {
                        Raise(InjectOutcome.Failed, "输入失败：" + ex.Message, method, text, record);
                    }
                });
            }
            catch (InvalidOperationException) { }
        }

        private static bool IsBlockedByElevation(out string reason)
        {
            reason = "";
            try
            {
                if (Win32.IsCurrentProcessElevated()) return false;
                IntPtr fg = Win32.GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;
                uint pid;
                Win32.GetWindowThreadProcessId(fg, out pid);
                if (pid == 0 || pid == (uint)Process.GetCurrentProcess().Id) return false;
                if (Win32.IsProcessElevated(pid))
                {
                    reason = "目标窗口以管理员身份运行，当前程序为标准权限";
                    return true;
                }
            }
            catch
            {
                // 查询失败时交给 SendInput 返回值兜底
            }
            return false;
        }

        /// <summary>长按空格判定为短按时，补发一个普通空格。</summary>
        public void EnqueueSpace()
        {
            if (_disposed) return;
            try { _queue.Add(() => SendUnicode(" ")); } catch (InvalidOperationException) { }
        }

        private void Loop()
        {
            foreach (var action in _queue.GetConsumingEnumerable())
            {
                action();
            }
        }

        /// <summary>在之前排队的注入任务全部完成后，于注入线程执行回调（用于收尾，如恢复隐藏的窗口）。</summary>
        public void EnqueueBarrier(Action callback)
        {
            if (_disposed || callback == null) return;
            try { _queue.Add(callback); } catch (InvalidOperationException) { }
        }

        private void Raise(InjectOutcome outcome, string message, string method, string text, string recordText)
        {
            var h = Feedback;
            if (h == null) return;
            try
            {
                h(new InjectFeedback
                {
                    Outcome = outcome,
                    Message = message ?? "",
                    Method = method ?? "",
                    Text = text ?? "",
                    RecordText = recordText ?? "",
                });
            }
            catch
            {
                // 订阅方异常不能带崩注入线程
            }
        }

        // ---------------- SendInput ----------------

        private static void SendUnicode(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            const int chunk = 160; // 每次最多 160 个字符 -> 320 个 INPUT
            int pos = 0;
            while (pos < text.Length)
            {
                int take = Math.Min(chunk, text.Length - pos);
                var inputs = new Win32.INPUT[take * 2];
                for (int i = 0; i < take; i++)
                {
                    ushort scan = text[pos + i];
                    inputs[i * 2] = MakeKey(0, scan, Win32.KEYEVENTF_UNICODE);
                    inputs[i * 2 + 1] = MakeKey(0, scan, Win32.KEYEVENTF_UNICODE | Win32.KEYEVENTF_KEYUP);
                }
                uint sent = Win32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Win32.INPUT)));
                if (sent != (uint)inputs.Length)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ErrorAccessDenied)
                        throw new InjectPermissionException("键盘输入被 Windows 拦截：目标窗口以管理员身份运行，需要管理员权限");
                    throw new InvalidOperationException("键盘输入发送失败（错误码 " + err + "）");
                }
                pos += take;
            }
        }

        private static Win32.INPUT MakeKey(ushort vk, ushort scan, uint flags)
        {
            return new Win32.INPUT
            {
                type = Win32.INPUT_KEYBOARD,
                u = new Win32.INPUTUNION
                {
                    ki = new Win32.KEYBDINPUT
                    {
                        wVk = vk,
                        wScan = scan,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero,
                    }
                }
            };
        }

        private static void SendCtrlV()
        {
            // 同时带上扫描码，兼容只读取扫描码的编辑器 / 游戏
            ushort ctrlScan = (ushort)(MapVirtualKey(0x11, 0) & 0xFF);
            ushort vScan = (ushort)(MapVirtualKey(0x56, 0) & 0xFF);
            var inputs = new[]
            {
                MakeKey(0x11, ctrlScan, 0),
                MakeKey(0x56, vScan, 0),
                MakeKey(0x56, vScan, Win32.KEYEVENTF_KEYUP),
                MakeKey(0x11, ctrlScan, Win32.KEYEVENTF_KEYUP),
            };
            uint sent = Win32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Win32.INPUT)));
            if (sent != inputs.Length)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == ErrorAccessDenied)
                    throw new InjectPermissionException("Ctrl+V 被 Windows 拦截：目标窗口以管理员身份运行，需要管理员权限");
                throw new InvalidOperationException("Ctrl+V 发送失败（错误码 " + err + "）");
            }
        }

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        // ---------------- 剪贴板（必须在 STA 线程） ----------------

        // 剪贴板经常被输入法 / 浏览器 / 剪贴板历史短暂占用（CLIPBRD_E_CANT_OPEN），
        // 原来只重试 6×20ms，遇到慢一点的占用就直接“输入失败”，表现为文字没有进编辑框。
        private const int ClipboardRetryTimes = 24;
        private const int ClipboardRetryDelayMs = 25;

        private static void PasteViaClipboard(string text)
        {
            string prev = TryGetClipboardText();
            SetClipboardText(text);
            Thread.Sleep(30);
            SendCtrlV();
            // 目标程序可能正忙（刚结束识别 / 界面卡顿），Ctrl+V 消息排队超过 55ms 才处理；
            // 过早恢复剪贴板会让它粘贴到旧内容或空内容，所以等约 380ms 再恢复。
            Thread.Sleep(380);
            if (prev == null || string.Equals(prev, text, StringComparison.Ordinal)) return;
            try
            {
                // 只有剪贴板里仍是我们写入的文本时才恢复，避免覆盖用户期间新复制的内容
                string current = TryGetClipboardText();
                if (current == null || !string.Equals(current, text, StringComparison.Ordinal)) return;
                if (!TrySetClipboardText(prev, 10))
                {
                    // 恢复失败不影响已经粘贴成功的文本；剪贴板里保留本次识别结果
                }
            }
            catch
            {
                // 忽略恢复失败
            }
        }

        private static string TryGetClipboardText()
        {
            for (int i = 0; i < ClipboardRetryTimes; i++)
            {
                try
                {
                    if (System.Windows.Clipboard.ContainsText()) return System.Windows.Clipboard.GetText();
                    return null;
                }
                catch (COMException)
                {
                    Thread.Sleep(ClipboardRetryDelayMs);
                }
                catch (ExternalException)
                {
                    Thread.Sleep(ClipboardRetryDelayMs);
                }
                catch
                {
                    return null;
                }
            }
            return null;
        }

        private static bool TrySetClipboardText(string text, int retryTimes)
        {
            for (int i = 0; i < retryTimes; i++)
            {
                try
                {
                    if (string.IsNullOrEmpty(text))
                    {
                        System.Windows.Clipboard.Clear();
                    }
                    else
                    {
                        System.Windows.Clipboard.SetDataObject(text, true);
                    }
                    return true;
                }
                catch (Exception)
                {
                    Thread.Sleep(ClipboardRetryDelayMs);
                }
            }
            return false;
        }

        private static void SetClipboardText(string text)
        {
            if (!TrySetClipboardText(text, ClipboardRetryTimes))
            {
                throw new InvalidOperationException("剪贴板被其他程序占用，未能写入识别结果");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _queue.CompleteAdding(); } catch { }
        }
    }
}
