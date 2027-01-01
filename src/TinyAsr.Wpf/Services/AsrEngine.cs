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
                    // 应用层不再自行截断（截断会让停顿短于引擎的 0.48s 判句点，导致长句永不落句、精度下降）。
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
                    // 引擎自身的流式/重解码去重与 VAD 判句已经处理了重复词与静音幻觉，这里原样采用。
                    string text = FormatWords(ToWords(dict, "words"));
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
                    var h = PartialReceived;
                    if (h != null) h(FormatWords(words));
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
