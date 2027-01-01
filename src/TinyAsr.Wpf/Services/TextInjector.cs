using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using TinyAsr.Wpf.Native;

namespace TinyAsr.Wpf.Services
{
    /// <summary>
    /// 文本注入队列（独立 STA 线程）：
    ///   keysym    —— SendInput Unicode 逐字直接打字，不碰剪贴板
    ///   paste     —— 临时写入剪贴板 + Ctrl+V，等目标窗口处理完（约 380 ms）后恢复原剪贴板文本
    ///   clipboard —— 只写入剪贴板，不发送按键
    /// </summary>
    public sealed class TextInjector : IDisposable
    {
        private readonly BlockingCollection<Action> _queue = new BlockingCollection<Action>();
        private readonly Thread _thread;
        private bool _disposed;

        /// <summary>注入完成后的反馈："typed" / "copied" / 错误说明（在注入线程触发）。</summary>
        public event Action<string> Feedback;

        public TextInjector()
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "tinyasr-injector" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        public void EnqueueText(string text, string method)
        {
            if (string.IsNullOrEmpty(text) || _disposed) return;
            try
            {
                _queue.Add(() =>
                {
                    try
                    {
                        if (method == "clipboard")
                        {
                            SetClipboardText(text.TrimEnd());
                            Raise("copied");
                        }
                        else if (method == "paste")
                        {
                            PasteViaClipboard(text);
                            Raise("typed");
                        }
                        else
                        {
                            SendUnicode(text);
                            Raise("typed");
                        }
                    }
                    catch (Exception ex)
                    {
                        Raise("输入失败：" + ex.Message);
                    }
                });
            }
            catch (InvalidOperationException) { }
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

        private void Raise(string message)
        {
            var h = Feedback;
            if (h != null) h(message);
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
                Win32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Win32.INPUT)));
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
                throw new InvalidOperationException("Ctrl+V 被系统拦截（错误码 " + err + "），目标窗口可能以更高权限运行");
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
