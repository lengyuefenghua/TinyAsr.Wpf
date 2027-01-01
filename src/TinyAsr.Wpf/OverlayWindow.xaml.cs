using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TinyAsr.Wpf.Native;

namespace TinyAsr.Wpf
{
    /// <summary>
    /// 悬浮识别条：屏幕底部居中的像素方块麦克风，按住期间方块为红石录音色、松开回到石头灰，
    /// 说话时左右各三道声纹弧线随音量律动，识别文字实时显示在圆标上方并向上撑高。
    /// 不抢焦点、鼠标穿透、不进 Alt+Tab；只在听写期间显示，空闲不渲染。
    /// </summary>
    public partial class OverlayWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_NOOWNERZORDER = 0x0200;
        private const uint SWP_NOSENDCHANGING = 0x0400;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        private const double FadeInMs = 120;
        private const double FadeOutMs = 230;
        private const double FinalHoldMs = 1100;
        private const double NoFinalGraceMs = 260; // 没收到定稿时稍等片刻，避免和 Commit 的调度擦肩而过
        private const double TopmostReassertMs = 400; // 显示期间低频重新置顶，防止被别的置顶窗口盖住
        private const double DefaultHeight = 300; // 默认透明画布高度；内容超出时向上撑高，麦克风仍贴底
        private const double SpeechThresholdMin = 0.002; // 极安静设备的门限（RMS）
        private const double SpeechBoostMs = 550;        // 收到实时文字后强制点亮声纹的时间

        private static readonly Brush MicIdleFill = CreatePixelTile(Color.FromRgb(0xA9, 0xA9, 0xA9), Color.FromRgb(0xB8, 0xB8, 0xB8), Color.FromRgb(0x93, 0x93, 0x93));
        private static readonly Brush MicRecordingFill = CreatePixelTile(Color.FromRgb(0xC4, 0x3B, 0x2E), Color.FromRgb(0xD9, 0x56, 0x4A), Color.FromRgb(0x99, 0x2B, 0x20));
        private static readonly Brush MicIdleStroke = Freeze(new SolidColorBrush(Color.FromRgb(0x0E, 0x0C, 0x0A)));
        private static readonly Brush MicRecordingStroke = Freeze(new SolidColorBrush(Color.FromRgb(0x0E, 0x0C, 0x0A)));
        private static readonly Brush MicIdleIcon = Freeze(new SolidColorBrush(Color.FromRgb(0x23, 0x20, 0x1C)));
        private static readonly Brush MicRecordingIcon = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));

        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly DispatcherTimer _timer;
        private readonly UIElement[] _arcs;
        private readonly ScaleTransform[] _arcScales;

        private bool _active;          // 一次听写流程进行中（显示或淡出中）
        private bool _released;        // 触发键已松开：声纹动画停止
        private bool _completed;       // 本次会话已结束（Complete 已调用）：此时才允许启动淡出计时
        private bool _hasFinal;        // 已收到定稿（长按中途也可能收到，仅代表当前气泡显示的是定稿）
        private double _shownAt;
        private double _fadeStart = -1;
        private double _autoFadeAt = -1;
        private double _lastTickAt;
        private double _lastTopmostAssertAt = -1;
        private double _phase;
        private double _smoothedLevel;
        private double _noiseFloor = 0.003;
        private double _speakBoostUntil = -1;
        private string _lastText = "";
        private readonly List<string> _finalLines = new List<string>(); // 本次按下到抬起期间已定稿的句子（一句一行）
        private string _partialText = "";                                // 当前未定稿的实时文本（显示在所有定稿行之后）
        private IntPtr _hwnd;
        private IntPtr _lastForeground;

        /// <summary>当前麦克风电平（RMS，0~1）；由主窗口提供。</summary>
        public Func<double> LevelProvider { get; set; }

        public OverlayWindow()
        {
            InitializeComponent();
            _arcs = new UIElement[] { ArcL1, ArcL2, ArcL3, ArcR1, ArcR2, ArcR3 };
            _arcScales = new ScaleTransform[] { ArcL1Scale, ArcL2Scale, ArcL3Scale, ArcR1Scale, ArcR2Scale, ArcR3Scale };
            _timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(33)
            };
            _timer.Tick += (s, e) => OnTick();
            SourceInitialized += OnSourceInitialized;
            IsVisibleChanged += (s, e) => { if (IsVisible) Reposition(); };
            // 跨屏后 WPF 更新 DPI：等布局刷新后再按新 DPI 重新定位
            DpiChanged += (s, e) =>
            {
                if (IsVisible) Dispatcher.BeginInvoke(new Action(Reposition), DispatcherPriority.Loaded);
            };
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            int ex = Win32.GetWindowLong(_hwnd, GWL_EXSTYLE);
            // 鼠标穿透 + 不进入 Alt+Tab + 永不激活（关键：保证 Ctrl+V 仍落在目标窗口）
            Win32.SetWindowLong(_hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        }

        // ---------------- 对外状态接口（均在 UI 线程调用） ----------------

        /// <summary>开始一次听写：显示红石录音方块，清空文字与声纹。</summary>
        public void Begin()
        {
            _active = true;
            _released = false;
            _completed = false;
            _hasFinal = false;
            _fadeStart = -1;
            _autoFadeAt = -1;
            _lastText = "";
            _finalLines.Clear();
            _partialText = "";
            _smoothedLevel = 0;
            _noiseFloor = 0.003;
            _speakBoostUntil = -1;
            _phase = 0;
            BubbleText.Text = "";
            BubbleHost.Visibility = Visibility.Collapsed;
            Height = DefaultHeight;
            HideArcs();
            SetRecordingLook(true);
            MicScale.ScaleX = MicScale.ScaleY = 1.0;
            RootPanel.Opacity = 0;
            _shownAt = _clock.Elapsed.TotalMilliseconds;
            _lastTickAt = _shownAt;

            // 窗口级 Opacity 只用来遮住“定位前”的那一帧，避免在旧位置闪现
            Opacity = 0;
            if (!IsVisible) Show();
            UpdateLayout();
            Reposition();
            _lastForeground = Win32.GetForegroundWindow();
            _lastTopmostAssertAt = _shownAt;
            Opacity = 1;
            if (!_timer.IsEnabled) _timer.Start();
        }

        /// <summary>
        /// 实时识别文本（partial）：显示在所有已定稿行之后（定稿换行，当前句跟在下一行）。
        /// 空字符串只清掉当前未定稿行；已定稿的句子保留到会话结束。
        /// </summary>
        public void SetText(string text)
        {
            if (!_active) return;
            text = (text ?? "").Trim();
            if (text.Length == 0)
            {
                _speakBoostUntil = -1;
                if (_completed || _fadeStart >= 0) return;
                if (_partialText.Length == 0) return;
                _partialText = "";
                RenderBubble();
                return;
            }
            if (_completed || _fadeStart >= 0) return; // 会话结束流程开始后不再接受实时文本
            _hasFinal = false;
            // 引擎能出实时文字就说明检测到了说话：同时点亮声纹，避免小音量时完全没动画
            _speakBoostUntil = _clock.Elapsed.TotalMilliseconds + SpeechBoostMs;
            if (text == _partialText && BubbleHost.Visibility == Visibility.Visible) return;
            _partialText = text;
            RenderBubble();
        }

        /// <summary>
        /// 收到一句定稿（长按中途分句也会触发）：追加到气泡（一句一行），清掉当前实时行；
        /// 方块保持录音色，不启动淡出。会话结束由 Complete() 负责。
        /// </summary>
        public void Commit(string text)
        {
            if (!_active || _fadeStart >= 0) return;
            _hasFinal = true;
            _speakBoostUntil = -1;
            if (RootPanel.Opacity < 1) RootPanel.Opacity = 1;
            text = (text ?? "").Trim();
            if (text.Length > 0)
            {
                _finalLines.Add(text);
                _partialText = "";
                RenderBubble();
            }
            if (_completed)
            {
                // Complete 先到（无定稿 grace 期间才收到最终定稿）：改为停留后淡出
                _autoFadeAt = _clock.Elapsed.TotalMilliseconds + FinalHoldMs;
            }
        }

        // ---------------- 气泡文本：本次按下到抬起的全部内容（定稿逐行累积） ----------------

        private string ComposeBubbleText()
        {
            if (_finalLines.Count == 0) return _partialText;
            string head = string.Join("\n", _finalLines);
            return _partialText.Length > 0 ? head + "\n" + _partialText : head;
        }

        private void RenderBubble()
        {
            string text = ComposeBubbleText();
            if (text.Length == 0)
            {
                _lastText = "";
                if (BubbleText.Text.Length > 0) BubbleText.Text = "";
                if (BubbleHost.Visibility != Visibility.Collapsed) BubbleHost.Visibility = Visibility.Collapsed;
                FitWindowHeight();
                return;
            }
            if (text != _lastText)
            {
                _lastText = text;
                BubbleText.Text = text;
            }
            if (BubbleHost.Visibility != Visibility.Visible) BubbleHost.Visibility = Visibility.Visible;
            FitWindowHeight();
        }

        /// <summary>
        /// 气泡行数增加时把窗口向上撑高（麦克风固定在底部不动）；内容减少时收回默认 300 高度。
        /// 上限为当前前台窗口所在屏幕的工作区高度，极端长文本超出时仍以底部最新内容为准。
        /// </summary>
        private void FitWindowHeight()
        {
            double needed = DefaultHeight;
            if (BubbleHost.Visibility == Visibility.Visible)
            {
                // 先让当前文本完成布局：气泡底部对齐麦克风上方，行数多时 BubbleHost 会向上溢出窗口，
                // ActualHeight 仍是完整内容高度（不会被窗口高度裁掉）。
                UpdateLayout();
                needed = RootPanel.Margin.Top + RootPanel.Margin.Bottom + MicHost.Height
                    + BubbleHost.ActualHeight + BubbleHost.Margin.Bottom + 1;
            }
            double maxHeight = 0;
            try
            {
                var source = PresentationSource.FromVisual(this);
                double dpiY = 1.0;
                if (source != null && source.CompositionTarget != null && source.CompositionTarget.TransformToDevice.M22 > 0)
                    dpiY = source.CompositionTarget.TransformToDevice.M22;
                IntPtr fg = Win32.GetForegroundWindow();
                var screen = fg != IntPtr.Zero ? System.Windows.Forms.Screen.FromHandle(fg) : System.Windows.Forms.Screen.PrimaryScreen;
                if (screen != null) maxHeight = screen.WorkingArea.Height / dpiY - 24;
            }
            catch { }
            if (maxHeight < DefaultHeight) maxHeight = DefaultHeight;
            double target = Math.Max(DefaultHeight, Math.Min(needed, maxHeight));
            if (Math.Abs(Height - target) > 0.5)
            {
                Height = target;
                UpdateLayout();
                Reposition();
            }
        }

        /// <summary>触发键松开：方块回到石头灰、声纹停止，保留画面等待定稿。</summary>
        public void Release()
        {
            if (!_active) return;
            _released = true;
            SetRecordingLook(false);
        }

        /// <summary>一次听写结束（引擎回到就绪 / 出错）：有定稿则停留约 1 秒后淡出，否则直接进入淡出。</summary>
        public void Complete()
        {
            if (!_active) return;
            _completed = true;
            _released = true;
            SetRecordingLook(false);
            double now = _clock.Elapsed.TotalMilliseconds;
            if (_hasFinal)
            {
                if (_autoFadeAt < 0) _autoFadeAt = now + FinalHoldMs;
            }
            else if (_autoFadeAt < 0)
            {
                _autoFadeAt = now + NoFinalGraceMs;
            }
        }

        /// <summary>取消（Esc / 组合键 / 关闭悬浮条）：立即淡出，不显示任何取消文案。</summary>
        public void Cancel()
        {
            if (!_active) return;
            _completed = true;
            _released = true;
            SetRecordingLook(false);
            StartFadeOut();
        }

        private void StartFadeOut()
        {
            if (_fadeStart < 0) _fadeStart = _clock.Elapsed.TotalMilliseconds;
        }

        // ---------------- 录音状态配色 ----------------

        private static Brush Freeze(Brush b)
        {
            b.Freeze();
            return b;
        }

        // 16×16 像素方块材质：底色 + 亮噪点 + 暗噪点（原创矢量平铺，不引用任何外部贴图）
        private static Brush CreatePixelTile(Color baseColor, Color lightColor, Color darkColor)
        {
            var group = new DrawingGroup();
            var fill = new GeometryDrawing { Brush = new SolidColorBrush(baseColor), Geometry = new RectangleGeometry(new Rect(0, 0, 16, 16)) };
            var light = new GeometryDrawing
            {
                Brush = new SolidColorBrush(lightColor),
                Geometry = new GeometryGroup
                {
                    Children =
                    {
                        new RectangleGeometry(new Rect(2, 2, 2, 2)),
                        new RectangleGeometry(new Rect(10, 6, 2, 2)),
                        new RectangleGeometry(new Rect(4, 12, 2, 2)),
                        new RectangleGeometry(new Rect(14, 14, 2, 2)),
                        new RectangleGeometry(new Rect(6, 0, 2, 2)),
                    }
                }
            };
            var dark = new GeometryDrawing
            {
                Brush = new SolidColorBrush(darkColor),
                Geometry = new GeometryGroup
                {
                    Children =
                    {
                        new RectangleGeometry(new Rect(8, 0, 2, 2)),
                        new RectangleGeometry(new Rect(14, 10, 2, 2)),
                        new RectangleGeometry(new Rect(6, 14, 2, 2)),
                        new RectangleGeometry(new Rect(0, 8, 2, 2)),
                        new RectangleGeometry(new Rect(10, 10, 2, 2)),
                    }
                }
            };
            group.Children.Add(fill);
            group.Children.Add(light);
            group.Children.Add(dark);
            var brush = new DrawingBrush
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 16, 16),
                ViewportUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None,
                Drawing = group,
            };
            brush.Freeze();
            return brush;
        }

        private void SetRecordingLook(bool recording)
        {
            MicBadge.Background = recording ? MicRecordingFill : MicIdleFill;
            MicBadge.BorderBrush = recording ? MicRecordingStroke : MicIdleStroke;
            MicBadge.BorderThickness = new Thickness(2.5);
            if (MicIcon != null) MicIcon.Stroke = recording ? MicRecordingIcon : MicIdleIcon;
        }

        // ---------------- 动画（33 ms 定时器，仅显示期间运行） ----------------

        private void OnTick()
        {
            if (!_active)
            {
                _timer.Stop();
                return;
            }
            double now = _clock.Elapsed.TotalMilliseconds;
            double dt = Math.Max(0.0, Math.Min(0.1, (now - _lastTickAt) / 1000.0));
            _lastTickAt = now;
            TrackForeground(now);

            if (_fadeStart >= 0)
            {
                double k = (now - _fadeStart) / FadeOutMs;
                RootPanel.Opacity = Math.Max(0, 1 - k);
                if (k >= 1)
                {
                    HideCore();
                    return;
                }
            }
            else
            {
                double k = (now - _shownAt) / FadeInMs;
                RootPanel.Opacity = Math.Min(1, Math.Max(0, k));
                if (_autoFadeAt > 0 && now >= _autoFadeAt) StartFadeOut();
            }

            double level = 0;
            try
            {
                var provider = LevelProvider;
                if (provider != null) level = provider();
            }
            catch { }
            if (level < 0) level = 0;
            if (level > 1) level = 1;
            _smoothedLevel = Math.Max(level, _smoothedLevel * 0.86);

            // 自适应底噪：安静时较快跟随下降，有声音时只缓慢抬升
            if (_active && !_released && _fadeStart < 0)
            {
                if (level < _noiseFloor) _noiseFloor += (level - _noiseFloor) * 0.15;
                else _noiseFloor += (level - _noiseFloor) * 0.003;
            }
            double gate = Math.Max(SpeechThresholdMin, _noiseFloor * 2.0);
            bool boosted = now < _speakBoostUntil;
            bool speaking = _active && !_released && _fadeStart < 0 && (_smoothedLevel > gate || boosted);
            if (speaking)
            {
                double norm = (_smoothedLevel - gate * 0.4) / 0.03;
                if (norm < 0) norm = 0;
                else if (norm > 1) norm = 1;
                double energy = Math.Max(boosted ? 0.6 : 0.3, norm);
                _phase += dt * (1.15 + energy * 0.9);
                if (_phase > 1000) _phase -= 1000;
                UpdateArcs(_phase, energy);
                MicScale.ScaleX = MicScale.ScaleY = 1.0 + energy * 0.04;
            }
            else
            {
                _phase = 0;
                HideArcs();
                MicScale.ScaleX = MicScale.ScaleY = 1.0;
            }
        }

        private void UpdateArcs(double phase, double energy)
        {
            // 左右各三道弧线（内 / 中 / 外）：亮度与缩放依次波动，整体始终清晰可见
            double opacityFactor = 0.80 + 0.20 * energy;
            double extraScale = energy * 0.035;
            for (int i = 0; i < 3; i++)
            {
                double p = phase - i * 0.24;
                p -= Math.Floor(p);
                double pulse = 0.5 + 0.5 * Math.Cos(Math.PI * 2 * p);
                double opacity = (0.42 + 0.58 * pulse) * opacityFactor;
                double s = 0.94 + 0.10 * pulse + extraScale;
                SetArc(_arcs[i], _arcScales[i], opacity, s);
                SetArc(_arcs[i + 3], _arcScales[i + 3], opacity, s);
            }
        }

        private static void SetArc(UIElement arc, ScaleTransform scale, double opacity, double s)
        {
            arc.Opacity = opacity;
            scale.ScaleX = s;
            scale.ScaleY = s;
        }

        private void HideArcs()
        {
            for (int i = 0; i < _arcs.Length; i++)
            {
                _arcs[i].Opacity = 0;
                _arcScales[i].ScaleX = 1;
                _arcScales[i].ScaleY = 1;
            }
        }

        private void HideCore()
        {
            _timer.Stop();
            _active = false;
            _released = false;
            _completed = false;
            _hasFinal = false;
            _fadeStart = -1;
            _autoFadeAt = -1;
            _lastForeground = IntPtr.Zero;
            _lastTopmostAssertAt = -1;
            _smoothedLevel = 0;
            _speakBoostUntil = -1;
            _lastText = "";
            _finalLines.Clear();
            _partialText = "";
            BubbleText.Text = "";
            BubbleHost.Visibility = Visibility.Collapsed;
            Height = DefaultHeight;
            RootPanel.Opacity = 0;
            HideArcs();
            SetRecordingLook(false);
            MicScale.ScaleX = MicScale.ScaleY = 1.0;
            Hide();
        }

        // ---------------- 定位与置顶 ----------------

        /// <summary>
        /// 悬浮条显示期间跟随前台窗口：
        /// 前台窗口变化时重新定位到它所在的屏幕并重新置顶；其余时间低频重新 assert 顶置，
        /// 避免别的置顶窗口在两次切换之间冒出来盖住。全程不激活窗口、不抢焦点。
        /// </summary>
        private void TrackForeground(double now)
        {
            IntPtr fg = Win32.GetForegroundWindow();
            if (fg != _lastForeground)
            {
                _lastForeground = fg;
                if (fg != IntPtr.Zero)
                {
                    Reposition(); // 自带 SetWindowPos(HWND_TOPMOST) 与 SWP_NOACTIVATE
                }
                else
                {
                    AssertTopmost();
                }
                _lastTopmostAssertAt = now;
                return;
            }
            if (_lastTopmostAssertAt < 0 || now - _lastTopmostAssertAt >= TopmostReassertMs)
            {
                AssertTopmost();
                _lastTopmostAssertAt = now;
            }
        }

        private void AssertTopmost()
        {
            if (_hwnd == IntPtr.Zero || !IsVisible) return;
            try
            {
                Win32.SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOSENDCHANGING);
            }
            catch
            {
                // 置顶失败不影响听写本身
            }
        }

        private void Reposition()
        {
            if (!IsVisible || _hwnd == IntPtr.Zero) return;
            try
            {
                var source = PresentationSource.FromVisual(this);
                if (source == null || source.CompositionTarget == null) return;
                Matrix m = source.CompositionTarget.TransformToDevice;
                double dpiX = m.M11 > 0 ? m.M11 : 1.0;
                double dpiY = m.M22 > 0 ? m.M22 : 1.0;

                // 麦克风圆心在当前窗口中的位置（DIP → 物理像素）
                Point center = MicHost.TranslatePoint(new Point(MicHost.ActualWidth / 2.0, MicHost.ActualHeight / 2.0), this);
                double micX = center.X * dpiX;
                double micY = center.Y * dpiY;

                IntPtr fg = Win32.GetForegroundWindow();
                var screen = fg != IntPtr.Zero ? System.Windows.Forms.Screen.FromHandle(fg) : System.Windows.Forms.Screen.PrimaryScreen;
                var wa = screen.WorkingArea; // 物理像素

                int targetX = wa.Left + wa.Width / 2;
                int targetY = wa.Bottom - (int)Math.Round(90 * dpiY); // 麦克风底边距工作区底边 64px（半径 26px）
                int x = (int)Math.Round(targetX - micX);
                int y = (int)Math.Round(targetY - micY);

                // 极窄屏幕或文字很宽时，保证整个悬浮条留在工作区内
                int winW = (int)Math.Round(ActualWidth * dpiX);
                int winH = (int)Math.Round(ActualHeight * dpiY);
                if (x + winW > wa.Right) x = wa.Right - winW;
                if (x < wa.Left) x = wa.Left;
                if (y < wa.Top) y = wa.Top;

                Win32.SetWindowPos(_hwnd, HWND_TOPMOST, x, y, 0, 0,
                    SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOSENDCHANGING);
            }
            catch
            {
                // 定位失败不影响听写本身
            }
        }
    }
}
