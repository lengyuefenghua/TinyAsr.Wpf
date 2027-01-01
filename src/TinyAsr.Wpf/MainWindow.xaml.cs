using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TinyAsr.Wpf.Models;
using TinyAsr.Wpf.Native;
using TinyAsr.Wpf.Services;

namespace TinyAsr.Wpf
{
    public partial class MainWindow : Window
    {
        private readonly AppSettings _settings;
        private readonly AsrEngine _engine;
        private readonly TextInjector _injector;
        private readonly TriggerService _trigger;
        private readonly AudioCapture _mic;
        private readonly TrayService _tray;
        private OverlayWindow _overlay;
        private UpdateWindow _updateWindow;
        private AdminPromptWindow _adminPromptWindow;
        private UpdateInfo _availableUpdate;
        private bool _checkingUpdate;
        private bool _adminPromptShownThisRun;
        private bool _adminNeededReminder;
        private bool _trayMinimizeHintShown;

        private readonly DispatcherTimer _toastTimer;
        private readonly DispatcherTimer _pollTimer;
        private readonly DispatcherTimer _meterTimer;
        private readonly DispatcherTimer _updateTimer;
        private readonly Random _rng = new Random();

        private bool _uiReady;
        private bool _applying;
        private bool _cleanedUp;
        private bool _exiting;
        private string _modelDir;
        private EngineState _engineState = EngineState.NoModel;

        // 录音 / 试听状态
        private volatile bool _recordingUi;
        private volatile bool _sessionIsTest;
        private volatile bool _sessionPreviewOnly;
        private volatile string _lastTypedTarget = "";
        private volatile string _partialText = "";
        private bool _capturingTrigger;

        public MainWindow()
        {
            InitializeComponent();

            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            StateChanged += MainWindow_StateChanged;

            _settings = AppSettings.Load();
            _settings.Normalize();
            _modelDir = _settings.ResolveModelDir();
            try { System.IO.Directory.CreateDirectory(_modelDir); } catch { }

            _engine = new AsrEngine();
            _injector = new TextInjector();
            _trigger = new TriggerService { CustomVk = _settings.CustomTriggerVk, TriggerKey = _settings.Trigger, SpaceThresholdMs = _settings.SpaceThresholdMs };
            _mic = new AudioCapture();
            _tray = new TrayService();

            // 事件订阅
            _engine.StateChanged += Engine_StateChanged;
            _engine.PartialReceived += Engine_PartialReceived;
            _engine.CommitReceived += Engine_CommitReceived;
            _engine.LangsChanged += Engine_LangsChanged;
            _injector.Feedback += Injector_Feedback;
            _trigger.Signaled += Trigger_Signaled;
            _trigger.Failed += Trigger_Failed;
            _trigger.KeyCaptured += vk => Dispatcher.BeginInvoke(new Action(() => OnTriggerKeyCaptured(vk)));
            _mic.FrameReady += Mic_FrameReady;
            _tray.ShowRequested += () => Dispatcher.BeginInvoke(new Action(ShowMainWindow));
            _tray.ToggleRequested += () => Dispatcher.BeginInvoke(new Action(ToggleDictationFromTray));
            _tray.CheckUpdateRequested += () => Dispatcher.BeginInvoke(new Action(() => CheckForUpdates(true)));
            _tray.ExitRequested += () => Dispatcher.BeginInvoke(new Action(ExitApplication));

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
            _toastTimer.Tick += (s, e) => { _toastTimer.Stop(); ToastBorder.Visibility = Visibility.Collapsed; };

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _pollTimer.Tick += (s, e) =>
            {
                if (!_recordingUi) TargetText.Text = Win32.DescribeForegroundWindow();
            };

            _meterTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(70) };
            _meterTimer.Tick += (s, e) => UpdateMeter();

            // 启动后延迟几秒自动检查一次更新；只查版本，不打断启动流程
            _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _updateTimer.Tick += (s, e) => { _updateTimer.Stop(); CheckForUpdates(false); };

            InitMeter();

            try
            {
                var ver = Assembly.GetExecutingAssembly().GetName().Version;
                AboutVersionText.Text = ver != null ? (ver.Major + "." + ver.Minor + "." + ver.Build) : "0.1.0";
            }
            catch { }
            try
            {
                AboutEngineText.Text = "tinyasr C API · version " + TinyAsrNative.Version();
            }
            catch (Exception ex)
            {
                AboutEngineText.Text = "tinyasr.dll 加载失败";
                ShowToast("无法加载 tinyasr.dll：" + ex.Message);
            }

            _uiReady = true;
            ApplySettingsToUi();
            RefreshModelUi();
            UpdateRuntimeUi();
        }

        // ==================== 生命周期 ====================

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1;
                Win32.DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
                int corner = 2; // DWMWCP_ROUND
                Win32.DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
            }
            catch { }
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            _pollTimer.Start();
            _meterTimer.Start();
            TargetText.Text = Win32.DescribeForegroundWindow();

            int micIndex = ResolveSavedMicrophone();
            if (_settings.MicrophoneIndex != micIndex)
            {
                _settings.MicrophoneIndex = micIndex;
                if (micIndex < 0) _settings.MicrophoneName = "";
                _settings.Save();
            }
            bool micOk = _mic.Start(micIndex, out string micError);
            if (!micOk && micIndex >= 0)
            {
                // 选定的麦克风失效（被拔出 / 被占用 / 索引变化）：回退到系统默认输入设备
                _settings.MicrophoneIndex = -1;
                _settings.MicrophoneName = "";
                _settings.Save();
                micOk = _mic.Start(-1, out micError);
                if (micOk) ShowToast("所选麦克风不可用，已回退到系统默认输入设备");
            }
            if (micOk)
            {
                RtMicText.Text = _mic.DeviceLabel;
            }
            else
            {
                RtMicText.Text = "不可用";
                ShowToast("麦克风打开失败：" + (micError ?? "未知错误"));
            }

            _trigger.Start();
            if (!string.IsNullOrEmpty(_trigger.LastError)) ShowToast(_trigger.LastError);

            // 修正开机启动方式（程序移动过目录 / 管理员模式切换后，把启动项同步为当前路径与权限方案）
            try { Task.Run(() => StartupService.SyncOnStartup(_settings.AutoStart, _settings.RunAsAdmin)); } catch { }

            if (App.ElevationDeclined && !App.StartMinimized)
            {
                ShowToast("未获得管理员权限：当前以标准权限运行，无法向管理员窗口输入文字");
            }

            LoadCurrentModel();
            UpdateRuntimeUi();
            EvaluateOnboardingOnStartup();
            _updateTimer.Start();
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            if (_exiting) return;
            if (_settings.CloseToTray)
            {
                e.Cancel = true;
                if (_setupDownloading) CancelSetupDownload();
                Hide();
                // 每次运行只在首次关闭到托盘时弹气泡提示，之后静默收起
                if (!_trayMinimizeHintShown)
                {
                    _trayMinimizeHintShown = true;
                    _tray.ShowBalloon("随声听写", "已最小化到托盘，右键托盘图标可退出。");
                }
            }
            else
            {
                _exiting = true;
                Cleanup();
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            Cleanup();
            base.OnClosed(e);
            try { Application.Current.Shutdown(); } catch { }
        }

        private void Cleanup()
        {
            if (_cleanedUp) return;
            _cleanedUp = true;
            try { _settings.Save(); } catch { }
            try { _toastTimer.Stop(); } catch { }
            try { _pollTimer.Stop(); } catch { }
            try { _meterTimer.Stop(); } catch { }
            try { _updateTimer.Stop(); } catch { }
            try
            {
                if (_updateWindow != null)
                {
                    _updateWindow.Close();
                    _updateWindow = null;
                }
            }
            catch { }
            try
            {
                if (_adminPromptWindow != null)
                {
                    _adminPromptWindow.Close();
                    _adminPromptWindow = null;
                }
            }
            catch { }
            foreach (var cts in _downloadCts.Values) { try { cts.Cancel(); } catch { } }
            if (_vadCts != null) { try { _vadCts.Cancel(); } catch { } }
            if (_setupCts != null) { try { _setupCts.Cancel(); } catch { } }
            try
            {
                if (_overlay != null)
                {
                    _overlay.LevelProvider = null;
                    _overlay.Close();
                    _overlay = null;
                }
            }
            catch { }
            try { _trigger.Dispose(); } catch { }
            try { _mic.Dispose(); } catch { }
            try { _engine.Dispose(); } catch { }
            try { _injector.Dispose(); } catch { }
            try { _tray.Dispose(); } catch { }
        }

        private void ExitApplication()
        {
            _exiting = true;
            if (_engine.State == EngineState.Recording) _engine.EndSession(true);
            Cleanup();
            try { Close(); } catch { }
            try { Application.Current.Shutdown(); } catch { }
        }

        public void ShowMainWindow()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            try { Topmost = true; Topmost = false; } catch { }
            Focus();
            EvaluateOnboardingOnShow();
        }

        public void ShowError(string message)
        {
            ShowToast(message);
        }

        private void ShowToast(string message)
        {
            if (!_uiReady) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action<string>(ShowToast), message);
                return;
            }
            string text = message ?? "";
            ToastText.Text = text;
            ToastBorder.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            // 长提示多留一点阅读时间：短提示 2.8 秒，长提示按字数延长，最长约 5.2 秒
            int ms = Math.Min(5200, Math.Max(2800, 2200 + text.Length * 70));
            _toastTimer.Interval = TimeSpan.FromMilliseconds(ms);
            _toastTimer.Start();
        }

        // ==================== 标题栏 ====================

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                return;
            }
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void BtnMin_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void BtnMax_Click(object sender, RoutedEventArgs e)
        {
            ToggleMaximize();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            if (MaxGlyph != null)
            {
                MaxGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            }
        }

        // ==================== 导航 ====================

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            var rb = sender as RadioButton;
            if (rb == null) return;
            string tab = rb.Tag as string ?? "dictation";
            ViewDictation.Visibility = tab == "dictation" ? Visibility.Visible : Visibility.Collapsed;
            ViewModels.Visibility = tab == "models" ? Visibility.Visible : Visibility.Collapsed;
            ViewSettings.Visibility = tab == "settings" ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ShowTab(string tab)
        {
            if (tab == "models") NavModels.IsChecked = true;
            else if (tab == "settings") NavSettings.IsChecked = true;
            else NavDictation.IsChecked = true;
        }

        public void ShowModelsTab()
        {
            ShowTab("models");
        }

        // ==================== 设置 <-> 界面 ====================

        private string TriggerDisplayName(string trigger)
        {
            switch (trigger)
            {
                case "ralt": return "右 Alt";
                case "menu": return "菜单键";
                case "space": return "空格";
                case "custom": return TriggerService.KeyDisplayName(_settings.CustomTriggerVk);
                default: return "右 Ctrl";
            }
        }

        private void ApplySettingsToUi()
        {
            _applying = true;
            try
            {
                _settings.Normalize();
                SetCheckedByTag(new[] { QuickRctrl, QuickRalt, QuickMenu, QuickSpace, QuickCustom }, _settings.Trigger);
                SetCheckedByTag(new RadioButton[] { SetRctrl, SetRalt, SetMenu, SetSpace, SetCustom }, _settings.Trigger);
                UpdateCustomKeyUi();

                int th = NearestOption(_settings.SpaceThresholdMs, new[] { 300, 350, 400, 500 });
                _settings.SpaceThresholdMs = th;
                SetCheckedByTag(new [] { QuickT300, QuickT350, QuickT400, QuickT500 }, th.ToString());
                SetCheckedByTag(new [] { SetT300, SetT350, SetT400, SetT500 }, th.ToString());

                if (_settings.InjectMethod == "keysym") QuickKeysym.IsChecked = true;
                else if (_settings.InjectMethod == "paste") QuickPaste.IsChecked = true;
                else { QuickKeysym.IsChecked = false; QuickPaste.IsChecked = false; }
                SetCheckedByTag(new[] { SetKeysym, SetPaste, SetClipboard }, _settings.InjectMethod);
                SetCheckedByTag(new[] { WizardInjectKeysym, WizardInjectPaste, WizardInjectClipboard }, _settings.InjectMethod);

                QuickTrailingSwitch.IsChecked = _settings.AppendSpace;
                SetTrailingSwitch.IsChecked = _settings.AppendSpace;
                QuickHideSwitch.IsChecked = _settings.HideOnStart;
                SetHideSwitch.IsChecked = _settings.HideOnStart;
                QuickOverlaySwitch.IsChecked = _settings.ShowOverlay;
                SetOverlaySwitch.IsChecked = _settings.ShowOverlay;
                QuickFillerSwitch.IsChecked = _settings.FilterFillers;
                SetFillerSwitch.IsChecked = _settings.FilterFillers;
                SetCloseTraySwitch.IsChecked = _settings.CloseToTray;
                SetAutoStartSwitch.IsChecked = _settings.AutoStart;
                SetAdminSwitch.IsChecked = _settings.RunAsAdmin;
                if (_engine != null) _engine.FilterFillers = _settings.FilterFillers;

                int threads = NearestOption(_settings.Threads, new[] { 2, 4, 6, 8 });
                _settings.Threads = threads;
                SetCheckedByTag(new[] { SetThread2, SetThread4, SetThread6, SetThread8 }, threads.ToString());
                SetCheckedByTag(new[] { SrcAuto, SrcMirror, SrcOfficial }, _settings.ModelSource);
                SetCheckedByTag(new[] { WizardSrcAuto, WizardSrcMirror, WizardSrcOfficial }, _settings.ModelSource);

                RebuildMicOptions();
            }
            finally
            {
                _applying = false;
            }
            UpdateTriggerUi();
            UpdateStartupUi();
            UpdateRuntimeUi();
        }

        private static int NearestOption(int value, int[] options)
        {
            int best = options[0];
            int diff = Math.Abs(value - best);
            foreach (int o in options)
            {
                int d = Math.Abs(value - o);
                if (d < diff) { diff = d; best = o; }
            }
            return best;
        }

        private static void SetCheckedByTag(RadioButton[] buttons, string tag)
        {
            foreach (var b in buttons)
            {
                bool on = string.Equals(b.Tag as string, tag, StringComparison.OrdinalIgnoreCase);
                if (on) b.IsChecked = true;
                else if (b.IsChecked == true) b.IsChecked = false;
            }
        }

        private void UpdateTriggerUi()
        {
            string trig = _settings.Trigger;
            HeroKeyText.Text = TriggerDisplayName(trig);
            ThresholdRow.IsEnabled = trig == "space";
            ThresholdRow.Opacity = trig == "space" ? 1.0 : 0.42;
            if (!_recordingUi) UpdateIdleHeroText();
        }

        private void UpdateIdleHeroText()
        {
            HeroEyebrow.Text = "按住说话 · GLOBAL TRIGGER";
            if (_settings.Trigger == "space")
            {
                HeroSubText.Text = "长按超过 " + _settings.SpaceThresholdMs + " ms 开始录音，松开结束 · 短按仍是空格 · Esc 取消";
            }
            else
            {
                HeroSubText.Text = "松开后自动输入到当前窗口 · 按 Esc 取消本次听写";
            }
        }

        private void SaveSettings(bool applyTrigger = false)
        {
            _settings.Save();
            if (applyTrigger)
            {
                _trigger.CustomVk = _settings.CustomTriggerVk;
                _trigger.TriggerKey = _settings.Trigger;
                _trigger.SpaceThresholdMs = _settings.SpaceThresholdMs;
                UpdateTriggerUi();
            }
            UpdateRuntimeUi();
        }

        private void QuickTrigger_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            if (rb == null || rb.Tag == null) return;
            string trig = rb.Tag as string;
            if (trig == "custom" && !TriggerService.IsCustomKeyAllowed(_settings.CustomTriggerVk))
            {
                // 还没有自定义按键：撤销快捷区的勾选，跳到设置页进入按键捕获
                RevertTriggerRadios();
                ShowTab("settings");
                BeginTriggerCapture();
                return;
            }
            ApplyTriggerChoice(trig);
        }

        private void SetTrigger_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            if (rb == null || rb.Tag == null) return;
            string trig = rb.Tag as string;
            if (trig == "custom" && !TriggerService.IsCustomKeyAllowed(_settings.CustomTriggerVk))
            {
                BeginTriggerCapture();
                return;
            }
            ApplyTriggerChoice(trig);
        }

        // ==================== 触发键：自定义与按键捕获 ====================

        private void BtnCaptureTrigger_Click(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            if (_capturingTrigger)
            {
                CancelTriggerCapture();
                return;
            }
            BeginTriggerCapture();
        }

        private void ApplyTriggerChoice(string trig)
        {
            if (_capturingTrigger)
            {
                _capturingTrigger = false;
                _captureFromWizard = false;
                _trigger.CancelCapture();
            }
            _settings.Trigger = TriggerService.Normalize(trig);
            if (_settings.Trigger == "custom" && !TriggerService.IsCustomKeyAllowed(_settings.CustomTriggerVk))
            {
                _settings.Trigger = "rctrl";
            }
            SyncTriggerRadios();
            SaveSettings(true);
            UpdateCustomKeyUi();
        }

        private void SyncTriggerRadios()
        {
            _applying = true;
            SetCheckedByTag(new RadioButton[] { QuickRctrl, QuickRalt, QuickMenu, QuickSpace, QuickCustom }, _settings.Trigger);
            SetCheckedByTag(new[] { SetRctrl, SetRalt, SetMenu, SetSpace, SetCustom }, _settings.Trigger);
            SetCheckedByTag(new[] { WizardTrigRctrl, WizardTrigRalt, WizardTrigMenu, WizardTrigSpace }, _settings.Trigger);
            _applying = false;
        }

        private void RevertTriggerRadios()
        {
            SyncTriggerRadios();
            UpdateCustomKeyUi();
        }

        private void BeginTriggerCapture(bool fromWizard = false)
        {
            if (_capturingTrigger || !_uiReady) return;
            if (_recordingUi || _engineState == EngineState.Recording || _engineState == EngineState.Loading)
            {
                ShowToast("录音或加载中不能更改触发键");
                if (!fromWizard) RevertTriggerRadios();
                return;
            }
            _capturingTrigger = true;
            _captureFromWizard = fromWizard;
            _trigger.BeginCapture();
            // 捕获期间先勾选「自定义按键」，让用户看清正在设置；取消时会恢复原触发键的选中状态
            if (!fromWizard)
            {
                _applying = true;
                SetCustom.IsChecked = true;
                _applying = false;
            }
            UpdateCustomKeyUi();
            ShowToast("请按下要使用的触发键（键盘按键或鼠标侧键 / 中键，Esc 取消）");
        }

        private void CancelTriggerCapture()
        {
            if (!_capturingTrigger) return;
            _capturingTrigger = false;
            _captureFromWizard = false;
            _trigger.CancelCapture();
            RevertTriggerRadios();
            ShowToast("已取消自定义触发键");
        }

        private void OnTriggerKeyCaptured(int vk)
        {
            if (!_capturingTrigger) return;
            if (vk == TriggerService.VkEscape)
            {
                CancelTriggerCapture();
                return;
            }
            if (!TriggerService.IsCustomKeyAllowed(vk))
            {
                ShowToast("该按键不能用作触发键，请按 F1–F24、Insert、Home、End、PageUp/Down、Pause、CapsLock、左 Ctrl/Alt，或鼠标侧键 / 中键；Esc 取消");
                return; // 继续等待下一次按键
            }
            _capturingTrigger = false;
            _captureFromWizard = false;
            _trigger.CancelCapture();
            _settings.CustomTriggerVk = vk;
            _settings.Trigger = "custom";
            _settings.Save();
            SyncTriggerRadios();
            SaveSettings(true);
            UpdateCustomKeyUi();
            ShowToast("已设置自定义触发键：" + TriggerService.KeyDisplayName(vk));
        }

        private void UpdateCustomKeyUi()
        {
            if (CustomKeyChipText == null || BtnCaptureTrigger == null || CaptureHintText == null) return;
            int vk = _settings.CustomTriggerVk;
            bool has = TriggerService.IsCustomKeyAllowed(vk);
            string name = has ? TriggerService.KeyDisplayName(vk) : "未设置";
            bool settingsCapturing = _capturingTrigger && !_captureFromWizard;
            bool wizardCapturing = _capturingTrigger && _captureFromWizard;
            CustomKeyChipText.Text = name;
            BtnCaptureTrigger.Content = settingsCapturing ? "按下按键…（Esc 取消）" : (has ? "按下新按键…" : "设置按键…");
            if (settingsCapturing)
            {
                CaptureHintText.Text = "正在等待按键：请按下键盘按键，或鼠标侧键 / 中键；Esc 或再点按钮取消";
                CaptureHintText.Foreground = Brush("Brush.AccentText");
            }
            else if (has)
            {
                CaptureHintText.Text = "当前自定义键：" + name + "。按住说话、松开结束；按住期间该键不会传给其它程序。";
                CaptureHintText.Foreground = Brush("Brush.TextDim");
            }
            else
            {
                CaptureHintText.Text = "尚未设置自定义按键：点左侧按钮后按下想用的按键。";
                CaptureHintText.Foreground = Brush("Brush.TextDim");
            }

            // 首次引导第 3 步里的同一套自定义按键状态
            if (WizardCustomKeyChipText == null || BtnWizardCapture == null || WizardCaptureHintText == null) return;
            bool customActive = has && _settings.Trigger == "custom";
            WizardCustomKeyChipText.Text = name;
            BtnWizardCapture.Content = wizardCapturing ? "按下按键…（Esc 取消）" : (has ? "按下新按键…" : "设置按键…");
            BtnWizardCapture.IsEnabled = !settingsCapturing;
            if (BtnWizardUseCustom != null)
            {
                BtnWizardUseCustom.Visibility = (has && !customActive && !wizardCapturing) ? Visibility.Visible : Visibility.Collapsed;
                BtnWizardUseCustom.IsEnabled = has && !wizardCapturing;
            }
            if (WizardCustomActiveBadge != null) WizardCustomActiveBadge.Visibility = customActive ? Visibility.Visible : Visibility.Collapsed;
            if (wizardCapturing)
            {
                WizardCaptureHintText.Text = "正在等待按键：请按下想用的键盘按键，或鼠标侧键 / 中键；Esc 或再点按钮取消。";
                WizardCaptureHintText.Foreground = Brush("Brush.AccentText");
            }
            else if (customActive)
            {
                WizardCaptureHintText.Text = "当前自定义触发键：" + name + "。按住说话，松开结束；按住期间该键会被拦截。";
                WizardCaptureHintText.Foreground = Brush("Brush.TextDim");
            }
            else if (has)
            {
                WizardCaptureHintText.Text = "已保存自定义键 " + name + "；点「使用此键」切换为自定义触发，或按新按键替换它。";
                WizardCaptureHintText.Foreground = Brush("Brush.TextDim");
            }
            else
            {
                WizardCaptureHintText.Text = "支持 F1–F24、Insert / Home / End / PageUp / PageDown、左 Ctrl / Alt / Shift 等非字符键，以及鼠标侧键 / 中键。";
                WizardCaptureHintText.Foreground = Brush("Brush.TextDim");
            }
        }

        private void QuickThreshold_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            int ms;
            if (rb == null || !int.TryParse(rb.Tag as string, out ms)) return;
            _settings.SpaceThresholdMs = ms;
            _applying = true;
            SetCheckedByTag(new[] { SetT300, SetT350, SetT400, SetT500 }, ms.ToString());
            _applying = false;
            SaveSettings(true);
        }

        private void SetThreshold_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            int ms;
            if (rb == null || !int.TryParse(rb.Tag as string, out ms)) return;
            _settings.SpaceThresholdMs = ms;
            _applying = true;
            SetCheckedByTag(new[] { QuickT300, QuickT350, QuickT400, QuickT500 }, ms.ToString());
            _applying = false;
            SaveSettings(true);
        }

        private void QuickInject_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            if (rb == null) return;
            _settings.InjectMethod = rb.Tag as string ?? "paste";
            SyncInjectRadios(_settings.InjectMethod);
            SaveSettings();
        }

        private void SetInject_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            if (rb == null) return;
            _settings.InjectMethod = rb.Tag as string ?? "paste";
            SyncInjectRadios(_settings.InjectMethod);
            SaveSettings();
        }

        /// <summary>把输入方式同步到听写页快捷控制、设置页与首次引导第 3 步（调用方保证不在 _applying 状态）。</summary>
        private void SyncInjectRadios(string method)
        {
            bool prev = _applying;
            _applying = true;
            if (method == "keysym") QuickKeysym.IsChecked = true;
            else if (method == "paste") QuickPaste.IsChecked = true;
            else { QuickKeysym.IsChecked = false; QuickPaste.IsChecked = false; }
            SetCheckedByTag(new[] { SetKeysym, SetPaste, SetClipboard }, method);
            SetCheckedByTag(new[] { WizardInjectKeysym, WizardInjectPaste, WizardInjectClipboard }, method);
            _applying = prev;
        }

        private void Toggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            _settings.AppendSpace = QuickTrailingSwitch.IsChecked == true;
            _settings.HideOnStart = QuickHideSwitch.IsChecked == true;
            _settings.ShowOverlay = QuickOverlaySwitch.IsChecked == true;
            _settings.FilterFillers = QuickFillerSwitch.IsChecked == true;
            _engine.FilterFillers = _settings.FilterFillers;
            _applying = true;
            SetTrailingSwitch.IsChecked = _settings.AppendSpace;
            SetHideSwitch.IsChecked = _settings.HideOnStart;
            SetOverlaySwitch.IsChecked = _settings.ShowOverlay;
            SetFillerSwitch.IsChecked = _settings.FilterFillers;
            _applying = false;
            if (!_settings.ShowOverlay && _overlay != null) _overlay.Cancel();
            SaveSettings();
        }

        private void SetToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            _settings.AppendSpace = SetTrailingSwitch.IsChecked == true;
            _settings.HideOnStart = SetHideSwitch.IsChecked == true;
            _settings.ShowOverlay = SetOverlaySwitch.IsChecked == true;
            _settings.FilterFillers = SetFillerSwitch.IsChecked == true;
            _engine.FilterFillers = _settings.FilterFillers;
            _settings.CloseToTray = SetCloseTraySwitch.IsChecked == true;
            _applying = true;
            QuickTrailingSwitch.IsChecked = _settings.AppendSpace;
            QuickHideSwitch.IsChecked = _settings.HideOnStart;
            QuickOverlaySwitch.IsChecked = _settings.ShowOverlay;
            QuickFillerSwitch.IsChecked = _settings.FilterFillers;
            _applying = false;
            if (!_settings.ShowOverlay && _overlay != null) _overlay.Cancel();
            SaveSettings();
        }

        // ---------------- 启动与权限 ----------------

        private void UpdateStartupUi()
        {
            bool admin = StartupService.IsAdministrator();
            string text = admin ? "管理员" : "标准用户";
            if (RtAdminText != null)
            {
                RtAdminText.Text = text;
                RtAdminText.Foreground = Brush(admin ? "Brush.AccentText" : "Brush.WarningText");
            }
            if (ElevationStateText != null)
            {
                ElevationStateText.Text = "当前权限：" + text;
                ElevationStateText.Foreground = Brush(admin ? "Brush.TextDim" : "Brush.WarningText");
            }
            if (ElevationHintPanel != null)
            {
                // 标准权限是默认正常状态，不常驻警告；只有开启了管理员模式但尚未提权，
                // 或检测到向管理员窗口输入失败时才提示重新启动。
                bool show = !admin && (_settings.RunAsAdmin || _adminNeededReminder);
                ElevationHintPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (show && ElevationHintText != null)
                {
                    if (_adminNeededReminder)
                        ElevationHintText.Text = "目标窗口以管理员身份运行，当前标准权限无法输入文字；请开启管理员模式并重新启动。";
                    else if (App.ElevationDeclined)
                        ElevationHintText.Text = "未获得管理员权限：当前以标准权限运行，无法向管理员窗口输入文字。";
                    else
                        ElevationHintText.Text = "已开启管理员模式但当前仍是标准权限：点击右侧按钮重新启动后生效。";
                }
            }
        }

        /// <summary>应用「开机自动启动」开关（设置页与首次引导共用）；失败时返回 false 并给出提示。</summary>
        private bool TryApplyAutoStartChoice(bool want, bool showToast)
        {
            bool usedTask;
            string err;
            bool ok = StartupService.ApplyAutoStart(want, _settings.RunAsAdmin, out usedTask, out err);
            if (!ok)
            {
                if (showToast) ShowToast(string.IsNullOrEmpty(err) ? "设置开机自动启动失败" : err);
                return false;
            }
            _settings.AutoStart = want;
            _settings.Save();
            if (showToast)
            {
                if (!want) ShowToast("已关闭开机自动启动");
                else if (usedTask) ShowToast("已开启开机自动启动（管理员登录任务，登录时免 UAC）");
                else if (_settings.RunAsAdmin) ShowToast("已开启开机自动启动（登录时可能弹出 UAC；以管理员身份运行后会切换为免 UAC 任务）");
                else ShowToast("已开启开机自动启动");
            }
            return true;
        }

        private void SetStartup_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            bool want = SetAutoStartSwitch.IsChecked == true;
            if (!TryApplyAutoStartChoice(want, true))
            {
                _applying = true;
                SetAutoStartSwitch.IsChecked = !want;
                _applying = false;
            }
        }

        // ==================== 软件更新（设置页「关于」+ 托盘菜单 + 启动自动检查） ====================

        private void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_availableUpdate != null && _availableUpdate.HasUpdate)
            {
                ShowUpdateWindow(_availableUpdate);
                return;
            }
            CheckForUpdates(true);
        }

        private void SetUpdateStatus(string text)
        {
            if (UpdateStatusText != null) UpdateStatusText.Text = text ?? "";
        }

        /// <summary>主窗口当前是否正常显示在屏幕上（隐藏到托盘或最小化时用托盘气泡反馈）。</summary>
        private bool MainWindowOnScreen
        {
            get { return IsVisible && WindowState != WindowState.Minimized; }
        }

        private async void CheckForUpdates(bool manual)
        {
            if (_checkingUpdate)
            {
                if (manual) ShowToast("正在检查更新…");
                return;
            }
            _checkingUpdate = true;
            if (manual)
            {
                if (BtnCheckUpdate != null)
                {
                    BtnCheckUpdate.IsEnabled = false;
                    BtnCheckUpdate.Content = "检查中…";
                }
                SetUpdateStatus("正在检查更新…");
                if (MainWindowOnScreen) ShowToast("正在检查更新…");
                else _tray.ShowBalloon("随声听写", "正在检查更新…");
            }
            try
            {
                UpdateInfo info = await UpdateChecker.CheckAsync();
                _availableUpdate = info;
                if (info.HasUpdate)
                {
                    string tag = string.IsNullOrEmpty(info.LatestTag) ? "v" + info.LatestVersion : info.LatestTag;
                    SetUpdateStatus("发现新版本 " + tag + "（当前 " + info.CurrentVersion + "）");
                    if (manual)
                    {
                        ShowUpdateWindow(info);
                    }
                    else if (!IsOnboardingVisible && !_recordingUi && !_setupDownloading && _engineState != EngineState.Loading)
                    {
                        // 自动检查：主窗口空闲可见时弹出更新说明；隐藏在托盘时只弹托盘气泡；
                        // 正在引导 / 听写 / 下载时不打断，只更新「关于」里的状态
                        if (MainWindowOnScreen) ShowUpdateWindow(info);
                        else
                        {
                            _tray.ShowBalloon("随声听写 · 发现新版本",
                                "新版本 " + tag + " 已发布；右键托盘图标点「检查更新」查看更新说明。");
                        }
                    }
                }
                else
                {
                    string msg = "当前已是最新版本（" + info.CurrentVersion + "）";
                    SetUpdateStatus(msg);
                    if (manual)
                    {
                        if (MainWindowOnScreen) ShowToast(msg);
                        else _tray.ShowBalloon("随声听写", msg);
                    }
                }
            }
            catch (Exception ex)
            {
                string msg = "检查更新失败：" + FriendlyUpdateError(ex);
                SetUpdateStatus(msg);
                if (manual)
                {
                    if (MainWindowOnScreen) ShowToast(msg);
                    else _tray.ShowBalloon("随声听写", msg);
                }
            }
            finally
            {
                _checkingUpdate = false;
                if (BtnCheckUpdate != null)
                {
                    BtnCheckUpdate.IsEnabled = true;
                    BtnCheckUpdate.Content = (_availableUpdate != null && _availableUpdate.HasUpdate) ? "查看更新" : "检查更新";
                }
            }
        }

        private static string FriendlyUpdateError(Exception ex)
        {
            while (ex is AggregateException && ex.InnerException != null) ex = ex.InnerException;
            string m = ex != null ? ex.Message : "";
            if (string.IsNullOrWhiteSpace(m)) m = "未知错误";
            return m;
        }

        private void ShowUpdateWindow(UpdateInfo info)
        {
            try
            {
                if (_updateWindow != null)
                {
                    _updateWindow.Close();
                    _updateWindow = null;
                }
                var w = new UpdateWindow(info, _settings.ModelSource);
                w.InstallRequested += StartUpdateInstall;
                if (MainWindowOnScreen)
                {
                    w.Owner = this;
                    w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                    w.ShowInTaskbar = false;
                }
                else
                {
                    w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                    w.ShowInTaskbar = true;
                }
                _updateWindow = w;
                w.Closed += (s, e) => { if (ReferenceEquals(_updateWindow, w)) _updateWindow = null; };
                w.Show();
                w.Activate();
            }
            catch (Exception ex)
            {
                ShowToast("无法打开更新窗口：" + ex.Message);
            }
        }

        /// <summary>下载并校验完成后：把更新器复制到临时目录并启动，随后主程序退出让更新器替换文件并重启。</summary>
        private string StartUpdateInstall(UpdateInfo info, string zipPath)
        {
            string createdRunDir = null;
            try
            {
                string appDir = "";
                try { appDir = Path.GetDirectoryName(StartupService.CurrentExePath) ?? ""; } catch { }
                if (string.IsNullOrEmpty(appDir)) appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
                string updaterSource = Path.Combine(appDir, "TinyAsr.Updater.exe");
                if (!File.Exists(updaterSource))
                    return "缺少更新器 TinyAsr.Updater.exe，请打开发布页手动下载更新包";
                if (string.IsNullOrEmpty(zipPath) || !File.Exists(zipPath))
                    return "更新包不存在，请重试";

                // 更新器复制到临时目录运行，避免更新时锁住程序目录里的 TinyAsr.Updater.exe 自身
                string runDir = Path.Combine(Path.GetTempPath(), UpdateChecker.UpdaterTempFolderName, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(runDir);
                createdRunDir = runDir;
                string updaterPath = Path.Combine(runDir, "TinyAsr.Updater.exe");
                File.Copy(updaterSource, updaterPath, true);

                var args = new List<string>
                {
                    "--zip", zipPath,
                    "--target", appDir,
                    "--pid", Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture),
                };
                if (info != null && !string.IsNullOrEmpty(info.LatestVersion))
                {
                    args.Add("--version");
                    args.Add(info.LatestVersion);
                }
                if (info != null && !string.IsNullOrEmpty(info.ZipSha256))
                {
                    args.Add("--sha256");
                    args.Add(info.ZipSha256);
                }
                args.Add("--original-admin");
                args.Add(Win32.IsCurrentProcessElevated() ? "1" : "0");

                var psi = new ProcessStartInfo
                {
                    FileName = updaterPath,
                    Arguments = string.Join(" ", args.ConvertAll(QuoteProcessArg)),
                    WorkingDirectory = runDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                Process.Start(psi);
                Dispatcher.BeginInvoke(new Action(ExitApplication));
                return null;
            }
            catch (Exception ex)
            {
                try { if (!string.IsNullOrEmpty(createdRunDir)) Directory.Delete(createdRunDir, true); } catch { }
                return ex.Message;
            }
        }

        private static string QuoteProcessArg(string arg)
        {
            string a = arg ?? "";
            if (a.Length == 0) return "\"\"";
            if (a.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return a;
            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < a.Length; i++)
            {
                char c = a[i];
                if (c == '\\') { backslashes++; continue; }
                if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                    continue;
                }
                if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; }
                sb.Append(c);
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        private void SetAdmin_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            bool want = SetAdminSwitch.IsChecked == true;
            _settings.RunAsAdmin = want;
            if (!want) _adminNeededReminder = false;
            _settings.Save();

            // 若已开启开机自启，同步切换启动方式（管理员 → 登录任务；标准用户 → 当前用户启动项）。
            // 当前仍是标准权限时无法提前创建高权限登录任务，会在下次以管理员启动后由 SyncOnStartup 自动升级。
            if (_settings.AutoStart)
            {
                bool usedTask;
                string err;
                if (!StartupService.ApplyAutoStart(true, want, out usedTask, out err))
                {
                    ShowToast(string.IsNullOrEmpty(err) ? "同步开机启动方式失败" : err);
                }
            }
            UpdateStartupUi();
            UpdateRuntimeUi();
            if (want)
            {
                ShowToast(_settings.AutoStart
                    ? "已开启管理员模式：下次启动生效并请求管理员权限；开机自启无需重设，首次以管理员启动后会自动切换为免 UAC 登录任务"
                    : "已开启管理员模式：下次启动生效，会自动请求管理员权限");
            }
            else
            {
                ShowToast("已关闭管理员模式：下次以标准权限启动");
            }
        }

        private void BtnRelaunchAdmin_Click(object sender, RoutedEventArgs e)
        {
            PerformRelaunchAsAdmin();
        }

        /// <summary>以管理员身份重新启动（设置页按钮与“需要管理员权限”提示窗共用）。</summary>
        private void PerformRelaunchAsAdmin()
        {
            if (StartupService.IsAdministrator())
            {
                ShowToast("当前已经是管理员权限");
                return;
            }
            _settings.RunAsAdmin = true;
            _settings.Save();
            var app = Application.Current as App;
            if (app != null && app.RelaunchElevated(new string[0]))
            {
                ExitApplication();
                return;
            }
            _settings.RunAsAdmin = false;
            _settings.Save();
            _applying = true;
            SetAdminSwitch.IsChecked = false;
            _applying = false;
            UpdateStartupUi();
            ShowToast("未获得管理员权限，仍以标准权限运行");
        }

        /// <summary>输入到管理员窗口被拦截时弹出一次性提示窗（每次运行只弹一次），可一键以管理员身份重新启动。</summary>
        private void ShowAdminPromptOnce()
        {
            if (_adminPromptShownThisRun || StartupService.IsAdministrator()) return;
            _adminPromptShownThisRun = true;
            try
            {
                if (_adminPromptWindow != null)
                {
                    _adminPromptWindow.Close();
                    _adminPromptWindow = null;
                }
                var w = new AdminPromptWindow(_settings.AutoStart);
                if (MainWindowOnScreen)
                {
                    w.Owner = this;
                    w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                    w.ShowInTaskbar = false;
                }
                else
                {
                    w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                    w.ShowInTaskbar = true;
                }
                w.RelaunchRequested += PerformRelaunchAsAdmin;
                _adminPromptWindow = w;
                w.Closed += (s, e) => { if (ReferenceEquals(_adminPromptWindow, w)) _adminPromptWindow = null; };
                w.Show();
                w.Activate();
            }
            catch
            {
                // 提示窗失败不影响记录与托盘气泡提醒
            }
        }

        // ---------------- 麦克风选择 ----------------

        /// <summary>把设置里保存的麦克风解析为当前设备列表中的索引；找不到或跟随默认时返回 -1。</summary>
        private int ResolveSavedMicrophone()
        {
            if (_settings.MicrophoneIndex < 0) return -1;
            var devices = AudioCapture.GetDevices();
            for (int i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                if (d.Index == _settings.MicrophoneIndex &&
                    (string.IsNullOrEmpty(_settings.MicrophoneName) || string.Equals(d.Name, _settings.MicrophoneName, StringComparison.Ordinal)))
                    return d.Index;
            }
            if (!string.IsNullOrEmpty(_settings.MicrophoneName))
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    if (string.Equals(devices[i].Name, _settings.MicrophoneName, StringComparison.Ordinal)) return devices[i].Index;
                }
            }
            return -1;
        }

        private void RebuildMicOptions()
        {
            if (MicPanel == null) return;
            bool prev = _applying;
            _applying = true;
            try
            {
                MicPanel.Children.Clear();
                var devices = AudioCapture.GetDevices();
                int selected = ResolveSavedMicrophone();
                RadioButton selectedRb = null;
                AddMicRadio(-1, "跟随系统默认输入设备", ref selectedRb, selected);
                for (int i = 0; i < devices.Count; i++)
                {
                    AddMicRadio(devices[i].Index, devices[i].Name, ref selectedRb, selected);
                }
                if (selectedRb == null && MicPanel.Children.Count > 0) selectedRb = (RadioButton)MicPanel.Children[0];
                if (selectedRb != null) selectedRb.IsChecked = true;
            }
            finally
            {
                _applying = prev;
            }
        }

        private void AddMicRadio(int index, string name, ref RadioButton selectedRb, int selected)
        {
            var rb = new RadioButton
            {
                Style = (Style)FindResource("OptionRadio"),
                GroupName = "SetMic",
                Content = name,
                Tag = index.ToString(),
                Margin = new Thickness(0, 0, 0, 2),
            };
            rb.Checked += Mic_Checked;
            MicPanel.Children.Add(rb);
            if (index == selected) selectedRb = rb;
        }

        private void Mic_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            int idx;
            if (rb == null || !int.TryParse(rb.Tag as string, out idx)) return;

            if (_recordingUi || _engineState == EngineState.Recording || _engineState == EngineState.Loading)
            {
                RebuildMicOptions();
                ShowToast("录音或加载中不能切换麦克风");
                return;
            }

            string name = idx < 0 ? "" : (Convert.ToString(rb.Content) ?? "");
            string err;
            if (_mic.Restart(idx, out err))
            {
                _settings.MicrophoneIndex = idx;
                _settings.MicrophoneName = name;
                _settings.Save();
                UpdateRuntimeUi();
                ShowToast(idx < 0 ? "已切换为跟随系统默认输入设备（" + _mic.DeviceName + "）" : "已切换麦克风：" + _mic.DeviceName);
                return;
            }

            // 打不开所选设备：回退到系统默认输入设备
            string err2;
            bool fallback = _mic.Restart(-1, out err2);
            _settings.MicrophoneIndex = -1;
            _settings.MicrophoneName = "";
            _settings.Save();
            RebuildMicOptions();
            UpdateRuntimeUi();
            ShowToast(fallback ? "无法打开所选麦克风，已回退到系统默认设备" : "打开麦克风失败：" + (err ?? "未知错误"));
        }

        private void BtnRefreshMic_Click(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            RebuildMicOptions();
            ShowToast("已刷新麦克风列表");
        }

        private void SetThreads_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            int n;
            if (rb == null || !int.TryParse(rb.Tag as string, out n)) return;
            _settings.Threads = n;
            _engine.UpdateThreads(n);
            SaveSettings();
        }

        private void UpdateRuntimeUi()
        {
            if (!_uiReady) return;
            RtThreadsText.Text = _settings.Threads + " 线程 · 16 kHz 单声道";
            RtMicText.Text = _mic.IsRunning ? _mic.DeviceLabel : "不可用";
            if (RtAdminText != null)
            {
                bool admin = StartupService.IsAdministrator();
                RtAdminText.Text = admin ? "管理员" : "标准用户";
                RtAdminText.Foreground = Brush(admin ? "Brush.AccentText" : "Brush.WarningText");
            }

            bool vadOk = ModelStore.IsVadInstalled(_modelDir);
            RtVadState.Text = vadOk ? "已就绪" : "未安装";
            RtVadState.Foreground = Brush(vadOk ? "Brush.AccentText" : "Brush.WarningText");

            var cur = ModelStore.Discover(_modelDir, _settings.SelectedModelId).FirstOrDefault(m => m.IsCurrent && m.IsInstalled);
            if (cur != null)
            {
                RtModelText.Text = cur.DisplayName + " · " + cur.Id;
            }
            else
            {
                RtModelText.Text = "未选择模型";
            }
            if (_engineState != EngineState.Loading) UpdateModelStateLabel();
        }

        private Brush Brush(string key)
        {
            try { return (Brush)FindResource(key); } catch { return Brushes.Silver; }
        }

        private void UpdateModelStateLabel()
        {
            switch (_engineState)
            {
                case EngineState.NoModel:
                    RtModelState.Text = "未配置";
                    RtModelState.Foreground = Brush("Brush.TextDim");
                    break;
                case EngineState.Loading:
                    RtModelState.Text = "加载中";
                    RtModelState.Foreground = Brush("Brush.WarningText");
                    break;
                case EngineState.Ready:
                    RtModelState.Text = "已就绪";
                    RtModelState.Foreground = Brush("Brush.AccentText");
                    break;
                case EngineState.Recording:
                    RtModelState.Text = "录音中";
                    RtModelState.Foreground = Brush("Brush.Danger");
                    break;
                case EngineState.Error:
                    RtModelState.Text = "异常";
                    RtModelState.Foreground = Brush("Brush.Danger");
                    break;
            }
        }

        // ==================== 引擎事件（后台线程） ====================

        private void Engine_StateChanged(EngineState state, string message)
        {
            Dispatcher.BeginInvoke(new Action(() => OnEngineStateChangedOnUi(state, message)));
        }

        private void OnEngineStateChangedOnUi(EngineState state, string message)
        {
            _engineState = state;
            TargetText.Text = Win32.DescribeForegroundWindow();
            UpdateModelStateLabel();

            switch (state)
            {
                case EngineState.Loading:
                    SetStatus("加载中", "#FFFFD866", "#FF2B1D10", "#FFD9A83C");
                    RtModelState.Text = "加载中";
                    RtModelState.Foreground = Brush("Brush.WarningText");
                    _tray.SetStatus("随声听写 — 正在加载模型", "开始 / 停止听写");
                    break;
                case EngineState.Ready:
                    SetStatus("就绪", "#FF9BE06A", "#FF1F2A12", "#FF5FAF3C");
                    FinishRecordingVisuals();
                    _tray.SetStatus("随声听写 — 就绪", "开始 / 停止听写");
                    break;
                case EngineState.Recording:
                    SetStatus("正在听…", "#FFFF8470", "#FF30150F", "#FFC43B2E");
                    BeginRecordingVisuals();
                    _tray.SetStatus("随声听写 — 正在听写…", "停止听写");
                    break;
                case EngineState.Error:
                    SetStatus("出错", "#FFFF8470", "#FF30150F", "#FFC43B2E");
                    FinishRecordingVisuals();
                    if (!string.IsNullOrEmpty(message)) ShowToast("识别引擎：" + message);
                    _tray.SetStatus("随声听写 — 出错", "开始 / 停止听写");
                    break;
                default:
                    SetStatus("未配置模型", "#FFFFD866", "#FF2B1D10", "#FFD9A83C");
                    FinishRecordingVisuals();
                    _tray.SetStatus("随声听写 — 未配置模型", "开始 / 停止听写");
                    break;
            }
        }

        private void SetStatus(string text, string fgHex, string bgHex, string borderHex)
        {
            var fg = (Brush)new BrushConverter().ConvertFromString(fgHex);
            StatusText.Text = text;
            StatusText.Foreground = fg;
            StatusPill.Background = (Brush)new BrushConverter().ConvertFromString(bgHex);
            StatusPill.BorderBrush = (Brush)new BrushConverter().ConvertFromString(borderHex);
            StatusDot.Fill = fg;
        }

        private void Engine_PartialReceived(string text)
        {
            string partial = text ?? "";
            _partialText = partial;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_recordingUi)
                {
                    HeroSubText.Text = string.IsNullOrWhiteSpace(partial) ? "正在识别…" : partial;
                }
                if (_overlay != null) _overlay.SetText(partial);
            }));
        }

        private void Engine_LangsChanged(string[] langs)
        {
            Dispatcher.BeginInvoke(new Action(() => RebuildLanguageOptions(langs ?? new string[0])));
        }

        private void RebuildLanguageOptions(string[] langs)
        {
            if (!_uiReady) return;
            _applying = true;
            try
            {
                LangPanel.Children.Clear();
                AddLangRadio("auto", "自动（跟随模型）");
                foreach (var code in langs)
                {
                    if (string.IsNullOrEmpty(code)) continue;
                    AddLangRadio(code, code);
                }
                bool found = false;
                foreach (RadioButton rb in LangPanel.Children)
                {
                    if (string.Equals(rb.Tag as string, _settings.Language, StringComparison.OrdinalIgnoreCase))
                    {
                        rb.IsChecked = true;
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    _settings.Language = "auto";
                    if (LangPanel.Children.Count > 0) ((RadioButton)LangPanel.Children[0]).IsChecked = true;
                    _engine.SetLanguage("auto");
                }
            }
            finally
            {
                _applying = false;
            }
        }

        private void AddLangRadio(string code, string label)
        {
            var rb = new RadioButton
            {
                Style = (Style)FindResource("SegRadio"),
                GroupName = "SetLang",
                Content = label,
                Tag = code,
                Margin = new Thickness(0, 0, 2, 0),
            };
            rb.Checked += Lang_Checked;
            LangPanel.Children.Add(rb);
        }

        private void Lang_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            if (rb == null) return;
            _settings.Language = rb.Tag as string ?? "auto";
            _engine.SetLanguage(_settings.Language);
            _settings.Save();
        }

        private void Injector_Feedback(InjectFeedback fb)
        {
            if (fb == null) return;
            Dispatcher.BeginInvoke(new Action(() => HandleInjectorFeedbackOnUi(fb)));
        }

        private void HandleInjectorFeedbackOnUi(InjectFeedback fb)
        {
            switch (fb.Outcome)
            {
                case InjectOutcome.Typed:
                    if (MainWindowOnScreen) ShowToast("已输入到：" + _lastTypedTarget);
                    break;
                case InjectOutcome.Copied:
                    if (MainWindowOnScreen) ShowToast("已复制到剪贴板");
                    break;
                case InjectOutcome.PermissionDenied:
                    UpdateTranscriptTag(fb.RecordText, "未输入·需管理员");
                    _adminNeededReminder = true;
                    UpdateStartupUi();
                    if (MainWindowOnScreen)
                        ShowToast("无法输入：目标窗口需要管理员权限，请在「设置 → 启动与权限」开启管理员模式并重新启动");
                    else
                        _tray.ShowBalloon("随声听写 · 需要管理员权限", "目标窗口以管理员身份运行，当前为标准权限，文字未输入。开启管理员模式并重新启动后即可输入。");
                    ShowAdminPromptOnce();
                    break;
                default:
                    UpdateTranscriptTag(fb.RecordText, "未输入");
                    string msg = string.IsNullOrEmpty(fb.Message) ? "输入失败" : fb.Message;
                    if (MainWindowOnScreen) ShowToast(msg);
                    else _tray.ShowBalloon("随声听写 · 输入失败", msg);
                    break;
            }
        }

        // ==================== 触发事件（管理线程） ====================

        private void Trigger_Signaled(TriggerSignal signal)
        {
            Dispatcher.BeginInvoke(new Action(() => OnTriggerSignalOnUi(signal)));
        }

        private void Trigger_Failed(string message)
        {
            Dispatcher.BeginInvoke(new Action(() => ShowToast(message)));
        }

        private void OnTriggerSignalOnUi(TriggerSignal signal)
        {
            // 首次引导打开期间不响应全局触发（避免阅读或设置触发键时误开始听写）；关闭时已 Reset
            if (IsOnboardingVisible) return;
            switch (signal)
            {
                case TriggerSignal.Start:
                    StartDictation(false);
                    break;
                case TriggerSignal.Stop:
                    StopDictation(false);
                    break;
                case TriggerSignal.Cancel:
                    StopDictation(true);
                    break;
                case TriggerSignal.ShortSpace:
                    _injector.EnqueueSpace();
                    break;
            }
        }

        private void ToggleDictationFromTray()
        {
            if (_engineState == EngineState.Recording) StopDictation(false);
            else StartDictation(false);
        }

        private void StartDictation(bool test)
        {
            if (IsOnboardingVisible)
            {
                ShowMainWindow();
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
            _sessionIsTest = test;
            _partialText = "";
            _recordingUi = true;

            if (!test)
            {
                bool startedInSelf = Win32.IsForegroundSelf();
                bool hidNow = false;
                if (_settings.HideOnStart && IsVisible)
                {
                    // 收进托盘，避免遮挡目标窗口；听写结束后不再自动弹回（从托盘图标或「显示主窗口」恢复）
                    Hide();
                    hidNow = true;
                }
                _sessionPreviewOnly = startedInSelf && !hidNow;
            }
            else
            {
                _sessionPreviewOnly = true;
            }

            TargetText.Text = Win32.DescribeForegroundWindow();
            if (!test && _settings.ShowOverlay)
            {
                try { EnsureOverlay().Begin(); } catch { }
            }
            _engine.BeginSession();
        }

        private OverlayWindow EnsureOverlay()
        {
            if (_overlay == null)
            {
                // 独立顶层窗口，不设 Owner：主窗口隐藏或最小化时它仍要悬浮在目标窗口上方
                _overlay = new OverlayWindow { LevelProvider = () => _micLevel };
            }
            return _overlay;
        }

        private void StopDictation(bool cancel)
        {
            if (_overlay != null)
            {
                _overlay.Release();
                if (cancel) _overlay.Cancel();
            }
            // 无条件入队：按下与松开可能在 Recording 状态同步回界面前连续到达（极快的点按），
            // 此时 _engineState 还不是 Recording，但引擎队列里已有 BeginSession，必须补一个结束命令让它收尾，
            // 否则界面会卡在“正在听…”。没有活动会话时 EndSession 在引擎线程里直接返回。
            _engine.EndSession(cancel);
        }

        // ==================== 麦克风 ====================

        private void Mic_FrameReady(float[] frame)
        {
            // 回调线程：计算电平给界面用；只在录音状态送入引擎
            float sum = 0;
            for (int i = 0; i < frame.Length; i++) sum += frame[i] * frame[i];
            _micLevel = (float)Math.Sqrt(sum / Math.Max(1, frame.Length));
            if (_engine.State == EngineState.Recording)
            {
                _engine.PushAudio(frame);
            }
        }
    }
}
