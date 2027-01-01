using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TinyAsr.Wpf.Native;
using TinyAsr.Wpf.Services;

namespace TinyAsr.Wpf
{
    public partial class MainWindow
    {
        private const int BarCount = 84;
        private Border[] _meterBars;
        private Brush _barIdleBrush;
        private Brush _barLiveBrush;
        private Brush _barRecBrush;
        private volatile float _micLevel;
        private int _transcriptChars;

        // 记录条目的附加信息（用于注入失败后把「已输入」标签改成实际结果）
        private sealed class TranscriptMeta
        {
            public int Length;
            public string Text = "";
            public string Tag = "";
            public Border Badge;
            public TextBlock BadgeText;
        }
        // 注入失败反馈可能比记录条目先到 UI 线程：先暂存，等 AddTranscriptItem 创建条目时补上
        private readonly List<KeyValuePair<string, string>> _pendingInjectTags = new List<KeyValuePair<string, string>>();

        private void InitMeter()
        {
            var idle = new SolidColorBrush(Color.FromRgb(0x7A, 0x69, 0x52));
            idle.Freeze();
            var live = new SolidColorBrush(Color.FromRgb(0x5B, 0xD6, 0xE3));
            live.Freeze();
            var rec = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x55));
            rec.Freeze();
            _barIdleBrush = idle;
            _barLiveBrush = live;
            _barRecBrush = rec;

            _meterBars = new Border[BarCount];
            for (int i = 0; i < BarCount; i++)
            {
                var b = new Border
                {
                    Width = 7,
                    Height = 4,
                    CornerRadius = new CornerRadius(0),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Background = _barIdleBrush,
                    Opacity = 0.7,
                };
                _meterBars[i] = b;
                MeterPanel.Children.Add(b);
            }
            UpdateMeter();
        }

        private void UpdateMeter()
        {
            if (_meterBars == null) return;
            bool recording = _recordingUi && _engineState == EngineState.Recording;
            double t = Environment.TickCount / 1000.0;
            if (recording)
            {
                double level = Math.Min(1.0, Math.Sqrt(Math.Max(0, _micLevel)) * 4.2);
                bool test = _sessionIsTest;
                for (int i = 0; i < BarCount; i++)
                {
                    double wave = 0.5 + 0.5 * Math.Sin(i * 0.23 + t * 10.5);
                    double env = 0.55 + 0.45 * Math.Abs(Math.Sin(i * 0.13 - t * 2.1));
                    double h = 8 + (wave * 0.44 + _rng.NextDouble() * 0.14 + level * 0.5) * env * 52;
                    if (h > 60) h = 60;
                    h = Math.Floor(h / 4.0) * 4.0; // 按 4px 方块高度量化，做出像素柱效果
                    _meterBars[i].Height = Math.Max(4, h);
                    _meterBars[i].Background = test ? _barLiveBrush : _barRecBrush;
                    _meterBars[i].Opacity = 1.0;
                }
            }
            else
            {
                for (int i = 0; i < BarCount; i++)
                {
                    double env = 0.45 + 0.55 * Math.Abs(Math.Sin(i * 0.11 + 0.5));
                    double baseH = 4 + env * (4 + Math.Abs(Math.Sin(i * 0.33 + t * 0.6)) * 12) + _rng.NextDouble() * 2.2;
                    baseH = Math.Floor(baseH / 4.0) * 4.0;
                    _meterBars[i].Height = Math.Max(4, baseH);
                    _meterBars[i].Background = _barIdleBrush;
                    _meterBars[i].Opacity = 0.7;
                }
            }
        }

        // ---------------- 录音界面状态 ----------------

        private void BeginRecordingVisuals()
        {
            _recordingUi = true;
            if (MicPanel != null) MicPanel.IsEnabled = false;
            if (BtnRefreshMic != null) BtnRefreshMic.IsEnabled = false;
            HeroEyebrow.Foreground = _sessionIsTest ? Brush("Brush.TealGlow") : Brush("Brush.RecordGlow");
            HeroEyebrow.Text = _sessionIsTest ? "正在试听…" : "正在听…";
            HeroSubText.Text = "正在识别…";
            BtnTest.IsEnabled = _sessionIsTest;
            BtnTestLabel.Text = _sessionIsTest ? "停止试听" : "在窗口内试听";
            TargetText.Text = Win32.DescribeForegroundWindow();
        }

        private void FinishRecordingVisuals()
        {
            if (!_recordingUi) return;
            _recordingUi = false;
            if (MicPanel != null) MicPanel.IsEnabled = true;
            if (BtnRefreshMic != null) BtnRefreshMic.IsEnabled = true;
            HeroEyebrow.Foreground = Brush("Brush.AccentGlow");
            BtnTest.IsEnabled = true;
            BtnTestLabel.Text = "在窗口内试听";
            _sessionIsTest = false;
            _sessionPreviewOnly = false;
            _partialText = "";
            UpdateIdleHeroText();

            // 悬浮识别条：有定稿则等它停留后自己淡出；没有定稿（静音/出错）则现在淡出
            if (_overlay != null) _overlay.Complete();
        }

        // ---------------- 识别结果 -> 记录 / 注入 / 悬浮条 ----------------

        private void Engine_CommitReceived(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            bool test = _sessionIsTest;
            bool previewOnly = _sessionPreviewOnly;
            bool inject = !test && !previewOnly && !Win32.IsForegroundSelf();

            string tag;
            if (test) tag = "试听";
            else if (previewOnly) tag = "仅预览";
            else tag = "已输入";

            if (inject)
            {
                var st = _settings;
                string toSend = text;
                if (st.AppendSpace)
                {
                    char last = text[text.Length - 1];
                    if ("。？！.!?".IndexOf(last) < 0) toSend += " ";
                }
                _lastTypedTarget = Win32.DescribeForegroundWindow();
                _injector.EnqueueText(toSend, st.InjectMethod, text);
            }
            else if (!test && !previewOnly)
            {
                Dispatcher.BeginInvoke(new Action(() => ShowToast("焦点在本程序，仅在预览中显示")));
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                AddTranscriptItem(text, tag);
                if (_overlay != null) _overlay.Commit(text);
            }));
        }

        private void AddTranscriptItem(string text, string tag)
        {
            EmptyTranscript.Visibility = Visibility.Collapsed;

            bool isTest = tag == "试听";
            bool isPreview = tag == "仅预览";
            Color badgeColor = isTest
                ? Color.FromRgb(0x1F, 0x6F, 0x7A)
                : (isPreview ? Color.FromRgb(0x8A, 0x5E, 0x00) : Color.FromRgb(0x2E, 0x7A, 0x1E));

            var item = new Border
            {
                BorderBrush = (Brush)FindResource("Brush.RowLine"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 9, 4, 10),
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var time = new TextBlock
            {
                Text = DateTime.Now.ToString("HH:mm"),
                FontFamily = (FontFamily)FindResource("Font.Mono"),
                FontSize = 11,
                Foreground = (Brush)FindResource("Brush.TextDim"),
                TextAlignment = TextAlignment.Right,
                Margin = new Thickness(0, 3, 13, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            Grid.SetColumn(time, 0);
            grid.Children.Add(time);

            var txt = new TextBlock
            {
                Text = text,
                FontSize = 13.5,
                Foreground = (Brush)FindResource("Brush.TextBody"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 22,
                Margin = new Thickness(16, 0, 0, 0),
            };
            Grid.SetColumn(txt, 1);
            grid.Children.Add(txt);

            var badgeText = new TextBlock
            {
                Text = tag,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(badgeColor),
            };
            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x26, badgeColor.R, badgeColor.G, badgeColor.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, badgeColor.R, badgeColor.G, badgeColor.B)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(0),
                Padding = new Thickness(8, 1, 8, 2),
                Margin = new Thickness(12, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = badgeText,
            };
            Grid.SetColumn(badge, 2);
            grid.Children.Add(badge);

            var meta = new TranscriptMeta { Length = text.Length, Text = text, Tag = tag, Badge = badge, BadgeText = badgeText };
            // 若注入失败的反馈先于条目到达，在这里补上实际标签（不再显示“已输入”）
            for (int i = 0; i < _pendingInjectTags.Count; i++)
            {
                if (string.Equals(_pendingInjectTags[i].Key, text, StringComparison.Ordinal))
                {
                    ApplyTranscriptResultTag(meta, _pendingInjectTags[i].Value);
                    _pendingInjectTags.RemoveAt(i);
                    break;
                }
            }

            item.Tag = meta;
            item.Child = grid;
            TranscriptPanel.Children.Add(item);
            _transcriptChars += text.Length;

            while (TranscriptPanel.Children.Count > 200)
            {
                var first = TranscriptPanel.Children[0] as FrameworkElement;
                var firstMeta = first != null ? first.Tag as TranscriptMeta : null;
                if (firstMeta != null) _transcriptChars -= firstMeta.Length;
                TranscriptPanel.Children.RemoveAt(0);
            }
            UpdateTranscriptStats();
            Dispatcher.BeginInvoke(new Action(() => { try { TranscriptScroll.ScrollToEnd(); } catch { } }), System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>把最近一条标签为「已输入」且文本匹配的记录改成实际结果（未输入 / 需管理员）；必须在 UI 线程调用。</summary>
        private void UpdateTranscriptTag(string recordText, string newTag)
        {
            string key = recordText ?? "";
            for (int i = TranscriptPanel.Children.Count - 1; i >= 0; i--)
            {
                var item = TranscriptPanel.Children[i] as Border;
                var meta = item != null ? item.Tag as TranscriptMeta : null;
                if (meta == null) continue;
                if (meta.Tag != "已输入") continue;
                if (!string.Equals(meta.Text, key, StringComparison.Ordinal)) continue;
                ApplyTranscriptResultTag(meta, newTag);
                return;
            }
            // 条目还没创建（反馈先到 UI 线程）：暂存，等 AddTranscriptItem 补上
            _pendingInjectTags.Add(new KeyValuePair<string, string>(key, newTag));
        }

        /// <summary>注入失败后把记录标签改成结果，并用警告色区分于成功的绿色「已输入」。</summary>
        private static void ApplyTranscriptResultTag(TranscriptMeta meta, string newTag)
        {
            if (meta == null) return;
            meta.Tag = newTag ?? "";
            if (meta.BadgeText != null) meta.BadgeText.Text = meta.Tag;
            if (meta.Badge != null)
            {
                Color fg = Color.FromRgb(0x7A, 0x52, 0x00);
                meta.Badge.Background = new SolidColorBrush(Color.FromArgb(0x26, 0xD9, 0xA8, 0x3C));
                meta.Badge.BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xD9, 0xA8, 0x3C));
                if (meta.BadgeText != null) meta.BadgeText.Foreground = new SolidColorBrush(fg);
            }
        }

        private void UpdateTranscriptStats()
        {
            StatCountText.Text = TranscriptPanel.Children.Count.ToString();
            StatCharsText.Text = Math.Max(0, _transcriptChars).ToString();
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            TranscriptPanel.Children.Clear();
            EmptyTranscript.Visibility = Visibility.Visible;
            _transcriptChars = 0;
            UpdateTranscriptStats();
        }

        private void BtnTest_Click(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            if (_recordingUi && _sessionIsTest && _engineState == EngineState.Recording)
            {
                StopDictation(false);
                return;
            }
            if (_engineState == EngineState.Loading)
            {
                ShowToast("模型还在加载中，请稍候…");
                return;
            }
            if (_engineState != EngineState.Ready)
            {
                ShowToast("请先安装并选择可用的模型与 Silero VAD");
                ShowModelsTab();
                return;
            }
            StartDictation(true);
        }
    }
}
