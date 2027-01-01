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
    ///   paste     —— 临时写入剪贴板 + Ctrl+V，约 50 ms 后恢复原剪贴板文本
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
            var inputs = new[]
            {
                MakeKey(0x11, 0, 0),
                MakeKey(0x56, 0, 0),
                MakeKey(0x56, 0, Win32.KEYEVENTF_KEYUP),
                MakeKey(0x11, 0, Win32.KEYEVENTF_KEYUP),
            };
            Win32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Win32.INPUT)));
        }

        // ---------------- 剪贴板（必须在 STA 线程） ----------------

        private static void PasteViaClipboard(string text)
        {
            string prev = TryGetClipboardText();
            SetClipboardText(text);
            Thread.Sleep(18);
            SendCtrlV();
            Thread.Sleep(55);
            if (prev != null)
            {
                try { SetClipboardText(prev); } catch { }
            }
        }

        private static string TryGetClipboardText()
        {
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    if (System.Windows.Clipboard.ContainsText()) return System.Windows.Clipboard.GetText();
                    return null;
                }
                catch (COMException)
                {
                    Thread.Sleep(15);
                }
                catch
                {
                    return null;
                }
            }
            return null;
        }

        private static void SetClipboardText(string text)
        {
            Exception last = null;
            for (int i = 0; i < 6; i++)
            {
                try
                {
                    if (string.IsNullOrEmpty(text)) System.Windows.Clipboard.Clear();
                    else System.Windows.Clipboard.SetText(text);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    Thread.Sleep(20);
                }
            }
            if (last != null) throw last;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _queue.CompleteAdding(); } catch { }
        }
    }
}
