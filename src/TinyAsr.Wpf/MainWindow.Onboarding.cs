using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using TinyAsr.Wpf.Models;
using TinyAsr.Wpf.Services;

namespace TinyAsr.Wpf
{
    public partial class MainWindow
    {
        private int _onboardingStep = 1;
        private string _wizardModelId = ModelCatalog.DefaultModelId;
        private bool _wizardModelChosen; // 用户本次在向导下拉里主动切换过语言（需要按所选模型是否安装来判断/下载）
        private bool _captureFromWizard;

        // 首次引导（第 2 步）与听写页引导卡片共用的下载状态
        private CancellationTokenSource _setupCts;
        private bool _setupDownloading;
        private bool _setupCancelling;
        private string _setupOrigin = "";
        private string _setupModelId = "";
        private bool _setupIncludeModel;
        private bool _setupIncludeVad;
        private string _setupTaskLabel = "";
        private DownloadProgressInfo _setupProgress;
        private string _setupError = "";

        // ==================== 环境状态判断 ====================

        private bool HasInstalledModel()
        {
            try
            {
                return ModelStore.Discover(_modelDir, _settings.SelectedModelId).Any(m => m.IsInstalled);
            }
            catch
            {
                return false;
            }
        }

        private bool HasInstalledVad()
        {
            try { return ModelStore.IsVadInstalled(_modelDir); }
            catch { return false; }
        }

        private bool IsModelInstalled(string id)
        {
            try { return ModelStore.FindInstalledFile(_modelDir, id) != null; }
            catch { return false; }
        }

        /// <summary>听写页引导卡片要下载/提示的识别模型：优先当前选择的内置模型，否则中文普通话。</summary>
        private string ResolveGuideModelId()
        {
            var known = ModelCatalog.FindKnown(_settings.SelectedModelId);
            return known != null ? known.Id : ModelCatalog.DefaultModelId;
        }

        /// <summary>向导第 2 步下拉默认选中的模型。</summary>
        private string ResolveWizardModelId()
        {
            var known = ModelCatalog.FindKnown(_settings.SelectedModelId);
            if (known != null) return known.Id;
            try
            {
                var installed = ModelStore.Discover(_modelDir, _settings.SelectedModelId)
                    .FirstOrDefault(m => m.IsKnown && m.IsInstalled);
                if (installed != null) return installed.Id;
            }
            catch { }
            return ModelCatalog.DefaultModelId;
        }

        private bool IsOnboardingVisible
        {
            get { return OnboardingOverlay != null && OnboardingOverlay.Visibility == Visibility.Visible; }
        }

        private bool IsWizardModelReady()
        {
            // 没主动切换语言时：已有任何已安装模型（含本地模型）即满足模型需求；
            // 主动在向导里另选了语言时：以所选语言是否安装为准。
            return _wizardModelChosen ? IsModelInstalled(_wizardModelId) : HasInstalledModel();
        }

        private bool IsWizardStep2Ready()
        {
            return IsWizardModelReady() && HasInstalledVad();
        }

        // ==================== 启动 / 显示时判断 ====================

        private void EvaluateOnboardingOnStartup()
        {
            bool hasModel = HasInstalledModel();
            bool hasVad = HasInstalledVad();
            if (OnboardingPolicy.ShouldAutoMarkDone(hasModel, hasVad, _settings.OnboardingDone))
            {
                // 已经有模型 + VAD 的老用户：直接记为看过引导，不弹向导
                _settings.OnboardingDone = true;
                _settings.Save();
                return;
            }
            if (App.StartMinimized) return; // 自启动 / --minimized 静默启动不弹向导；之后从托盘恢复主窗口时再判断
            if (OnboardingPolicy.ShouldShowWizard(hasModel, hasVad, _settings.OnboardingDone, false))
            {
                OpenOnboardingWizard(false);
            }
        }

        /// <summary>从托盘恢复主窗口时调用：静默启动时没弹的向导在这里补弹。</summary>
        private void EvaluateOnboardingOnShow()
        {
            if (!_uiReady || IsOnboardingVisible || _capturingTrigger) return;
            if (_recordingUi || _engineState == EngineState.Recording || _engineState == EngineState.Loading) return;
            bool hasModel = HasInstalledModel();
            bool hasVad = HasInstalledVad();
            if (OnboardingPolicy.ShouldAutoMarkDone(hasModel, hasVad, _settings.OnboardingDone))
            {
                _settings.OnboardingDone = true;
                _settings.Save();
                return;
            }
            if (OnboardingPolicy.ShouldShowWizard(hasModel, hasVad, _settings.OnboardingDone, false))
            {
                OpenOnboardingWizard(false);
            }
        }

        // ==================== 向导开关 ====================

        private void OpenOnboardingWizard(bool manual)
        {
            if (!_uiReady || OnboardingOverlay == null) return;
            if (_recordingUi || _engineState == EngineState.Recording || _engineState == EngineState.Loading)
            {
                if (manual) ShowToast("录音或模型加载中，请稍后再打开首次使用引导");
                return;
            }
            if (IsOnboardingVisible) return;

            // 设置页可能正停留在“等待按键”的捕获状态：先静默取消，避免与引导内的捕获冲突
            if (_capturingTrigger) StopTriggerCaptureSilently();

            _wizardModelId = ResolveWizardModelId();
            _wizardModelChosen = false;
            _onboardingStep = 1;
            _trigger.Reset();
            RefreshOnboardingModelCombo();
            // 第 3 步的「开机自动启动」：首次引导默认勾选；老用户重新打开向导时沿用当前设置
            if (WizardAutoStartSwitch != null)
            {
                bool prevApply = _applying;
                _applying = true;
                try { WizardAutoStartSwitch.IsChecked = _settings.AutoStart || !_settings.OnboardingDone; }
                finally { _applying = prevApply; }
            }
            OnboardingOverlay.Visibility = Visibility.Visible;
            UpdateOnboardingUi();
            UpdateSetupGuideCard();
        }

        private void StopTriggerCaptureSilently()
        {
            _captureFromWizard = false;
            if (!_capturingTrigger) return;
            _capturingTrigger = false;
            try { _trigger.CancelCapture(); } catch { }
            RevertTriggerRadios();
        }

        private void CloseOnboardingWizard(bool markDone, bool goDictation)
        {
            if (OnboardingOverlay == null || OnboardingOverlay.Visibility != Visibility.Visible) return;
            StopTriggerCaptureSilently();
            if (_setupDownloading && _setupOrigin == "wizard") CancelSetupDownload();
            // 走到第 3 步并保持默认勾选时，在关闭向导前真正写入开机自启动
            if (_onboardingStep >= 3 && WizardAutoStartSwitch != null
                && WizardAutoStartSwitch.IsChecked == true && !_settings.AutoStart)
            {
                TryApplyAutoStartChoice(true, true);
                bool prevApply = _applying;
                _applying = true;
                try { if (SetAutoStartSwitch != null) SetAutoStartSwitch.IsChecked = _settings.AutoStart; }
                finally { _applying = prevApply; }
            }
            OnboardingOverlay.Visibility = Visibility.Collapsed;
            _trigger.Reset();
            if (markDone)
            {
                _settings.OnboardingDone = true;
                _settings.Save();
            }
            if (goDictation)
            {
                ShowTab("dictation");
                bool ready = HasInstalledModel() && HasInstalledVad();
                if (ready) ShowToast("已就绪：按住 " + TriggerDisplayName(_settings.Trigger) + " 开始说话");
                else ShowToast("运行环境还没准备好：请按听写页上的引导卡片完成下载");
            }
            UpdateOnboardingUi();
            UpdateSetupGuideCard();
        }

        private void BtnReopenOnboarding_Click(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            OpenOnboardingWizard(true);
        }

        private void BtnWizardSkip_Click(object sender, RoutedEventArgs e)
        {
            CloseOnboardingWizard(true, false);
            ShowToast("已关闭首次使用引导，可随时在「设置 → 关于」重新查看");
        }

        private void BtnWizardBack_Click(object sender, RoutedEventArgs e)
        {
            if (_onboardingStep <= 1) return;
            if (_capturingTrigger) StopTriggerCaptureSilently();
            _onboardingStep--;
            UpdateOnboardingUi();
        }

        private void BtnWizardNext_Click(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            if (_onboardingStep == 1)
            {
                _onboardingStep = 2;
                RefreshOnboardingModelCombo();
                UpdateOnboardingUi();
                return;
            }
            if (_onboardingStep == 2)
            {
                if (IsWizardStep2Ready())
                {
                    _onboardingStep = 3;
                    UpdateOnboardingUi();
                    return;
                }
                if (_setupDownloading) return;
                StartWizardDownload();
                return;
            }
            CloseOnboardingWizard(true, true);
        }

        // ==================== 向导界面刷新 ====================

        private void RefreshOnboardingModelCombo()
        {
            if (WizardModelCombo == null) return;
            bool prev = _applying;
            _applying = true;
            try
            {
                if (WizardModelCombo.Items.Count != ModelCatalog.Known.Length)
                {
                    WizardModelCombo.Items.Clear();
                    foreach (var k in ModelCatalog.Known)
                    {
                        WizardModelCombo.Items.Add(new ComboBoxItem { Tag = k.Id });
                    }
                }
                int selectedIndex = -1;
                for (int i = 0; i < ModelCatalog.Known.Length; i++)
                {
                    var k = ModelCatalog.Known[i];
                    var item = WizardModelCombo.Items[i] as ComboBoxItem;
                    if (item == null) continue;
                    item.Tag = k.Id;
                    bool installed = IsModelInstalled(k.Id);
                    item.Content = k.DisplayName + "  ·  " + (installed
                        ? "已安装"
                        : "约 " + k.SizeMB.ToString("0.0", CultureInfo.InvariantCulture) + " MB");
                    if (string.Equals(k.Id, _wizardModelId, StringComparison.OrdinalIgnoreCase)) selectedIndex = i;
                }
                if (selectedIndex < 0)
                {
                    selectedIndex = 0;
                    _wizardModelId = ModelCatalog.Known[0].Id;
                }
                if (WizardModelCombo.SelectedIndex != selectedIndex) WizardModelCombo.SelectedIndex = selectedIndex;
            }
            finally
            {
                _applying = prev;
            }
        }

        private void UpdateOnboardingUi()
        {
            if (!_uiReady || OnboardingOverlay == null) return;
            int step = Math.Max(1, Math.Min(3, _onboardingStep));
            WizardStepText.Text = "首次使用引导 · 第 " + step + " 步 / 共 3 步";
            WizardTitleText.Text = step == 1 ? "欢迎使用 随声听写"
                : step == 2 ? "准备运行环境" : "触发键与输入方式";
            WizardStep1Panel.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
            WizardStep2Panel.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
            WizardStep3Panel.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;

            var done = Brush("Brush.Accent");
            var todo = Brush("Brush.RowLine");
            WizardBar1.Background = step >= 1 ? done : todo;
            WizardBar2.Background = step >= 2 ? done : todo;
            WizardBar3.Background = step >= 3 ? done : todo;
            BtnWizardBack.Visibility = step > 1 ? Visibility.Visible : Visibility.Collapsed;
            BtnWizardSkip.Content = step == 3 ? "关闭引导" : "跳过引导";

            if (step == 1)
            {
                BtnWizardNext.Content = "下一步";
                BtnWizardNext.IsEnabled = true;
            }
            else if (step == 2)
            {
                UpdateWizardStep2Ui();
            }
            else
            {
                BtnWizardNext.Content = "完成并开始听写";
                BtnWizardNext.IsEnabled = true;
                SyncTriggerRadios();
                bool prev = _applying;
                _applying = true;
                try { SetCheckedByTag(new[] { WizardInjectKeysym, WizardInjectPaste, WizardInjectClipboard }, _settings.InjectMethod); }
                finally { _applying = prev; }
                UpdateCustomKeyUi();
            }
        }

        private void UpdateWizardStep2Ui()
        {
            if (!_uiReady) return;
            var info = ModelCatalog.FindKnown(_wizardModelId) ?? ModelCatalog.Known[0];
            bool modelInstalled = IsModelInstalled(info.Id);
            bool modelReady = IsWizardModelReady();
            bool vadOk = HasInstalledVad();
            bool ready = modelReady && vadOk;

            SetWizardBadge(WizardModelBadge, WizardModelStatusText, modelReady, modelInstalled ? "已安装" : "已就绪", "未下载");
            if (modelInstalled)
                WizardModelMetaText.Text = info.DisplayName + " 已安装，可直接使用；也可以在右侧切换其它语言。";
            else if (modelReady)
                WizardModelMetaText.Text = "检测到已安装的模型，可直接使用；也可以在右侧下拉选择其它语言另行下载。";
            else
                WizardModelMetaText.Text = info.DisplayName + " · 约 " + info.SizeMB.ToString("0.0", CultureInfo.InvariantCulture) + " MB；下载后自动解压并校验。";
            SetWizardBadge(WizardVadBadge, WizardVadStatusText, vadOk, "已安装", "未下载");

            bool prev = _applying;
            _applying = true;
            try { SetCheckedByTag(new[] { WizardSrcAuto, WizardSrcMirror, WizardSrcOfficial }, _settings.ModelSource); }
            finally { _applying = prev; }
            WizardSourceHintText.Text = SourceHintText(_settings.ModelSource);

            UpdateSetupProgressUi();

            string err = _setupError ?? "";
            bool showError = !ready && !_setupDownloading && !_setupCancelling && err.Length > 0;
            WizardErrorText.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
            WizardErrorText.Text = showError ? err : "";

            WizardReadyText.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
            WizardReadyText.Text = ready ? "运行环境已就绪：识别模型与 Silero VAD 都已安装，点「下一步」继续。" : "";

            if (ready)
            {
                BtnWizardNext.Content = "下一步";
                BtnWizardNext.IsEnabled = true;
            }
            else if (_setupDownloading)
            {
                BtnWizardNext.Content = _setupCancelling ? "正在取消…" : "正在下载…";
                BtnWizardNext.IsEnabled = false;
            }
            else
            {
                BtnWizardNext.Content = err.Length > 0 ? "重试下载" : "一键下载";
                BtnWizardNext.IsEnabled = true;
            }
        }

        private static string SourceHintText(string source)
        {
            string mode = ModelCatalog.NormalizeSource(source);
            if (mode == ModelCatalog.SourceMirror)
                return "国内镜像优先：先走第三方加速节点（gh-proxy.com 等），失败再回退官方源；模型、VAD 与更新包共用。";
            if (mode == ModelCatalog.SourceOfficial)
                return "仅 GitHub 官方：只从 GitHub 官方地址下载，不经过任何第三方镜像。";
            return "自动（推荐）：先试 GitHub 官方源；连接失败、超时或过慢时自动切换国内镜像（模型与更新包共用）。";
        }

        private void SetWizardBadge(Border badge, TextBlock text, bool ok, string okText, string noText)
        {
            if (badge == null || text == null) return;
            text.Text = ok ? okText : noText;
            badge.Background = Brush(ok ? "Brush.AccentSoft" : "Brush.WarningSoft");
            badge.BorderBrush = Brush(ok ? "Brush.AccentBorder" : "Brush.WarningBorder");
            text.Foreground = Brush(ok ? "Brush.AccentText" : "Brush.WarningText");
        }

        // ==================== 第 2 步：模型 / 下载源 ====================

        private void WizardModel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var item = WizardModelCombo.SelectedItem as ComboBoxItem;
            if (item == null) return;
            var known = ModelCatalog.FindKnown(item.Tag as string ?? "");
            if (known == null) return;
            if (string.Equals(_wizardModelId, known.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_settings.SelectedModelId, known.Id, StringComparison.OrdinalIgnoreCase)) return;

            _wizardModelId = known.Id;
            _wizardModelChosen = true;
            _settings.SelectedModelId = known.Id;
            _settings.Save();
            if (!_setupDownloading) _setupError = "";

            RefreshModelUi();
            UpdateRuntimeUi();
            if (IsModelInstalled(known.Id) && HasInstalledVad()
                && _engineState != EngineState.Recording && _engineState != EngineState.Loading)
            {
                LoadCurrentModel();
            }
            UpdateOnboardingUi();
        }

        private void WizardSource_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            if (rb == null || rb.Tag == null) return;
            string mode = ModelCatalog.NormalizeSource(rb.Tag as string);
            if (!string.Equals(_settings.ModelSource, mode, StringComparison.Ordinal))
            {
                _settings.ModelSource = mode;
                _settings.Save();
                _applying = true;
                SetCheckedByTag(new[] { SrcAuto, SrcMirror, SrcOfficial }, mode);
                _applying = false;
                string label = mode == ModelCatalog.SourceMirror ? "国内镜像优先（失败回退官方）"
                    : mode == ModelCatalog.SourceOfficial ? "仅 GitHub 官方" : "自动（官方优先，失败用国内镜像）";
                ShowToast("下载源已切换：" + label);
            }
            if (WizardSourceHintText != null) WizardSourceHintText.Text = SourceHintText(mode);
        }

        // ==================== 第 3 步：触发键 / 输入方式 ====================

        private void WizardTrigger_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            if (rb == null || rb.Tag == null) return;
            ApplyTriggerChoice(rb.Tag as string);
        }

        private void BtnWizardUseCustom_Click(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            if (!TriggerService.IsCustomKeyAllowed(_settings.CustomTriggerVk)) return;
            ApplyTriggerChoice("custom");
        }

        private void BtnWizardCapture_Click(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            if (_capturingTrigger)
            {
                CancelTriggerCapture();
                return;
            }
            BeginTriggerCapture(true);
        }

        private void WizardInject_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            if (rb == null) return;
            string method = rb.Tag as string ?? "paste";
            if (string.Equals(_settings.InjectMethod, method, StringComparison.Ordinal)) return;
            _settings.InjectMethod = method;
            SyncInjectRadios(method);
            SaveSettings();
        }

        private void WizardAutoStart_Changed(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            bool want = WizardAutoStartSwitch != null && WizardAutoStartSwitch.IsChecked == true;
            if (!TryApplyAutoStartChoice(want, true))
            {
                bool prevApply = _applying;
                _applying = true;
                try { if (WizardAutoStartSwitch != null) WizardAutoStartSwitch.IsChecked = !want; }
                finally { _applying = prevApply; }
                return;
            }
            bool prev = _applying;
            _applying = true;
            try { if (SetAutoStartSwitch != null) SetAutoStartSwitch.IsChecked = want; }
            finally { _applying = prev; }
        }

        // ==================== 下载：向导与听写页引导卡片共用 ====================

        private void BtnWizardCancel_Click(object sender, RoutedEventArgs e)
        {
            CancelSetupDownload();
        }

        private void StartWizardDownload()
        {
            string modelId = ModelCatalog.FindKnown(_wizardModelId) != null ? _wizardModelId : ModelCatalog.DefaultModelId;
            bool needModel = _wizardModelChosen ? !IsModelInstalled(modelId) : !HasInstalledModel();
            bool needVad = !HasInstalledVad();
            if (!needModel && !needVad)
            {
                UpdateOnboardingUi();
                return;
            }
            StartSetupDownload(modelId, needModel, needVad, "wizard");
        }

        private bool IsAnyModelPageDownloadActive()
        {
            return _downloadCts.Count > 0 || _vadCts != null;
        }

        private void StartSetupDownload(string modelId, bool includeModel, bool includeVad, string origin)
        {
            if (_setupDownloading) return;
            if (IsAnyModelPageDownloadActive())
            {
                _setupOrigin = origin;
                _setupError = "声库页还有下载任务正在进行，请先等它完成或在声库页取消后再试。";
                UpdateOnboardingUi();
                UpdateSetupGuideCard();
                return;
            }
            try
            {
                Directory.CreateDirectory(_modelDir);
            }
            catch (Exception ex)
            {
                _setupOrigin = origin;
                _setupError = "无法创建模型目录：" + ex.Message;
                UpdateOnboardingUi();
                UpdateSetupGuideCard();
                return;
            }

            var cts = new CancellationTokenSource();
            _setupCts = cts;
            _setupDownloading = true;
            _setupCancelling = false;
            _setupOrigin = origin;
            _setupModelId = modelId;
            _setupIncludeModel = includeModel;
            _setupIncludeVad = includeVad;
            _setupTaskLabel = "";
            _setupProgress = null;
            _setupError = "";
            UpdateOnboardingUi();
            UpdateSetupGuideCard();
            RunSetupDownloadAsync(cts);
        }

        private void BeginSetupTask(string label)
        {
            _setupTaskLabel = label;
            _setupProgress = null;
            UpdateSetupProgressUi();
        }

        private async void RunSetupDownloadAsync(CancellationTokenSource cts)
        {
            bool ok = false;
            bool canceled = false;
            try
            {
                if (_setupIncludeModel)
                {
                    var info = ModelCatalog.FindKnown(_setupModelId);
                    string name = info != null ? info.DisplayName : _setupModelId;
                    BeginSetupTask("正在下载识别模型：" + name);
                    string fileName = _setupModelId + ".gz";
                    string dest = Path.Combine(_modelDir, fileName);
                    var progress = new Progress<DownloadProgressInfo>(p =>
                    {
                        if (!ReferenceEquals(_setupCts, cts) || !_setupDownloading) return;
                        _setupProgress = p;
                        UpdateSetupProgressUi();
                    });
                    await ModelDownloader.DownloadAsync(fileName, dest, progress, cts.Token, _settings.ModelSource);
                }
                if (_setupIncludeVad)
                {
                    BeginSetupTask("正在下载 Silero VAD");
                    string dest = Path.Combine(_modelDir, ModelCatalog.VadFileName);
                    var progress = new Progress<DownloadProgressInfo>(p =>
                    {
                        if (!ReferenceEquals(_setupCts, cts) || !_setupDownloading) return;
                        _setupProgress = p;
                        UpdateSetupProgressUi();
                    });
                    await ModelDownloader.DownloadAsync(ModelCatalog.VadFileName, dest, progress, cts.Token, _settings.ModelSource);
                }
                ok = true;
            }
            catch (OperationCanceledException)
            {
                canceled = true;
            }
            catch (Exception ex)
            {
                _setupError = ex.Message ?? "下载失败";
            }

            if (!ReferenceEquals(_setupCts, cts)) return;
            _setupCts = null;
            _setupDownloading = false;
            _setupCancelling = false;
            _setupProgress = null;
            _setupTaskLabel = "";
            try { cts.Dispose(); } catch { }

            if (ok && _setupIncludeModel)
            {
                _settings.SelectedModelId = _setupModelId;
                _settings.Save();
            }

            RefreshModelUi();
            UpdateRuntimeUi();
            if (ok && HasInstalledModel() && HasInstalledVad()
                && _engineState != EngineState.Recording && _engineState != EngineState.Loading)
            {
                LoadCurrentModel();
            }
            if (!IsOnboardingVisible)
            {
                if (ok && _setupOrigin == "card")
                {
                    ShowToast(HasInstalledModel() && HasInstalledVad()
                        ? "运行环境已就绪：按住 " + TriggerDisplayName(_settings.Trigger) + " 开始说话"
                        : "下载完成");
                }
                else if (canceled && _setupOrigin == "card")
                {
                    ShowToast("已取消下载");
                }
            }
            UpdateOnboardingUi();
            UpdateSetupGuideCard();
        }

        private void CancelSetupDownload()
        {
            var cts = _setupCts;
            if (cts == null || !_setupDownloading || _setupCancelling) return;
            _setupCancelling = true;
            try { cts.Cancel(); } catch { }
            UpdateOnboardingUi();
            UpdateSetupGuideCard();
        }

        private void UpdateSetupProgressUi()
        {
            if (!_uiReady) return;
            double percent = 0;
            string percentText = "0%";
            string detail = "正在连接下载源…";
            if (_setupProgress != null)
            {
                var p = _setupProgress;
                double mb = p.Bytes / 1048576.0;
                if (p.Total > 0)
                {
                    percent = Math.Max(0, Math.Min(100, p.Percent));
                    percentText = ((int)percent) + "%";
                    detail = mb.ToString("0.0", CultureInfo.InvariantCulture) + " / "
                        + (p.Total / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB · "
                        + p.SpeedMBs.ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
                }
                else
                {
                    percentText = "…";
                    detail = mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB · "
                        + p.SpeedMBs.ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
                }
            }
            string task = string.IsNullOrEmpty(_setupTaskLabel) ? "准备下载…" : _setupTaskLabel;
            if (_setupCancelling) task = "正在取消下载…";
            string detailText = _setupCancelling ? "正在清理临时文件…" : detail;

            if (WizardProgressPanel != null)
            {
                bool showWizard = _setupDownloading;
                WizardProgressPanel.Visibility = showWizard ? Visibility.Visible : Visibility.Collapsed;
                if (showWizard)
                {
                    WizardTaskText.Text = task;
                    WizardTaskPercentText.Text = percentText;
                    WizardProgressBar.Value = percent;
                    WizardProgressDetailText.Text = detailText;
                    BtnWizardCancel.IsEnabled = !_setupCancelling;
                    BtnWizardCancel.Content = _setupCancelling ? "正在取消…" : "取消下载";
                }
            }
            if (SetupGuideProgressPanel != null)
            {
                bool showCard = _setupDownloading;
                SetupGuideProgressPanel.Visibility = showCard ? Visibility.Visible : Visibility.Collapsed;
                if (showCard)
                {
                    SetupGuideTaskText.Text = task;
                    SetupGuidePercentText.Text = percentText;
                    SetupGuideProgressBar.Value = percent;
                    SetupGuideDetailText.Text = detailText;
                    BtnSetupGuideCancel.IsEnabled = !_setupCancelling;
                    BtnSetupGuideCancel.Content = _setupCancelling ? "正在取消…" : "取消下载";
                }
            }
        }

        // ==================== 听写页：未就绪引导卡片 ====================

        private void BtnSetupGuideDownload_Click(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _setupDownloading) return;
            string modelId = ResolveGuideModelId();
            bool needModel = !HasInstalledModel();
            bool needVad = !HasInstalledVad();
            if (!needModel && !needVad)
            {
                UpdateSetupGuideCard();
                return;
            }
            StartSetupDownload(modelId, needModel, needVad, "card");
        }

        private void BtnSetupGuideCancel_Click(object sender, RoutedEventArgs e)
        {
            CancelSetupDownload();
        }

        private void BtnSetupGuideOpenModels_Click(object sender, RoutedEventArgs e)
        {
            if (!_uiReady) return;
            ShowTab("models");
        }

        private void UpdateSetupGuideCard()
        {
            if (!_uiReady || SetupGuideCard == null) return;

            bool hasModel = HasInstalledModel();
            bool hasVad = HasInstalledVad();
            bool ready = !OnboardingPolicy.NeedsSetup(hasModel, hasVad);

            if (EmptyTranscriptHint != null)
            {
                EmptyTranscriptHint.Text = ready
                    ? "按住触发键说话，结果会显示在这里，并自动输入到当前窗口"
                    : "配置好模型后，按住触发键说话，结果会显示在这里，并自动输入到当前窗口";
            }

            if (ready)
            {
                SetupGuideCard.Visibility = Visibility.Collapsed;
                return;
            }

            SetupGuideCard.Visibility = Visibility.Visible;
            var info = ModelCatalog.FindKnown(ResolveGuideModelId()) ?? ModelCatalog.Known[0];
            string sizeText = info.SizeMB.ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            bool zh = string.Equals(info.Id, "zh.tzf", StringComparison.OrdinalIgnoreCase);

            string buttonText;
            if (!hasModel && !hasVad)
            {
                SetupGuideTitleText.Text = "首次使用：先准备语音模型";
                SetupGuideDescText.Text = "还需要识别模型「" + info.DisplayName + "」（约 " + sizeText
                    + "）和语音检测组件 Silero VAD（约 1.9 MB）。首次联网下载一次，之后听写全程离线。";
                buttonText = zh ? "一键下载（中文模型 + VAD）" : "一键下载（" + info.DisplayName + " + VAD）";
            }
            else if (!hasVad)
            {
                SetupGuideTitleText.Text = "还差一个 Silero VAD";
                SetupGuideDescText.Text = "语音检测组件 Silero VAD（约 1.9 MB）还没有安装；缺少它将无法开始听写。识别模型已就绪。";
                buttonText = "下载 Silero VAD";
            }
            else
            {
                SetupGuideTitleText.Text = "还差一个语音识别模型";
                SetupGuideDescText.Text = "识别模型「" + info.DisplayName + "」（约 " + sizeText + "）还没有安装。下载并校验后即可开始听写。";
                buttonText = zh ? "下载中文模型" : "下载" + info.DisplayName + "模型";
            }

            UpdateSetupProgressUi();

            bool downloading = _setupDownloading;
            string err = _setupError ?? "";
            bool showError = !downloading && !_setupCancelling && err.Length > 0;
            SetupGuideErrorText.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
            SetupGuideErrorText.Text = showError ? err : "";

            if (downloading)
            {
                buttonText = _setupCancelling ? "正在取消…" : "正在下载…";
                BtnSetupGuideDownload.IsEnabled = false;
                BtnSetupGuideOpenModels.IsEnabled = false;
                SetupGuideStateText.Text = _setupCancelling ? "取消中" : "下载中";
                SetupGuideHintText.Text = "下载完成后会自动校验并加载模型；点「取消下载」不会留下临时文件。";
            }
            else
            {
                if (showError) buttonText = "重试下载";
                BtnSetupGuideDownload.IsEnabled = true;
                BtnSetupGuideOpenModels.IsEnabled = true;
                SetupGuideStateText.Text = "未就绪";
                SetupGuideHintText.Text = showError
                    ? "可检查网络连接，或切换下载源后重试；也可以打开声库手动选择语言或从本地文件添加。"
                    : "首次联网下载一次，之后离线使用；也可以在声库页选择其它语言、更改模型目录或从本地文件添加。";
            }
            BtnSetupGuideDownload.Content = buttonText;
        }
    }
}
