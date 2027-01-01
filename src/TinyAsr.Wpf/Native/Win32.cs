using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TinyAsr.Wpf.Native
{
    /// <summary>Win32 P/Invoke：SendInput、前台窗口、DWM 外观等。</summary>
    public static class Win32
    {
        // ---------------- SendInput ----------------
        public const uint INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_UNICODE = 0x0004;

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public INPUTUNION u;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        // ---------------- 前台窗口 ----------------
        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder sb, int maxCount);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        public static uint GetForegroundProcessId()
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return 0;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            return pid;
        }

        public static bool IsForegroundSelf()
        {
            return GetForegroundProcessId() == (uint)Process.GetCurrentProcess().Id;
        }

        // ---------------- 进程提权状态（UIPI 检测） ----------------
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint TOKEN_QUERY = 0x0008;
        private const int TokenElevation = 20;
        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

        private static bool TokenHandleIsElevated(IntPtr token)
        {
            if (token == IntPtr.Zero) return false;
            int size = Marshal.SizeOf(typeof(int));
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                int returned;
                if (!GetTokenInformation(token, TokenElevation, buffer, size, out returned)) return false;
                return Marshal.ReadInt32(buffer) != 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>当前进程是否已提权（接受 UAC 的管理员令牌；标准权限下为 false）。</summary>
        public static bool IsCurrentProcessElevated()
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out token)) return false;
            try { return TokenHandleIsElevated(token); }
            finally { CloseHandle(token); }
        }

        /// <summary>指定进程是否已提权（管理员令牌 / 高完整性；无法查询时返回 false，由 SendInput 结果兜底）。</summary>
        public static bool IsProcessElevated(uint pid)
        {
            if (pid == 0) return false;
            IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero) return false;
            try
            {
                IntPtr token;
                if (!OpenProcessToken(process, TOKEN_QUERY, out token)) return false;
                try { return TokenHandleIsElevated(token); }
                finally { CloseHandle(token); }
            }
            finally
            {
                if (process != InvalidHandleValue) CloseHandle(process);
            }
        }

        /// <summary>前台窗口是否属于已提权的进程（用于在发送按键 / 粘贴前判定会被 UIPI 拦截）。</summary>
        public static bool IsForegroundWindowElevated()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(fg, out pid);
            if (pid == 0) return false;
            if (pid == (uint)Process.GetCurrentProcess().Id) return IsCurrentProcessElevated();
            return IsProcessElevated(pid);
        }

        /// <summary>当前前台窗口的简短描述，用于界面提示，例如 "记事本 — 会议纪要.txt"。</summary>
        public static string DescribeForegroundWindow()
        {
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return "（无）";
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == (uint)Process.GetCurrentProcess().Id) return "随声听写（本程序）";
                var sb = new StringBuilder(256);
                GetWindowTextW(hwnd, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                string proc = "";
                try { proc = Process.GetProcessById((int)pid).ProcessName; } catch { }
                if (title.Length == 0) return proc.Length > 0 ? proc : "当前窗口";
                return title;
            }
            catch
            {
                return "当前窗口";
            }
        }

        // ---------------- DWM 窗口外观 ----------------
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll")]
        public static extern int SetWindowLong(IntPtr hwnd, int index, int newValue);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    }
}
