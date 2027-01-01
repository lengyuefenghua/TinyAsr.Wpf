using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using TinyAsr.Wpf.Native;

namespace TinyAsr.Wpf.Services
{
    public enum TriggerSignal
    {
        Start,
        Stop,
        Cancel,
        ShortSpace,
    }

    /// <summary>
    /// 全局触发：低级键盘钩子 WH_KEYBOARD_LL + 独立管理线程。
    ///
    /// 触发键（四选一预设 + 自定义）：
    ///   rctrl / ralt —— 按住开始，松开结束；触发键本身（仅右 Ctrl / 右 Alt）被吞掉，不会传给目标程序，
    ///                   避免右 Alt 弹出浏览器菜单 / 触发 AltGr 等快捷键冲突；期间按其它键或点鼠标视为组合键取消
    ///   menu         —— 按住菜单键（VK_APPS），按键被吞掉，不会弹出右键菜单
    ///   space        —— 按下即吞掉；到达阈值开始录音，未到阈值松开则补发一个普通空格
    ///   custom       —— 自定义按键（CustomVk）：按住开始、松开结束，该键被吞掉；
    ///                   允许非字符键盘键（F1–F24、Insert / Home / End / PageUp / PageDown / Pause / ScrollLock /
    ///                   CapsLock、左 Ctrl / 左 Alt / 左 Shift / 右 Shift），以及鼠标侧键（XButton1 后退 / XButton2 前进）
    ///                   与中键（VK_MBUTTON = 0x04、VK_XBUTTON1 = 0x05、VK_XBUTTON2 = 0x06 作为虚拟键码标识），
    ///                   避免占用正常打字按键。鼠标键通过 WH_MOUSE_LL 低级鼠标钩子捕获与拦截。
    ///   BeginCapture() 进入按键捕获模式：键盘钩子吞掉所有按键，鼠标钩子只吞掉侧键/中键（左/右键与滚轮保持正常，
    ///   方便仍能点击界面按钮），把按下的虚拟键码通过 KeyCaptured 事件发出（Esc = 取消），
    ///   直到调用 CancelCapture() 为止；用于设置页“按下新按键…”。
    ///
    /// 规则：Esc 在录音中按下 → 取消（并吞掉）。
    /// 鼠标触发键（自定义侧键 / 中键）按住期间允许左键点击：可以把光标点进目标编辑框再继续说，
    /// 不会被当作组合键取消；其它键盘按键、右键 / 其它鼠标键仍取消。
    /// 注意：被钩子吞掉的触发键不会更新 GetAsyncKeyState（系统收不到该键），
    /// 所以松开判定完全依赖钩子事件，并用 _triggerHeld 区分“自动重复”和“新一次按下”。
    /// </summary>
    public sealed class TriggerService : IDisposable
    {
        public const int VkSpace = 0x20;
        public const int VkMenu = 0x5D;
        public const int VkEscape = 0x1B;
        public const int VkRControl = 0xA3;
        public const int VkRMenu = 0xA5;
        // 鼠标按键使用系统虚拟键码作为自定义触发键标识（由 WH_MOUSE_LL 钩子捕获）
        public const int VkMButton = 0x04;   // 鼠标中键（滚轮按下）
        public const int VkXButton1 = 0x05;  // 鼠标侧键 1（后退）
        public const int VkXButton2 = 0x06;  // 鼠标侧键 2（前进）

        public event Action<TriggerSignal> Signaled;
        public event Action<string> Failed;
        /// <summary>按键捕获模式下捕获到的虚拟键码（Esc = VkEscape，由 UI 决定取消或提示不支持）。</summary>
        public event Action<int> KeyCaptured;

        private volatile string _trigger = "rctrl";
        private volatile int _customVk;
        private volatile int _thresholdMs = 350;
        private volatile bool _sessionActive;
        private volatile bool _disposed;
        private volatile bool _resetRequested;
        private volatile bool _capturing;
        private volatile int _captureVk;
        private string _activeTrigger = "rctrl";
        private int _activeVk = VkRControl;

        public string TriggerKey
        {
            get { return _trigger; }
            set { _trigger = Normalize(value); }
        }

        /// <summary>自定义触发键的虚拟键码（仅 TriggerKey == "custom" 时生效）；非允许按键会被置 0。</summary>
        public int CustomVk
        {
            get { return _customVk; }
            set { _customVk = IsCustomKeyAllowed(value) ? value : 0; }
        }

        public int SpaceThresholdMs
        {
            get { return _thresholdMs; }
            set { _thresholdMs = Math.Max(150, Math.Min(1500, value)); }
        }

        public string LastError { get; private set; }

        // ---------------- 钩子 ----------------
        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private const int WH_KEYBOARD_LL = 13;
        private const int WH_MOUSE_LL = 14;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;
        private const uint WM_QUIT = 0x0012;
        private const uint LLKHF_INJECTED = 0x10;
        private const uint LLMHF_INJECTED = 0x01;

        private struct KeyEvt
        {
            public uint Vk;
            public bool Down;
            public bool Up;
        }

        private enum Phase
        {
            Idle,
            Active,            // 修饰键触发中（rctrl / ralt / menu）
            ChordCancelled,    // 已按组合键取消，等待触发键松开
            SpaceHeld,         // 空格按下但未到阈值
            SpaceRecording,    // 空格长按已开始录音
            SpaceConsumed,     // 未到阈值时按了其它键：已补发空格，等待空格松开
        }

        private readonly ConcurrentQueue<KeyEvt> _events = new ConcurrentQueue<KeyEvt>();
        // 仅用于自动化 UI 测试：默认忽略 SendInput 产生的注入按键，设置该环境变量后放行
        private readonly bool _acceptInjected = Environment.GetEnvironmentVariable("SUISHENG_TEST_INJECTED") == "1";
        private readonly LowLevelKeyboardProc _proc;
        private readonly LowLevelKeyboardProc _mouseProc;
        private Thread _hookThread;
        private Thread _managerThread;
        private uint _hookThreadId;
        private IntPtr _hook = IntPtr.Zero;
        private IntPtr _mouseHook = IntPtr.Zero;
        private readonly ManualResetEventSlim _hookReady = new ManualResetEventSlim(false);
        private Phase _phase = Phase.Idle;
        private bool _triggerHeld; // 逻辑按住状态：由钩子的 down / up 事件维护（被吞掉的键查不到系统按键状态）
        private int _lastTriggerDownTick;
        private readonly Stopwatch _spaceWatch = new Stopwatch();
        private bool _started;

        public TriggerService()
        {
            _proc = HookProc;
            _mouseProc = HookProcMouse;
        }

        public static string Normalize(string value)
        {
            switch (value)
            {
                case "ralt":
                case "menu":
                case "space":
                case "custom":
                    return value;
                default:
                    return "rctrl";
            }
        }

        /// <summary>是否为可用作自定义触发键的鼠标按键（中键 / 侧键 1 / 侧键 2）。</summary>
        public static bool IsMouseKey(int vk)
        {
            return vk == VkMButton || vk == VkXButton1 || vk == VkXButton2;
        }

        /// <summary>自定义触发键允许的按键：只接受非字符键盘键与鼠标侧键/中键，避免占用正常打字 / 系统快捷键。</summary>
        public static bool IsCustomKeyAllowed(int vk)
        {
            if (vk >= 0x70 && vk <= 0x87) return true; // F1–F24
            switch (vk)
            {
                case VkMButton:   // 鼠标中键
                case VkXButton1:  // 鼠标侧键 1（后退）
                case VkXButton2:  // 鼠标侧键 2（前进）
                case 0x2D: // Insert
                case 0x24: // Home
                case 0x23: // End
                case 0x21: // PageUp
                case 0x22: // PageDown
                case 0x13: // Pause
                case 0x91: // ScrollLock
                case 0x14: // CapsLock
                case 0xA2: // 左 Ctrl
                case 0xA4: // 左 Alt
                case 0xA0: // 左 Shift
                case 0xA1: // 右 Shift
                    return true;
                default:
                    return false;
            }
        }

        public static string KeyDisplayName(int vk)
        {
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            switch (vk)
            {
                case VkMButton: return "鼠标中键";
                case VkXButton1: return "鼠标侧键 后退";
                case VkXButton2: return "鼠标侧键 前进";
                case 0x2D: return "Insert";
                case 0x24: return "Home";
                case 0x23: return "End";
                case 0x21: return "PageUp";
                case 0x22: return "PageDown";
                case 0x13: return "Pause";
                case 0x91: return "ScrollLock";
                case 0x14: return "CapsLock";
                case 0xA2: return "左 Ctrl";
                case 0xA4: return "左 Alt";
                case 0xA0: return "左 Shift";
                case 0xA1: return "右 Shift";
                default: return vk > 0 ? "VK 0x" + vk.ToString("X2") : "未设置";
            }
        }

        /// <summary>进入按键捕获模式：吞掉所有按键，把 keydown 的虚拟键码通过 KeyCaptured 发出（Esc 也会发出，由 UI 判断取消）。</summary>
        public void BeginCapture()
        {
            Reset();
            _captureVk = 0;
            _capturing = true;
        }

        public void CancelCapture()
        {
            _capturing = false;
            _captureVk = 0;
        }

        public bool IsCapturing { get { return _capturing; } }

        public void Start()
        {
            if (_started || _disposed) return;
            _started = true;
            _hookThread = new Thread(HookThread) { IsBackground = true, Name = "tinyasr-keyhook" };
            _hookThread.Start();
            _hookReady.Wait(1500);
            _managerThread = new Thread(ManagerLoop) { IsBackground = true, Name = "tinyasr-trigger" };
            _managerThread.Start();
        }

        private void HookThread()
        {
            _hookThreadId = GetCurrentThreadId();
            IntPtr hMod = GetModuleHandle(null);
            _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, hMod, 0);
            if (_hook == IntPtr.Zero)
            {
                LastError = "安装全局键盘钩子失败（错误码 " + Marshal.GetLastWin32Error() + "）";
                _hookReady.Set();
                var f = Failed;
                if (f != null) f(LastError);
                return;
            }
            // 低级鼠标钩子：仅用于自定义鼠标触发键（侧键/中键）与按键捕获；安装失败不影响键盘触发
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, hMod, 0);
            _hookReady.Set();

            MSG msg;
            while (!_disposed && GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            if (_mouseHook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }

        /// <summary>低级鼠标钩子：捕获模式下捕获侧键/中键；自定义触发键为鼠标键时拦截其按下/抬起并转发给状态机。</summary>
        private IntPtr HookProcMouse(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    var m = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                    if ((m.flags & LLMHF_INJECTED) == 0 || _acceptInjected)
                    {
                        int msg = wParam.ToInt32();
                        int vk = 0;
                        bool down = false;
                        bool up = false;
                        if (msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP)
                        {
                            int which = (int)((m.mouseData >> 16) & 0xFFFF);
                            if (which == 1) vk = VkXButton1;
                            else if (which == 2) vk = VkXButton2;
                            down = msg == WM_XBUTTONDOWN;
                            up = msg == WM_XBUTTONUP;
                        }
                        else if (msg == WM_MBUTTONDOWN || msg == WM_MBUTTONUP)
                        {
                            vk = VkMButton;
                            down = msg == WM_MBUTTONDOWN;
                            up = msg == WM_MBUTTONUP;
                        }

                        if (vk != 0 && (down || up))
                        {
                            // 捕获模式：只拦截侧键/中键（左/右键与滚轮照常传给界面，仍可点击按钮或按 Esc 取消）
                            if (_capturing)
                            {
                                if (down) _captureVk = vk;
                                return (IntPtr)1;
                            }
                            string trig = _trigger;
                            if (trig == "custom" && _customVk == vk)
                            {
                                _events.Enqueue(new KeyEvt { Vk = (uint)vk, Down = down, Up = up });
                                return (IntPtr)1;
                            }
                        }
                    }
                }
                catch
                {
                    // 钩子回调里不能抛异常
                }
            }
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    var k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                    if ((k.flags & LLKHF_INJECTED) == 0 || _acceptInjected)
                    {
                        int m = wParam.ToInt32();
                        bool down = m == WM_KEYDOWN || m == WM_SYSKEYDOWN;
                        bool up = m == WM_KEYUP || m == WM_SYSKEYUP;
                        if (down || up)
                        {
                            uint vk = k.vkCode;

                            // 按键捕获模式：吞掉所有按键，只记录按下（含自动重复）的虚拟键码，由管理线程发给 UI
                            if (_capturing)
                            {
                                if (down) _captureVk = (int)vk;
                                return (IntPtr)1;
                            }

                            string trig = _trigger;

                            // 自定义触发键：吞掉按下 / 抬起 / 自动重复，按住说话、松开结束
                            if (trig == "custom" && _customVk > 0 && vk == (uint)_customVk)
                            {
                                _events.Enqueue(new KeyEvt { Vk = vk, Down = down, Up = up });
                                return (IntPtr)1;
                            }

                            // 长按空格模式：吞掉所有空格按下/抬起/重复，由管理线程决定“补发空格”还是“开始录音”
                            if (trig == "space" && vk == VkSpace)
                            {
                                _events.Enqueue(new KeyEvt { Vk = vk, Down = down, Up = up });
                                return (IntPtr)1;
                            }

                            // 右 Ctrl / 右 Alt 触发键：吞掉按下 / 抬起 / 自动重复，不传给目标窗口。
                            // 否则右 Alt 会让浏览器激活菜单栏或产生 AltGr 字符，随后的 Ctrl+V 就落不到输入框里。
                            if ((trig == "ralt" && vk == VkRMenu) || (trig == "rctrl" && vk == VkRControl))
                            {
                                _events.Enqueue(new KeyEvt { Vk = vk, Down = down, Up = up });
                                return (IntPtr)1;
                            }

                            // 菜单键模式：吞掉菜单键，避免目标程序弹出右键菜单
                            if (trig == "menu" && vk == VkMenu)
                            {
                                _events.Enqueue(new KeyEvt { Vk = vk, Down = down, Up = up });
                                return (IntPtr)1;
                            }

                            // 录音中按 Esc：取消并吞掉
                            if (vk == VkEscape && down && _sessionActive)
                            {
                                _events.Enqueue(new KeyEvt { Vk = vk, Down = true, Up = false });
                                return (IntPtr)1;
                            }

                            _events.Enqueue(new KeyEvt { Vk = vk, Down = down, Up = up });
                        }
                    }
                }
                catch
                {
                    // 钩子回调里不能抛异常
                }
            }
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        // ---------------- 管理线程 ----------------

        private void ManagerLoop()
        {
            while (!_disposed)
            {
                if (_capturing)
                {
                    // 捕获模式：保持拦截所有按键，逐个把按下的键码交给 UI（UI 选择完会调用 CancelCapture）
                    int cvk = _captureVk;
                    if (cvk != 0)
                    {
                        _captureVk = 0;
                        var captured = KeyCaptured;
                        if (captured != null)
                        {
                            try { captured(cvk); } catch { }
                        }
                    }
                    Thread.Sleep(8);
                    continue;
                }
                KeyEvt e;
                while (_events.TryDequeue(out e))
                {
                    try { HandleKey(e); } catch { }
                }
                try { Tick(); } catch { }
                Thread.Sleep(8);
            }
        }

        private int VkFor(string trigger)
        {
            switch (trigger)
            {
                case "ralt": return VkRMenu;
                case "menu": return VkMenu;
                case "space": return VkSpace;
                case "custom": return _customVk;
                default: return VkRControl;
            }
        }

        private void Emit(TriggerSignal signal)
        {
            var h = Signaled;
            if (h != null) h(signal);
        }

        private void HandleKey(KeyEvt e)
        {
            if (_resetRequested)
            {
                bool wasActive = _sessionActive;
                _resetRequested = false;
                _phase = Phase.Idle;
                _sessionActive = false;
                _triggerHeld = false;
                if (wasActive) Emit(TriggerSignal.Cancel);
            }

            string trig = _trigger;
            int trigVk = VkFor(trig);

            if (trig == "space")
            {
                if (e.Vk == VkSpace)
                {
                    if (e.Down)
                    {
                        bool repeat = _triggerHeld && unchecked(Environment.TickCount - _lastTriggerDownTick) <= 1300;
                        _lastTriggerDownTick = Environment.TickCount;
                        _triggerHeld = true;
                        if (!repeat)
                        {
                            if (_phase != Phase.Idle && _phase != Phase.ChordCancelled)
                            {
                                if (_phase == Phase.SpaceRecording)
                                {
                                    _sessionActive = false;
                                    Emit(TriggerSignal.Cancel);
                                }
                                _phase = Phase.Idle;
                                _sessionActive = false;
                            }
                            _activeTrigger = trig;
                            _activeVk = VkSpace;
                            _phase = Phase.SpaceHeld;
                            _spaceWatch.Restart();
                        }
                        return; // 自动重复忽略
                    }
                    if (e.Up)
                    {
                        _triggerHeld = false;
                        if (_phase == Phase.SpaceHeld)
                        {
                            _phase = Phase.Idle;
                            _sessionActive = false;
                            Emit(TriggerSignal.ShortSpace);
                        }
                        else if (_phase == Phase.SpaceRecording)
                        {
                            _phase = Phase.Idle;
                            _sessionActive = false;
                            Emit(TriggerSignal.Stop);
                        }
                        else if (_phase == Phase.SpaceConsumed || _phase == Phase.ChordCancelled)
                        {
                            _phase = Phase.Idle;
                            _sessionActive = false;
                        }
                    }
                    return;
                }

                if (e.Down)
                {
                    // 空格按住期间按了其它键
                    if (_phase == Phase.SpaceHeld)
                    {
                        Emit(TriggerSignal.ShortSpace);
                        _phase = Phase.SpaceConsumed;
                        return;
                    }
                    if (_phase == Phase.SpaceRecording)
                    {
                        CancelByChord();
                        return;
                    }
                }
                return;
            }

            // 修饰键触发（rctrl / ralt / menu）
            if (e.Vk == (uint)trigVk)
            {
                if (e.Down)
                {
                    bool repeat = _triggerHeld && unchecked(Environment.TickCount - _lastTriggerDownTick) <= 1300;
                    _lastTriggerDownTick = Environment.TickCount;
                    _triggerHeld = true;
                    if (!repeat)
                    {
                        // 上一轮 keyup 丢失（UAC / 锁屏）时可能还停留在 Active / ChordCancelled：新一次按下重新开始
                        if (_phase != Phase.Idle)
                        {
                            if (_phase == Phase.Active)
                            {
                                _sessionActive = false;
                                Emit(TriggerSignal.Cancel);
                            }
                            _phase = Phase.Idle;
                            _sessionActive = false;
                        }
                        _activeTrigger = trig;
                        _activeVk = trigVk;
                        _phase = Phase.Active;
                        _sessionActive = true;
                        Emit(TriggerSignal.Start);
                    }
                    return; // 自动重复忽略
                }
                if (e.Up)
                {
                    _triggerHeld = false;
                    if (_phase == Phase.Active)
                    {
                        _phase = Phase.Idle;
                        _sessionActive = false;
                        Emit(TriggerSignal.Stop);
                    }
                    else if (_phase == Phase.ChordCancelled)
                    {
                        _phase = Phase.Idle;
                        _sessionActive = false;
                    }
                    return;
                }
                return;
            }

            // 其它键：按住触发键期间按下 → 视为组合键，取消本次听写
            if (e.Down && _phase == Phase.Active)
            {
                CancelByChord();
            }
        }

        private void CancelByChord()
        {
            _phase = Phase.ChordCancelled;
            _sessionActive = false;
            Emit(TriggerSignal.Cancel);
        }

        private static bool IsDown(int vk)
        {
            return (Win32.GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        /// <summary>
        /// 是否有鼠标按键处于按下状态；excludeVk 为当前自定义鼠标触发键时不计入（否则会被误判为“按了其它鼠标键”而取消）。
        /// ignoreLeft 为真时忽略左键：鼠标触发键按住期间左键点击只是移动光标 / 聚焦编辑框，不算组合键。
        /// </summary>
        private static bool MousePressed(int excludeVk, bool ignoreLeft = false)
        {
            for (int vk = 0x01; vk <= 0x06; vk++)
            {
                if (vk == excludeVk) continue;
                if (vk == 0x03) continue; // 0x03 无对应鼠标键
                if (ignoreLeft && vk == 0x01) continue; // VK_LBUTTON
                if (IsDown(vk)) return true;
            }
            return false;
        }

        private void Tick()
        {
            string trig = _trigger;
            int trigVk = VkFor(trig);
            bool mouseTrigger = trig == "custom" && IsMouseKey(trigVk);
            int excludeMouseVk = mouseTrigger ? trigVk : 0;
            bool otherMouseDown = MousePressed(excludeMouseVk, mouseTrigger);

            // 切换触发键（含自定义键码变化）时重置状态机
            if (_phase != Phase.Idle && (_activeTrigger != trig || _activeVk != VkFor(trig)))
            {
                bool wasActive = _sessionActive;
                _phase = Phase.Idle;
                _sessionActive = false;
                _triggerHeld = false;
                if (wasActive) Emit(TriggerSignal.Cancel);
            }

            if (_resetRequested)
            {
                _resetRequested = false;
                bool wasActive = _sessionActive;
                _phase = Phase.Idle;
                _sessionActive = false;
                _triggerHeld = false;
                if (wasActive) Emit(TriggerSignal.Cancel);
            }

            // 长按空格达到阈值 -> 开始录音
            if (_phase == Phase.SpaceHeld)
            {
                if (MousePressed(0))
                {
                    // 空格尚未到阈值时点鼠标：与“按住空格期间按其它键”一致，按短按补一个空格并结束本次按住
                    Emit(TriggerSignal.ShortSpace);
                    _phase = Phase.SpaceConsumed;
                }
                else if (_spaceWatch.ElapsedMilliseconds >= _thresholdMs)
                {
                    if (_triggerHeld)
                    {
                        _phase = Phase.SpaceRecording;
                        _sessionActive = true;
                        Emit(TriggerSignal.Start);
                    }
                    else
                    {
                        _phase = Phase.Idle;
                        Emit(TriggerSignal.ShortSpace);
                    }
                }
            }

            // 按住期间点击鼠标 -> 视为组合操作，取消
            if (_phase == Phase.Active || _phase == Phase.SpaceRecording)
            {
                if (otherMouseDown)
                {
                    CancelByChord();
                }
            }

            // 触发键已被钩子吞掉，系统按键状态（GetAsyncKeyState）不再更新，
            // 松开与丢失 keyup 的恢复都由 HandleKey 里的 down / up 事件负责，这里不再轮询触发键。
        }

        /// <summary>强制回到空闲状态；如果正在录音则发出 Cancel。</summary>
        public void Reset()
        {
            _resetRequested = true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_hookThreadId != 0) PostThreadMessage(_hookThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
            try { if (_hookThread != null) _hookThread.Join(500); } catch { }
            try { if (_managerThread != null) _managerThread.Join(500); } catch { }
        }
    }
}
