using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace TinyAsr.Wpf.Services
{
    /// <summary>输入设备列表项（waveIn 设备索引与名称）。</summary>
    public sealed class AudioInputDevice
    {
        public int Index { get; set; }
        public string Name { get; set; }
    }

    /// <summary>
    /// 原生 winmm waveIn 麦克风采集（可指定输入设备；-1 表示跟随系统默认输入设备）。
    /// 优先以 16 kHz / 单声道 / 16 bit 打开；不支持时退回 48 kHz 并在回调里线性重采样到 16 kHz。
    /// 固定输出 640 样本（40 ms）一帧，直接喂给 tinyasr_session_push。
    /// </summary>
    public sealed class AudioCapture : IDisposable
    {
        public const int TargetRate = 16000;
        public const int FrameSamples = 640;
        public const int DefaultDeviceIndex = -1;

        private const int WAVE_MAPPER = -1;
        private const uint CALLBACK_FUNCTION = 0x00030000;
        private const int WIM_DATA = 0x03C0; // MM_WIM_DATA：输入缓冲区已满（不是输出用的 WOM_DONE）
        private const int WAVE_FORMAT_PCM = 1;
        private const int BUFFER_COUNT = 6;

        private delegate void WaveInProc(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WAVEINCAPS
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
        }

        [DllImport("winmm.dll")]
        private static extern uint waveInGetNumDevs();

        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "waveInGetDevCapsW")]
        private static extern int waveInGetDevCaps(UIntPtr uDeviceID, out WAVEINCAPS lpCaps, uint cbCaps);

        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr hwi, IntPtr uDeviceID, ref WAVEFORMATEX pwfx, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr pHdr, uint cbHdr);

        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr pHdr, uint cbHdr);

        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr hwi, IntPtr pHdr, uint cbHdr);

        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInStop(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr hwi);

        private readonly object _sync = new object();
        private WaveInProc _proc;
        private IntPtr _hwi = IntPtr.Zero;
        private IntPtr _hdrBase = IntPtr.Zero;
        private IntPtr[] _dataPtrs = new IntPtr[0];
        private int _hdrSize;

        private volatile bool _closing;
        private int _captureRate = TargetRate;
        private bool _running;
        private int _deviceIndex = DefaultDeviceIndex;
        private string _deviceName = "默认输入设备";

        // 重采样 / 分帧状态（只在 waveIn 回调线程中访问）
        private readonly List<float> _raw = new List<float>(8192);
        private readonly List<float> _out16 = new List<float>(8192);
        private readonly List<float> _frame = new List<float>(FrameSamples);
        private double _resamplePos;
        private double _step = 1.0;

        /// <summary>每凑满 640 个 16 kHz 单声道 float 样本触发一次，缓冲区内存在下次回调前有效。</summary>
        public event Action<float[]> FrameReady;

        public int CaptureRate { get { return _captureRate; } }
        public bool IsRunning { get { return _running; } }
        public int DeviceIndex { get { return _deviceIndex; } }
        /// <summary>当前实际打开的输入设备名称（跟随默认时会解析为系统默认设备的具体名称）。</summary>
        public string DeviceName { get { return _deviceName; } }
        public string DeviceLabel
        {
            get
            {
                return _captureRate == TargetRate
                    ? _deviceName + " · 16 kHz"
                    : _deviceName + " · " + _captureRate + " Hz → 16 kHz";
            }
        }

        /// <summary>枚举所有 waveIn 输入设备（索引从 0 开始）。</summary>
        public static List<AudioInputDevice> GetDevices()
        {
            var list = new List<AudioInputDevice>();
            try
            {
                uint n = waveInGetNumDevs();
                for (uint i = 0; i < n; i++)
                {
                    WAVEINCAPS caps;
                    if (waveInGetDevCaps(new UIntPtr(i), out caps, (uint)Marshal.SizeOf(typeof(WAVEINCAPS))) != 0) continue;
                    string name = (caps.szPname ?? "").Trim();
                    if (name.Length == 0) name = "输入设备 " + (i + 1);
                    list.Add(new AudioInputDevice { Index = (int)i, Name = name });
                }
            }
            catch { }
            return list;
        }

        public bool Start(out string error)
        {
            return Start(DefaultDeviceIndex, out error);
        }

        /// <summary>按指定设备索引启动采集；-1 表示跟随系统默认输入设备。</summary>
        public bool Start(int deviceIndex, out string error)
        {
            error = null;
            if (_running) return true;
            _proc = OnWaveIn;
            _deviceIndex = deviceIndex < 0 ? DefaultDeviceIndex : deviceIndex;
            if (!TryOpen(TargetRate, out error))
            {
                if (!TryOpen(48000, out error))
                {
                    Cleanup();
                    _captureRate = TargetRate;
                    _step = 1.0;
                    return false;
                }
            }
            _running = true;
            return true;
        }

        /// <summary>停止当前采集并按新的设备索引重新打开（用于在设置里切换麦克风）。</summary>
        public bool Restart(int deviceIndex, out string error)
        {
            error = null;
            if (_running)
            {
                _closing = true;
                _running = false;
                Cleanup();
            }
            return Start(deviceIndex, out error);
        }

        private bool TryOpen(int rate, out string error)
        {
            error = null;
            _closing = false;
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = WAVE_FORMAT_PCM,
                nChannels = 1,
                nSamplesPerSec = (uint)rate,
                nAvgBytesPerSec = (uint)(rate * 2),
                nBlockAlign = 2,
                wBitsPerSample = 16,
                cbSize = 0,
            };

            IntPtr hwi;
            IntPtr devId = _deviceIndex < 0 ? new IntPtr(WAVE_MAPPER) : new IntPtr(_deviceIndex);
            int r = waveInOpen(out hwi, devId, ref fmt, Marshal.GetFunctionPointerForDelegate(_proc), IntPtr.Zero, CALLBACK_FUNCTION);
            if (r != 0)
            {
                error = "waveInOpen 失败（错误码 " + r + "）";
                return false;
            }
            _hwi = hwi;
            // 当前输入设备名称：跟随默认时显示“默认输入设备”，指定设备时显示 winmm 暴露的设备名
            _deviceName = _deviceIndex < 0 ? "默认输入设备" : "输入设备 " + (_deviceIndex + 1);
            if (_deviceIndex >= 0)
            {
                try
                {
                    WAVEINCAPS caps;
                    if (waveInGetDevCaps(new UIntPtr((uint)_deviceIndex), out caps, (uint)Marshal.SizeOf(typeof(WAVEINCAPS))) == 0)
                    {
                        string nm = (caps.szPname ?? "").Trim();
                        if (nm.Length > 0) _deviceName = nm;
                    }
                }
                catch { }
            }
            _captureRate = rate;
            _step = rate / (double)TargetRate;
            _resamplePos = 0;
            _raw.Clear();
            _out16.Clear();
            _frame.Clear();

            _hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
            _hdrBase = Marshal.AllocHGlobal(_hdrSize * BUFFER_COUNT);
            _dataPtrs = new IntPtr[BUFFER_COUNT];
            int bufBytes = FrameSamples * 2;
            for (int i = 0; i < BUFFER_COUNT; i++)
            {
                IntPtr hdrPtr = new IntPtr(_hdrBase.ToInt64() + i * _hdrSize);
                IntPtr data = Marshal.AllocHGlobal(bufBytes);
                _dataPtrs[i] = data;
                var hdr = new WAVEHDR { lpData = data, dwBufferLength = (uint)bufBytes };
                Marshal.StructureToPtr(hdr, hdrPtr, false);
                int pr = waveInPrepareHeader(_hwi, hdrPtr, (uint)_hdrSize);
                if (pr != 0)
                {
                    error = "waveInPrepareHeader 失败（错误码 " + pr + "）";
                    Cleanup();
                    return false;
                }
                int ar = waveInAddBuffer(_hwi, hdrPtr, (uint)_hdrSize);
                if (ar != 0)
                {
                    error = "waveInAddBuffer 失败（错误码 " + ar + "）";
                    Cleanup();
                    return false;
                }
            }

            int sr = waveInStart(_hwi);
            if (sr != 0)
            {
                error = "waveInStart 失败（错误码 " + sr + "）";
                Cleanup();
                return false;
            }
            return true;
        }

        private void OnWaveIn(IntPtr hwi, uint msg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
        {
            if (msg != WIM_DATA || _closing || _hwi == IntPtr.Zero) return;
            try
            {
                var hdr = (WAVEHDR)Marshal.PtrToStructure(dwParam1, typeof(WAVEHDR));
                int bytes = (int)hdr.dwBytesRecorded;
                if (bytes >= 2 && !_closing)
                {
                    int count = bytes / 2;
                    var pcm16 = new short[count];
                    Marshal.Copy(hdr.lpData, pcm16, 0, count);
                    var samples = new float[count];
                    for (int i = 0; i < count; i++) samples[i] = pcm16[i] / 32768f;
                    ProcessSamples(samples);
                }

                if (!_closing && _hwi != IntPtr.Zero)
                {
                    // 直接把同一块已 prepare 的缓冲区重新排入队列；不要手动清 dwFlags，
                    // 否则驱动会认为该 header 仍处于无效状态而拒绝（frames 只有开头的 BUFFER_COUNT 帧）。
                    waveInAddBuffer(_hwi, dwParam1, (uint)_hdrSize);
                }
            }
            catch
            {
                // 回调里绝不抛异常到驱动线程
            }
        }

        private void ProcessSamples(float[] samples)
        {
            if (_step <= 1.0000001)
            {
                _out16.AddRange(samples);
            }
            else
            {
                _raw.AddRange(samples);
                while (true)
                {
                    int i = (int)_resamplePos;
                    if (i + 1 >= _raw.Count) break;
                    double frac = _resamplePos - i;
                    float v = (float)(_raw[i] + (_raw[i + 1] - _raw[i]) * frac);
                    _out16.Add(v);
                    _resamplePos += _step;
                    if ((int)_resamplePos >= 128)
                    {
                        int drop = (int)_resamplePos;
                        _raw.RemoveRange(0, drop);
                        _resamplePos -= drop;
                    }
                }
            }

            int offset = 0;
            while (offset < _out16.Count)
            {
                int need = FrameSamples - _frame.Count;
                int take = Math.Min(need, _out16.Count - offset);
                for (int i = 0; i < take; i++) _frame.Add(_out16[offset + i]);
                offset += take;
                if (_frame.Count == FrameSamples)
                {
                    var frame = _frame.ToArray();
                    _frame.Clear();
                    var handler = FrameReady;
                    if (handler != null) handler(frame);
                }
            }
            if (offset > 0) _out16.RemoveRange(0, offset);
        }

        public void Dispose()
        {
            _closing = true;
            _running = false;
            Cleanup();
        }

        private void Cleanup()
        {
            if (_hwi != IntPtr.Zero)
            {
                try { waveInStop(_hwi); } catch { }
                try { waveInReset(_hwi); } catch { }
                if (_hdrBase != IntPtr.Zero)
                {
                    for (int i = 0; i < BUFFER_COUNT; i++)
                    {
                        IntPtr hdrPtr = new IntPtr(_hdrBase.ToInt64() + i * _hdrSize);
                        try { waveInUnprepareHeader(_hwi, hdrPtr, (uint)_hdrSize); } catch { }
                    }
                }
                try { waveInClose(_hwi); } catch { }
                _hwi = IntPtr.Zero;
            }
            if (_dataPtrs != null)
            {
                foreach (var p in _dataPtrs)
                {
                    if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
                }
                _dataPtrs = new IntPtr[0];
            }
            if (_hdrBase != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_hdrBase);
                _hdrBase = IntPtr.Zero;
            }
        }
    }
}
