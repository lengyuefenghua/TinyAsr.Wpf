using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using TinyAsr.Wpf.Native;

namespace TinyAsr.Wpf.Services
{
    public enum EngineState
    {
        NoModel,
        Loading,
        Ready,
        Recording,
        Error,
    }

    /// <summary>
    /// 后台识别线程：独占 tinyasr 的 models / session 指针，所有原生调用都在同一线程完成。
    /// 外部通过方法投递命令（线程安全），通过事件接收状态与识别结果（在后台线程触发，调用方自行切回 UI 线程）。
    /// </summary>
    public sealed class AsrEngine : IDisposable
    {
        private sealed class Word
        {
            public string Text;
            public bool Join;
            public double Start;
            public double End;
            public bool HasTime;
        }

        // 音尾幻觉过滤：引擎的流式模型在说完后的静音里偶尔会再吐出一个词（如“好了，下一个吧”后多出“好”/“下一个”），
        // 这类词的开始时间落在最后说话时刻之后的静音区间。这里只统计“最后说话时刻”用于过滤这类词，
        // 音频仍然原样全部送入引擎、松开后照常 finish（不截断静音、不跳过 finish，避免破坏长句分句）。
        private const double VoiceFloorRms = 0.0018;
        private const double PostSpeechWordMarginSec = 0.35; // 窗口余量：允许词起点略晚于最后检测到的说话帧

        // 语气词过滤：去掉单独的停顿/犹豫词（嗯、呃、哦…）以及叠用的“嗯嗯 / 啊啊 / 嗯啊”。
        // 单个“啊”通常是句尾语气词（好啊、是啊），保留不删。
        private static readonly char[] FillerCharsAll = { '嗯', '恩', '呃', '唔', '额', '哦', '噢', '喔', '哎', '唉', '啊' };
        private static readonly char[] FillerCharsSingle = { '嗯', '恩', '呃', '唔', '额', '哦', '噢', '喔', '哎', '唉' };
        private static readonly char[] FillerTrimChars = " \t\r\n，。！？、；：,.!?;:…~～-—\"'“”‘’（）()《》【】[]".ToCharArray();

        private readonly BlockingCollection<Action> _queue = new BlockingCollection<Action>();
        private readonly Thread _worker;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private IntPtr _models = IntPtr.Zero;
        private IntPtr _session = IntPtr.Zero;
        private volatile string[] _langs = new string[0];
        private volatile string _languagePref = "auto";
        private volatile EngineState _state = EngineState.NoModel;
        private volatile string _stateMessage = "";
        private bool _disposed;

        // 以下会话内状态只在引擎工作线程访问（用于判断哪些词落在静音里）
        private double _pushedSec;          // 已送入引擎的音频时长（秒）
        private double _noiseFloor = 0.003;
        private int _voicedRun;             // 连续超过门限的帧数
        private bool _speechSeen;
        private double _lastVoicedEndSec;   // 最后一次检测到说话时的音频时刻（秒）
        private volatile bool _filterFillers = true;

        /// <summary>是否过滤单字语气词（嗯、呃、哦…）与叠用语气词（嗯嗯、啊啊…）；单个“啊”保留。</summary>
        public bool FilterFillers
        {
            get { return _filterFillers; }
            set { _filterFillers = value; }
        }

        public EngineState State { get { return _state; } }
        public string StateMessage { get { return _stateMessage; } }
        public string[] Langs { get { return _langs; } }

        /// <summary>(state, message)，在后台线程触发。</summary>
        public event Action<EngineState, string> StateChanged;
        /// <summary>当前未定稿的实时文本（替换上一次 partial），在后台线程触发。</summary>
        public event Action<string> PartialReceived;
        /// <summary>已定稿的短语文本（不含结尾空格处理），在后台线程触发。</summary>
        public event Action<string> CommitReceived;
        /// <summary>模型的语言列表发生变化，在后台线程触发。</summary>
        public event Action<string[]> LangsChanged;

        public AsrEngine()
        {
            _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "tinyasr-engine" };
            _worker.Start();
        }

        public void SetLanguage(string language)
        {
            _languagePref = string.IsNullOrWhiteSpace(language) ? "auto" : language;
        }

        /// <summary>加载（或重新加载）原始 .tzf + .onnx 文件；加载期间已有的会话会被丢弃。</summary>
        public void ReloadModel(string rawAsrPath, string rawVadPath, int threads)
        {
            Post(() =>
            {
                FreeSession();
                FreeModels();
                _langs = new string[0];
                RaiseLangsChanged();
                SetState(EngineState.Loading, "正在加载模型…");

                string err;
                IntPtr m = TinyAsrNative.LoadFile(rawAsrPath, rawVadPath, out err);
                if (m == IntPtr.Zero)
                {
                    SetState(EngineState.Error, err ?? "模型加载失败");
                    return;
                }
                TinyAsrNative.SetThreads(m, (uint)Math.Max(1, Math.Min(16, threads)));
                _models = m;
                _langs = TinyAsrNative.GetLangs(m);
                RaiseLangsChanged();
                SetState(EngineState.Ready, "");
            });
        }

        public void UnloadModel()
        {
            Post(() =>
            {
                FreeSession();
                FreeModels();
                _langs = new string[0];
                RaiseLangsChanged();
                SetState(EngineState.NoModel, "");
            });
        }

        public void UpdateThreads(int threads)
        {
            Post(() =>
            {
                if (_models != IntPtr.Zero)
                {
                    TinyAsrNative.SetThreads(_models, (uint)Math.Max(1, Math.Min(16, threads)));
                }
            });
        }

        /// <summary>开始一次听写会话；模型未就绪时忽略。</summary>
        public void BeginSession()
        {
            Post(() =>
            {
                if (_models == IntPtr.Zero) return;
                FreeSession();
                ResetSessionTracking();

                string lang = ResolveLanguage(_languagePref, _langs);
                string err;
                IntPtr s = TinyAsrNative.SessionNew(_models, lang, 4, 0, out err);
                if (s == IntPtr.Zero)
                {
                    SetState(EngineState.Error, err ?? "创建识别会话失败");
                    return;
                }
                _session = s;
                SetState(EngineState.Recording, lang);
            });
        }

        /// <summary>送入一帧 16 kHz 单声道 float 样本（通常 640 个）。非录音状态自动丢弃。</summary>
        public void PushAudio(float[] frame)
        {
            if (frame == null || frame.Length == 0) return;
            var copy = frame; // 调用方每次都是新数组
            Post(() =>
            {
                if (_session == IntPtr.Zero) return;
                try
                {
                    // 所有音频原样送入引擎：静音/停顿由引擎内部的 Silero VAD 切句与压缩处理，
                    // 应用层不截断任何一帧（截断会让停顿短于引擎的 0.48s 判句点，导致长句永不落句、精度下降）。
                    UpdateVoiceTracking(copy);
                    string json = TinyAsrNative.SessionPush(_session, copy, copy.Length);
                    ProcessEvents(json);
                }
                catch (Exception ex)
                {
                    SetState(EngineState.Error, "识别出错：" + ex.Message);
                }
            });
        }

        /// <summary>结束本次会话。cancel = true 时丢弃结果、不触发 Commit。</summary>
        public void EndSession(bool cancel)
        {
            Post(() =>
            {
                if (_session == IntPtr.Zero) return;
                try
                {
                    // 与 tinyasr 文档一致：松开后总是 finish，由引擎冻结最后一句并收尾（open 为空时 finish 不会产生新文字）。
                    if (!cancel)
                    {
                        string json = TinyAsrNative.SessionFinish(_session);
                        ProcessEvents(json);
                    }
                }
                catch (Exception ex)
                {
                    SetState(EngineState.Error, "识别出错：" + ex.Message);
                }
                finally
                {
                    FreeSession();
                }
                if (_state == EngineState.Recording)
                {
                    SetState(EngineState.Ready, "");
                }
            });
        }

        private void ResetSessionTracking()
        {
            _pushedSec = 0;
            _noiseFloor = 0.003;
            _voicedRun = 0;
            _speechSeen = false;
            _lastVoicedEndSec = 0;
        }

        /// <summary>
        /// 仅用于记录“最后说话时刻”（自适应 RMS 门限）：连续两帧超过门限才算开口。
        /// 只统计，不丢弃任何音频帧。
        /// </summary>
        private void UpdateVoiceTracking(float[] frame)
        {
            double sum = 0;
            for (int i = 0; i < frame.Length; i++) sum += frame[i] * frame[i];
            double rms = Math.Sqrt(sum / Math.Max(1, frame.Length));
            double frameSec = frame.Length / 16000.0;

            double gate = Math.Max(VoiceFloorRms, _noiseFloor * 2.0);
            bool voiced = rms > gate;
            if (voiced)
            {
                _voicedRun++;
                _noiseFloor += (rms - _noiseFloor) * 0.003;
            }
            else
            {
                _voicedRun = 0;
                _noiseFloor += (rms - _noiseFloor) * 0.06;
            }

            if (voiced && (_speechSeen || _voicedRun >= 2))
            {
                _speechSeen = true;
                _lastVoicedEndSec = _pushedSec + frameSec;
            }
            _pushedSec += frameSec;
        }

        /// <summary>
        /// 过滤落在静音里的音尾幻觉词：起点晚于“最后说话时刻 + 余量”的词丢弃。
        /// 正常语音（包括叠词“谢谢”“看看”）的起点都在说话区间内，不受影响。
        /// </summary>
        private List<Word> FilterWords(List<Word> words)
        {
            if (!_speechSeen || words.Count == 0) return words;
            double limit = _lastVoicedEndSec + PostSpeechWordMarginSec;
            bool anyDropped = false;
            for (int i = 0; i < words.Count; i++)
            {
                Word w = words[i];
                if (w != null && w.HasTime && w.Start > limit)
                {
                    anyDropped = true;
                    break;
                }
            }
            if (!anyDropped) return words;

            var result = new List<Word>(words.Count);
            for (int i = 0; i < words.Count; i++)
            {
                Word w = words[i];
                if (w == null || string.IsNullOrEmpty(w.Text)) continue;
                if (w.HasTime && w.Start > limit) continue;
                result.Add(w);
            }
            return result;
        }

        private void Post(Action action)
        {
            if (_disposed) return;
            try { _queue.Add(action); } catch (InvalidOperationException) { }
        }

        private void WorkerLoop()
        {
            try
            {
                foreach (var action in _queue.GetConsumingEnumerable())
                {
                    try { action(); }
                    catch (Exception ex) { SetState(EngineState.Error, ex.Message); }
                }
            }
            finally
            {
                FreeSession();
                FreeModels();
            }
        }

        private void FreeSession()
        {
            if (_session != IntPtr.Zero)
            {
                TinyAsrNative.SessionFree(_session);
                _session = IntPtr.Zero;
            }
        }

        private void FreeModels()
        {
            if (_models != IntPtr.Zero)
            {
                TinyAsrNative.FreeModels(_models);
                _models = IntPtr.Zero;
            }
        }

        private void SetState(EngineState state, string message)
        {
            _state = state;
            _stateMessage = message ?? "";
            var h = StateChanged;
            if (h != null) h(state, _stateMessage);
        }

        private void RaiseLangsChanged()
        {
            var h = LangsChanged;
            if (h != null) h(_langs);
        }

        private static string ResolveLanguage(string pref, string[] langs)
        {
            if (langs == null || langs.Length == 0) return "en";
            if (string.IsNullOrWhiteSpace(pref) || string.Equals(pref, "auto", StringComparison.OrdinalIgnoreCase))
            {
                return langs[0];
            }
            // 精确匹配（忽略大小写与 -/_ 差异）
            string norm = pref.Trim().Replace('_', '-');
            foreach (var code in langs)
            {
                if (string.Equals(code.Replace('_', '-'), norm, StringComparison.OrdinalIgnoreCase))
                {
                    return code;
                }
            }
            // 只给了基础语言代码，如 "zh" 匹配 "zh-Hans"
            foreach (var code in langs)
            {
                string b = code.Split('-', '_')[0];
                if (string.Equals(b, norm, StringComparison.OrdinalIgnoreCase)) return code;
            }
            return langs[0];
        }

        // ---------------- JSON 事件解析 ----------------

        private void ProcessEvents(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            object[] arr;
            try { arr = _json.DeserializeObject(json) as object[]; }
            catch { return; }
            if (arr == null) return;

            foreach (var item in arr)
            {
                var dict = item as Dictionary<string, object>;
                if (dict == null) continue;
                string type = GetString(dict, "type");
                if (type == "commit")
                {
                    // 引擎自身已处理流式/重解码的重复词；这里再清掉尾静音音尾幻觉词与语气词
                    var words = FilterWords(ToWords(dict, "words"));
                    if (_filterFillers) words = RemoveFillers(words);
                    string text = FormatWords(words);
                    if (text.Length > 0)
                    {
                        var h = CommitReceived;
                        if (h != null) h(text);
                    }
                }
                else if (type == "partial")
                {
                    var words = new List<Word>();
                    words.AddRange(ToWords(dict, "open"));
                    words.AddRange(ToWords(dict, "tail"));
                    var filtered = FilterWords(words);
                    if (_filterFillers) filtered = RemoveFillers(filtered);
                    var h = PartialReceived;
                    if (h != null) h(FormatWords(filtered));
                }
                else if (type == "replace")
                {
                    // 仅在使用 tinypar 段落模型时出现；本程序未加载 tinypar，忽略即可
                }
            }
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            object v;
            return dict.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : "";
        }

        private static List<Word> ToWords(Dictionary<string, object> dict, string key)
        {
            var result = new List<Word>();
            object v;
            if (!dict.TryGetValue(key, out v)) return result;
            var arr = v as object[];
            if (arr == null) return result;
            foreach (var o in arr)
            {
                var wd = o as Dictionary<string, object>;
                if (wd == null) continue;
                bool join = false;
                object j;
                if (wd.TryGetValue("join", out j) && j != null)
                {
                    try { join = Convert.ToBoolean(j); } catch { }
                }
                double start = 0, end = 0;
                bool hasTime = TryGetNumber(wd, "start", out start) && TryGetNumber(wd, "end", out end);
                result.Add(new Word { Text = GetString(wd, "text"), Join = join, Start = start, End = end, HasTime = hasTime });
            }
            return result;
        }

        private static bool TryGetNumber(Dictionary<string, object> dict, string key, out double value)
        {
            value = 0;
            object v;
            if (!dict.TryGetValue(key, out v) || v == null) return false;
            try
            {
                value = Convert.ToDouble(v);
                return !double.IsNaN(value) && !double.IsInfinity(value);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsFillerCore(string core)
        {
            if (string.IsNullOrEmpty(core)) return false;
            for (int i = 0; i < core.Length; i++)
            {
                if (Array.IndexOf(FillerCharsAll, core[i]) < 0) return false;
            }
            // 单字：单个“啊”按句尾语气词保留；其余单字（嗯/呃/哦…）视为停顿词
            if (core.Length == 1) return Array.IndexOf(FillerCharsSingle, core[0]) >= 0;
            // 多字：全部由语气字组成（嗯嗯、啊啊、嗯啊、呃呃…）视为语气词
            return true;
        }

        /// <summary>
        /// 去掉语气词词元；如果被去掉的是句子末尾且带句末标点（。！？），把标点留给前一个保留词。
        /// 只处理整词都是语气字的词元，不会动“金额”“好啊”这类包含实词的词。
        /// </summary>
        private static List<Word> RemoveFillers(List<Word> words)
        {
            if (words == null || words.Count == 0) return words;
            var result = new List<Word>(words.Count);
            bool changed = false;
            for (int i = 0; i < words.Count; i++)
            {
                Word w = words[i];
                if (w == null) continue;
                string text = w.Text ?? "";
                int a = 0, b = text.Length - 1;
                while (a <= b && Array.IndexOf(FillerTrimChars, text[a]) >= 0) a++;
                while (b >= a && Array.IndexOf(FillerTrimChars, text[b]) >= 0) b--;
                string core = a <= b ? text.Substring(a, b - a + 1) : "";
                if (!IsFillerCore(core))
                {
                    result.Add(w);
                    continue;
                }
                changed = true;
                bool isLast = true;
                for (int k = i + 1; k < words.Count; k++)
                {
                    if (words[k] != null && !string.IsNullOrEmpty(words[k].Text)) { isLast = false; break; }
                }
                if (isLast && result.Count > 0 && b + 1 < text.Length)
                {
                    char endPunct = '\0';
                    string trailing = text.Substring(b + 1);
                    for (int k = 0; k < trailing.Length; k++)
                    {
                        if ("。！？!?".IndexOf(trailing[k]) >= 0) { endPunct = trailing[k]; break; }
                    }
                    if (endPunct != '\0')
                    {
                        Word prev = result[result.Count - 1];
                        string pt = prev.Text ?? "";
                        char lastChar = pt.Length > 0 ? pt[pt.Length - 1] : '\0';
                        if ("。！？!?".IndexOf(lastChar) >= 0)
                        {
                            // 前一个词已经有句末标点，无需处理
                        }
                        else if ("，,、；;：:".IndexOf(lastChar) >= 0)
                        {
                            // 前一个词以逗号等停顿标点结尾：替换成句末标点（“好的，嗯。” → “好的。”）
                            prev.Text = pt.Substring(0, pt.Length - 1) + endPunct;
                        }
                        else
                        {
                            prev.Text = pt + endPunct;
                        }
                    }
                }
            }
            return changed ? result : words;
        }

        private static string FormatWords(List<Word> words)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < words.Count; i++)
            {
                if (i > 0 && !words[i].Join) sb.Append(' ');
                sb.Append(words[i].Text);
            }
            return sb.ToString();
        }

        /// <summary>取消当前会话，不产生任何输出。</summary>
        public void CancelSession()
        {
            EndSession(true);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _queue.CompleteAdding(); } catch { }
            try { _worker.Join(800); } catch { }
        }
    }
}
