using System;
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
                _injector.EnqueueText(toSend, st.InjectMethod);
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
                Tag = text.Length,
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

            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x26, badgeColor.R, badgeColor.G, badgeColor.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, badgeColor.R, badgeColor.G, badgeColor.B)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(0),
                Padding = new Thickness(8, 1, 8, 2),
                Margin = new Thickness(12, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = tag,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(badgeColor),
                },
            };
            Grid.SetColumn(badge, 2);
            grid.Children.Add(badge);

            item.Child = grid;
            TranscriptPanel.Children.Add(item);
            _transcriptChars += text.Length;

            while (TranscriptPanel.Children.Count > 200)
            {
                var first = TranscriptPanel.Children[0] as FrameworkElement;
                if (first != null && first.Tag is int) _transcriptChars -= (int)first.Tag;
                TranscriptPanel.Children.RemoveAt(0);
            }
            UpdateTranscriptStats();
            Dispatcher.BeginInvoke(new Action(() => { try { TranscriptScroll.ScrollToEnd(); } catch { } }), System.Windows.Threading.DispatcherPriority.Background);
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
