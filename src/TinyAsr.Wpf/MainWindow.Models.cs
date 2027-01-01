using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TinyAsr.Wpf.Models;
using TinyAsr.Wpf.Services;

namespace TinyAsr.Wpf
{
    public partial class MainWindow
    {
        private sealed class ModelRowUi
        {
            public ModelInfo Info;
            public TextBlock BytesText;
            public TextBlock SpeedText;
            public ProgressBar Bar;
        }

        private readonly Dictionary<string, CancellationTokenSource> _downloadCts =
            new Dictionary<string, CancellationTokenSource>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ModelRowUi> _modelRows =
            new Dictionary<string, ModelRowUi>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource _vadCts;
        private TextBlock _vadBytesText;
        private TextBlock _vadSpeedText;
        private ProgressBar _vadBar;

        // ==================== 模型与组件界面 ====================

        private void RefreshModelUi()
        {
            if (!_uiReady) return;
            var list = ModelStore.Discover(_modelDir, _settings.SelectedModelId);
            ModelListPanel.Children.Clear();
            _modelRows.Clear();

            int installed = 0;
            int missingKnown = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (m.IsInstalled) installed++;
                else if (m.IsKnown) missingKnown++;
                var row = BuildModelRow(m, i == list.Count - 1);
                ModelListPanel.Children.Add(row);
            }

            bool vadOk = ModelStore.IsVadInstalled(_modelDir);
            if (!vadOk) missingKnown++;
            RebuildVadAction(vadOk);

            ModelDirText.Text = _modelDir;
            SettingsModelDirText.Text = _modelDir;
            InstalledSummaryText.Text = installed + " 个模型 · VAD " + (vadOk ? "已安装" : "未安装");
            InstalledSummaryText.Foreground = Brush(vadOk ? "Brush.TextBody" : "Brush.WarningText");
            if (missingKnown > 0)
            {
                NavBadgeText.Text = missingKnown.ToString();
                NavModelBadge.Visibility = Visibility.Visible;
            }
            else
            {
                NavModelBadge.Visibility = Visibility.Collapsed;
            }

            // 同步首次引导（第 2 步下拉里的“已安装”标记）与听写页的未就绪引导卡片
            RefreshOnboardingModelCombo();
            UpdateSetupGuideCard();
        }

        private Border BuildModelRow(ModelInfo m, bool isLast)
        {
            var rowBorder = new Border
            {
                BorderBrush = (Brush)FindResource("Brush.CardBorder"),
                BorderThickness = new Thickness(0, 0, 0, isLast ? 0 : 1),
                Padding = new Thickness(0, 10, 2, 10),
                MinHeight = 62,
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // 图标
            bool current = m.IsInstalled && m.IsCurrent;
            var glyph = new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(0),
                Background = (Brush)FindResource(current ? "Brush.AccentSoft" : "Brush.InputBg"),
                BorderBrush = (Brush)FindResource(current ? "Brush.AccentBorder" : "Brush.CardBorder"),
                BorderThickness = new Thickness(2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = m.Glyph,
                    FontFamily = (FontFamily)FindResource("Font.Mono"),
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource(current ? "Brush.AccentText" : "Brush.TextSecondary"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Grid.SetColumn(glyph, 0);
            grid.Children.Add(glyph);

            // 名称 + 说明
            var info = new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var nameLine = new StackPanel { Orientation = Orientation.Horizontal };
            nameLine.Children.Add(new TextBlock
            {
                Text = m.DisplayName,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("Brush.Text"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 360,
            });
            if (current)
            {
                var badge = new Border
                {
                    Style = (Style)FindResource("BadgeAccent"),
                    Margin = new Thickness(7, 0, 0, 0),
                    Child = new TextBlock { Text = "当前使用", FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0xF7, 0xF2, 0xE8)) },
                };
                nameLine.Children.Add(badge);
            }
            info.Children.Add(nameLine);

            string baseCode = m.Id.EndsWith(".tzf", StringComparison.OrdinalIgnoreCase) ? m.Id.Substring(0, m.Id.Length - 4) : m.Id;
            string sizeText = m.SizeMB > 0 ? m.SizeMB.ToString("0.0", CultureInfo.InvariantCulture) + " MB" : "";
            string meta = baseCode + "  ·  " + m.Meta + (sizeText.Length > 0 ? "  ·  " + sizeText : "");
            info.Children.Add(new TextBlock
            {
                Text = meta,
                FontSize = 11.5,
                Foreground = (Brush)FindResource("Brush.TextDim"),
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            // 右侧操作区
            var action = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 86,
            };
            Grid.SetColumn(action, 2);
            grid.Children.Add(action);

            var ui = new ModelRowUi { Info = m };
            _modelRows[m.Id] = ui;

            if (_downloadCts.ContainsKey(m.Id))
            {
                BuildModelProgress(action, ui);
            }
            else if (current)
            {
                action.Children.Add(MakeInstalledBadge("已安装"));
            }
            else if (m.IsInstalled)
            {
                var use = new Button
                {
                    Content = "使用",
                    Style = (Style)FindResource("BtnSmall"),
                };
                System.Windows.Automation.AutomationProperties.SetAutomationId(use, "ModelUse_" + m.Id);
                var captured = m;
                use.Click += (s, e) => SelectModel(captured);
                action.Children.Add(use);
            }
            else
            {
                var dl = new Button
                {
                    Content = "下载",
                    Style = (Style)FindResource("BtnSmall"),
                    Tag = m,
                };
                System.Windows.Automation.AutomationProperties.SetAutomationId(dl, "ModelDownload_" + m.Id);
                dl.Click += DownloadModel_Click;
                action.Children.Add(dl);
            }

            rowBorder.Child = grid;
            return rowBorder;
        }

        private FrameworkElement MakeInstalledBadge(string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock
            {
                Text = "\uE73E",
                FontFamily = (FontFamily)FindResource("Font.Icon"),
                FontSize = 11,
                Foreground = (Brush)FindResource("Brush.Teal"),
                Margin = new Thickness(0, 1, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            sp.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = (Brush)FindResource("Brush.TealText"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            return sp;
        }

        private void BuildModelProgress(Panel host, ModelRowUi ui)
        {
            var box = new StackPanel { Width = 190 };
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var nums = new StackPanel { Orientation = Orientation.Horizontal };
            ui.BytesText = new TextBlock { Text = "0.0 MB", FontSize = 10.5, Foreground = (Brush)FindResource("Brush.TextBody") };
            ui.SpeedText = new TextBlock { Text = "", FontSize = 10.5, Foreground = (Brush)FindResource("Brush.TextSecondary"), Margin = new Thickness(6, 0, 0, 0) };
            nums.Children.Add(ui.BytesText);
            nums.Children.Add(ui.SpeedText);
            Grid.SetColumn(nums, 0);
            line.Children.Add(nums);

            var cancel = new Button { Content = "取消", Style = (Style)FindResource("BtnDangerSmall"), FontSize = 10.5, Padding = new Thickness(4, 0, 2, 0) };
            string key = ui.Info.Id;
            System.Windows.Automation.AutomationProperties.SetAutomationId(cancel, "ModelCancel_" + key);
            cancel.Click += (s, e) => CancelDownload(key);
            Grid.SetColumn(cancel, 1);
            line.Children.Add(cancel);
            box.Children.Add(line);

            ui.Bar = new ProgressBar { Style = (Style)FindResource("SlimBar"), Value = 0, Margin = new Thickness(0, 5, 0, 0) };
            box.Children.Add(ui.Bar);
            host.Children.Add(box);
        }

        private void CancelDownload(string id)
        {
            CancellationTokenSource cts;
            if (_downloadCts.TryGetValue(id, out cts))
            {
                try { cts.Cancel(); } catch { }
            }
        }

        private void UpdateModelProgress(string id, DownloadProgressInfo p)
        {
            ModelRowUi ui;
            if (!_modelRows.TryGetValue(id, out ui) || ui.Bar == null) return;
            double mb = p.Bytes / 1048576.0;
            if (p.Total > 0)
            {
                ui.BytesText.Text = mb.ToString("0.0", CultureInfo.InvariantCulture) + " / " + (p.Total / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
                ui.Bar.Value = Math.Max(0, Math.Min(100, p.Percent));
            }
            else
            {
                ui.BytesText.Text = mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB";
                double approx = ui.Info.SizeMB > 0 ? mb / ui.Info.SizeMB * 100.0 : 0;
                ui.Bar.Value = Math.Max(0, Math.Min(99, approx));
            }
            ui.SpeedText.Text = p.SpeedMBs.ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
        }

        // ==================== 下载源 ====================

        private void ModelSource_Checked(object sender, RoutedEventArgs e)
        {
            if (!_uiReady || _applying) return;
            var rb = sender as RadioButton;
            if (rb == null || rb.Tag == null) return;
            string mode = ModelCatalog.NormalizeSource(rb.Tag as string);
            if (string.Equals(_settings.ModelSource, mode, StringComparison.Ordinal)) return;
            _settings.ModelSource = mode;
            _settings.Save();
            _applying = true;
            SetCheckedByTag(new[] { WizardSrcAuto, WizardSrcMirror, WizardSrcOfficial }, mode);
            _applying = false;
            if (WizardSourceHintText != null) WizardSourceHintText.Text = SourceHintText(mode);
            string label = mode == ModelCatalog.SourceMirror ? "国内镜像优先（失败回退官方）"
                : mode == ModelCatalog.SourceOfficial ? "仅 GitHub 官方" : "自动（官方优先，失败用国内镜像）";
            ShowToast("下载源已切换：" + label);
        }

        // ==================== 下载：识别模型 ====================

        private async void DownloadModel_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            var info = btn != null ? btn.Tag as ModelInfo : null;
            if (info == null) return;
            if (_setupDownloading)
            {
                ShowToast("首次引导的下载正在进行，请稍候或先在引导里取消");
                return;
            }
            if (_downloadCts.ContainsKey(info.Id)) return;

            try { Directory.CreateDirectory(_modelDir); }
            catch (Exception ex) { ShowToast("无法创建模型目录：" + ex.Message); return; }

            var cts = new CancellationTokenSource();
            _downloadCts[info.Id] = cts;
            RefreshModelUi();

            string fileName = info.Id + ".gz";
            string dest = Path.Combine(_modelDir, fileName);
            var progress = new Progress<DownloadProgressInfo>(p => UpdateModelProgress(info.Id, p));
            bool ok = false;
            try
            {
                await ModelDownloader.DownloadAsync(fileName, dest, progress, cts.Token, _settings.ModelSource);
                ok = true;
                if (ModelStore.FindInstalledFile(_modelDir, _settings.SelectedModelId) == null)
                {
                    _settings.SelectedModelId = info.Id;
                    _settings.Save();
                }
                ShowToast("已下载：" + info.DisplayName);
            }
            catch (OperationCanceledException)
            {
                ShowToast("已取消下载：" + info.DisplayName);
            }
            catch (Exception ex)
            {
                ShowToast("下载失败：" + ex.Message);
            }
            finally
            {
                _downloadCts.Remove(info.Id);
                try { cts.Dispose(); } catch { }
                RefreshModelUi();
                UpdateRuntimeUi();
            }

            if (ok)
            {
                bool isSelected = string.Equals(_settings.SelectedModelId, info.Id, StringComparison.OrdinalIgnoreCase);
                if (isSelected && _engineState != EngineState.Recording && _engineState != EngineState.Loading)
                {
                    if (ModelStore.IsVadInstalled(_modelDir)) LoadCurrentModel();
                    else ShowToast("模型已就绪，还需要下载 Silero VAD");
                }
            }
        }

        private void SelectModel(ModelInfo info)
        {
            if (info == null) return;
            _settings.SelectedModelId = info.Id;
            _settings.Save();
            RefreshModelUi();
            UpdateRuntimeUi();
            if (_engineState != EngineState.Recording) LoadCurrentModel();
        }

        // ==================== 下载：Silero VAD ====================

        private void RebuildVadAction(bool vadOk)
        {
            VadActionPanel.Children.Clear();
            _vadBytesText = null;
            _vadSpeedText = null;
            _vadBar = null;

            if (_vadCts != null)
            {
                var box = new StackPanel();
                var line = new Grid();
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var nums = new StackPanel { Orientation = Orientation.Horizontal };
                var label = new TextBlock { Text = "Silero VAD · ", FontSize = 10.5, Foreground = (Brush)FindResource("Brush.TextBody") };
                _vadBytesText = new TextBlock { Text = "0.00 MB", FontSize = 10.5, Foreground = (Brush)FindResource("Brush.TextBody") };
                _vadSpeedText = new TextBlock { Text = "", FontSize = 10.5, Foreground = (Brush)FindResource("Brush.TextSecondary"), Margin = new Thickness(6, 0, 0, 0) };
                nums.Children.Add(label);
                nums.Children.Add(_vadBytesText);
                nums.Children.Add(_vadSpeedText);
                Grid.SetColumn(nums, 0);
                line.Children.Add(nums);

                var cancel = new Button { Content = "取消", Style = (Style)FindResource("BtnDangerSmall"), FontSize = 10.5, Padding = new Thickness(6, 0, 4, 0) };
                System.Windows.Automation.AutomationProperties.SetAutomationId(cancel, "VadCancel");
                cancel.Click += (s, e) => { if (_vadCts != null) { try { _vadCts.Cancel(); } catch { } } };
                Grid.SetColumn(cancel, 1);
                line.Children.Add(cancel);
                box.Children.Add(line);

                _vadBar = new ProgressBar { Style = (Style)FindResource("SlimBar"), Value = 0, Margin = new Thickness(0, 6, 0, 0) };
                box.Children.Add(_vadBar);
                VadActionPanel.Children.Add(box);
            }
            else if (vadOk)
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new TextBlock { Text = "Silero VAD · 已安装", FontSize = 11.5, Foreground = (Brush)FindResource("Brush.TextDim"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(left, 0);
                grid.Children.Add(left);
                var right = MakeInstalledBadge("已就绪");
                Grid.SetColumn(right, 1);
                grid.Children.Add(right);
                VadActionPanel.Children.Add(grid);
            }
            else
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new TextBlock { Text = "silero_vad.onnx.gz · 约 1.9 MB", FontSize = 11.5, Foreground = (Brush)FindResource("Brush.TextDim"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(left, 0);
                grid.Children.Add(left);
                var dl = new Button { Content = "下载", Style = (Style)FindResource("BtnSmall") };
                System.Windows.Automation.AutomationProperties.SetAutomationId(dl, "VadDownload");
                dl.Click += (s, e) => StartVadDownload();
                Grid.SetColumn(dl, 1);
                grid.Children.Add(dl);
                VadActionPanel.Children.Add(grid);
            }
        }

        private async void StartVadDownload()
        {
            if (_setupDownloading)
            {
                ShowToast("首次引导的下载正在进行，请稍候或先在引导里取消");
                return;
            }
            if (_vadCts != null) return;
            try { Directory.CreateDirectory(_modelDir); }
            catch (Exception ex) { ShowToast("无法创建模型目录：" + ex.Message); return; }

            var cts = new CancellationTokenSource();
            _vadCts = cts;
            RefreshModelUi();
            UpdateRuntimeUi();

            var progress = new Progress<DownloadProgressInfo>(p =>
            {
                if (_vadBar == null) return;
                double mb = p.Bytes / 1048576.0;
                if (p.Total > 0)
                {
                    _vadBytesText.Text = mb.ToString("0.00", CultureInfo.InvariantCulture) + " / " + (p.Total / 1048576.0).ToString("0.00", CultureInfo.InvariantCulture) + " MB";
                    _vadBar.Value = Math.Max(0, Math.Min(100, p.Percent));
                }
                else
                {
                    _vadBytesText.Text = mb.ToString("0.00", CultureInfo.InvariantCulture) + " MB";
                }
                _vadSpeedText.Text = p.SpeedMBs.ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
            });

            bool ok = false;
            try
            {
                await ModelDownloader.DownloadAsync(ModelCatalog.VadFileName, Path.Combine(_modelDir, ModelCatalog.VadFileName), progress, cts.Token, _settings.ModelSource);
                ok = true;
                ShowToast("Silero VAD 已下载并就绪");
            }
            catch (OperationCanceledException)
            {
                ShowToast("已取消下载 Silero VAD");
            }
            catch (Exception ex)
            {
                ShowToast("VAD 下载失败：" + ex.Message);
            }
            finally
            {
                _vadCts = null;
                try { cts.Dispose(); } catch { }
                RefreshModelUi();
                UpdateRuntimeUi();
            }

            if (ok && _engineState != EngineState.Recording) LoadCurrentModel();
        }

        // ==================== 本地模型 / 目录 ====================

        private void BtnAddLocal_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择语音识别模型或 Silero VAD 文件",
                Filter = "模型与语音检测 (*.tzf;*.tzf.gz;silero_vad.onnx;silero_vad.onnx.gz)|*.tzf;*.tzf.gz;silero_vad.onnx;silero_vad.onnx.gz|语音识别模型 (*.tzf;*.tzf.gz)|*.tzf;*.tzf.gz|所有文件 (*.*)|*.*",
                Multiselect = false,
                CheckFileExists = true,
            };
            if (dlg.ShowDialog(this) != true) return;
            string src = dlg.FileName;
            string name = Path.GetFileName(src);
            string lower = name.ToLowerInvariant();
            bool isModel = lower.EndsWith(".tzf") || lower.EndsWith(".tzf.gz");
            bool isVad = lower == "silero_vad.onnx" || lower == "silero_vad.onnx.gz";
            if (!isModel && !isVad)
            {
                ShowToast("只支持 .tzf / .tzf.gz 模型文件或 silero_vad.onnx(.gz)");
                return;
            }
            try
            {
                Directory.CreateDirectory(_modelDir);
                string fullSrc = Path.GetFullPath(src);
                string dest = Path.GetFullPath(Path.Combine(_modelDir, name));
                if (!string.Equals(fullSrc, dest, StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(dest))
                    {
                        ShowToast("模型目录里已有同名文件：" + name);
                        return;
                    }
                    File.Copy(src, dest, false);
                }
            }
            catch (Exception ex)
            {
                ShowToast("添加失败：" + ex.Message);
                return;
            }

            if (isVad)
            {
                ShowToast("已添加 Silero VAD：" + name);
                RefreshModelUi();
                UpdateRuntimeUi();
                if (_engineState != EngineState.Recording) LoadCurrentModel();
                return;
            }

            string id = lower.EndsWith(".tzf.gz") ? name.Substring(0, name.Length - 3) : name;
            bool selectedMissing = ModelStore.FindInstalledFile(_modelDir, _settings.SelectedModelId) == null;
            if (selectedMissing)
            {
                _settings.SelectedModelId = id;
                _settings.Save();
            }
            ShowToast("已添加本地模型：" + name);
            RefreshModelUi();
            UpdateRuntimeUi();
            if (selectedMissing && _engineState != EngineState.Recording) LoadCurrentModel();
        }

        private void BtnChangeDir_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "选择模型保存目录";
                dlg.ShowNewFolderButton = true;
                if (Directory.Exists(_modelDir)) dlg.SelectedPath = _modelDir;
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                if (string.IsNullOrWhiteSpace(dlg.SelectedPath)) return;
                _settings.ModelDir = dlg.SelectedPath;
                _modelDir = _settings.ModelDir;
                _settings.Save();
                RefreshModelUi();
                UpdateRuntimeUi();
                if (_engineState != EngineState.Recording) LoadCurrentModel();
            }
        }

        // ==================== 加载当前模型 ====================

        private void LoadCurrentModel()
        {
            if (_cleanedUp) return;
            if (_engineState == EngineState.Recording) return;

            List<ModelInfo> list;
            try { list = ModelStore.Discover(_modelDir, _settings.SelectedModelId); }
            catch { list = new List<ModelInfo>(); }

            var current = list.FirstOrDefault(m => m.IsInstalled && string.Equals(m.Id, _settings.SelectedModelId, StringComparison.OrdinalIgnoreCase));
            if (current == null) current = list.FirstOrDefault(m => m.IsInstalled);

            if (current == null)
            {
                // 没有已安装模型时保留用户在引导里选择的目标语言（如 ja.tzf），
                // 让听写页引导卡片按该语言提示下载；Normalize 会在为空时回落到 zh.tzf。
                if (string.IsNullOrWhiteSpace(_settings.SelectedModelId)) _settings.SelectedModelId = ModelCatalog.DefaultModelId;
                _engine.UnloadModel();
                UpdateRuntimeUi();
                return;
            }

            if (!string.Equals(current.Id, _settings.SelectedModelId, StringComparison.OrdinalIgnoreCase))
            {
                _settings.SelectedModelId = current.Id;
                _settings.Save();
                RefreshModelUi();
            }

            string vadPath = ModelStore.FindVadFile(_modelDir);
            if (vadPath == null)
            {
                _engine.UnloadModel();
                UpdateRuntimeUi();
                ShowToast("缺少 Silero VAD，请在“模型与组件”里下载");
                return;
            }

            string modelPath = current.InstalledPath;
            int threads = _settings.Threads;
            string cacheDir = AppSettings.CacheDir;

            RtModelState.Text = "加载中";
            RtModelState.Foreground = Brush("Brush.WarningText");
            SetStatus("加载中", "#FFFFD866", "#FF2B1D10", "#FFD9A83C");

            Task.Run(() =>
            {
                string err1, err2;
                string rawAsr = ModelStore.EnsureRawFile(modelPath, cacheDir, out err1);
                string rawVad = ModelStore.EnsureRawFile(vadPath, cacheDir, out err2);
                if (rawAsr == null || rawVad == null)
                {
                    string msg = err1 ?? err2 ?? "模型解压失败";
                    Dispatcher.BeginInvoke(new Action(() => OnEngineStateChangedOnUi(EngineState.Error, msg)));
                    return;
                }
                _engine.ReloadModel(rawAsr, rawVad, threads);
            });
        }
    }
}
