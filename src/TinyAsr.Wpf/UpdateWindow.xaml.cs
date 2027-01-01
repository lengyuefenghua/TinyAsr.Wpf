using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using TinyAsr.Wpf.Models;
using TinyAsr.Wpf.Services;

namespace TinyAsr.Wpf
{
    /// <summary>
    /// 发现新版本时弹出的提示窗口：显示更新说明，可打开发布页或下载更新 zip（下载完成后由用户退出程序手动替换）。
    /// </summary>
    public partial class UpdateWindow : Window
    {
        private readonly UpdateInfo _info;
        private CancellationTokenSource _downloadCts;
        private bool _downloaded;
        private string _downloadedPath = "";
        private bool _closed;

        public UpdateWindow(UpdateInfo info)
        {
            _info = info ?? throw new ArgumentNullException("info");
            InitializeComponent();
            Loaded += (s, e) => ApplyInfo();
            Closing += OnClosing;
        }

        private void ApplyInfo()
        {
            string tag = string.IsNullOrEmpty(_info.LatestTag) ? "v" + _info.LatestVersion : _info.LatestTag;
            HeadlineText.Text = _info.HasUpdate ? "发现新版本 " + tag : "版本信息 " + tag;
            string sub = "当前版本 " + _info.CurrentVersion + "  ·  最新版本 " + _info.LatestVersion;
            if (!string.IsNullOrEmpty(_info.ReleaseName) && !string.Equals(_info.ReleaseName, tag, StringComparison.OrdinalIgnoreCase))
                sub += "  ·  " + _info.ReleaseName;
            SubText.Text = sub;
            NotesText.Text = string.IsNullOrEmpty(_info.Notes) ? "（该版本没有填写更新说明）" : _info.Notes;
            NotesScroll.ScrollToHome();
            BtnReleasePage.IsEnabled = !string.IsNullOrEmpty(_info.ReleaseUrl);

            if (string.IsNullOrEmpty(_info.ZipUrl))
            {
                BtnDownload.Visibility = Visibility.Collapsed;
            }
            else
            {
                BtnDownload.Visibility = Visibility.Visible;
                BtnDownload.Content = _info.ZipSize > 0
                    ? "下载更新包（" + (_info.ZipSize / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB）"
                    : "下载更新包";
            }
            StatusText.Text = "下载后请退出随声听写，解压并替换程序目录；配置与模型会保留。";
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            _closed = true;
            var cts = _downloadCts;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        private async void BtnDownload_Click(object sender, RoutedEventArgs e)
        {
            if (_downloaded)
            {
                OpenDownloadFolder();
                return;
            }
            if (_downloadCts != null)
            {
                // 正下载中：按钮充当「取消下载」
                try { _downloadCts.Cancel(); } catch { }
                BtnDownload.IsEnabled = false;
                StatusText.Text = "正在取消下载…";
                return;
            }
            if (string.IsNullOrEmpty(_info.ZipUrl)) return;

            string dest;
            try
            {
                dest = ResolveDestination();
            }
            catch (Exception ex)
            {
                StatusText.Text = "无法准备下载目录：" + ex.Message;
                return;
            }

            var cts = new CancellationTokenSource();
            _downloadCts = cts;
            BtnDownload.Content = "取消下载";
            BtnReleasePage.IsEnabled = false;
            StatusText.Text = "正在下载更新包…";
            try
            {
                var progress = new Progress<DownloadProgressInfo>(p =>
                {
                    if (_closed || !ReferenceEquals(_downloadCts, cts)) return;
                    StatusText.Text = FormatProgress(p);
                });
                await UpdateChecker.DownloadAsync(_info, dest, progress, cts.Token);
                if (_closed || !ReferenceEquals(_downloadCts, cts)) return;
                _downloaded = true;
                _downloadedPath = dest;
                BtnDownload.IsEnabled = true;
                BtnDownload.Content = "打开所在文件夹";
                BtnReleasePage.IsEnabled = !string.IsNullOrEmpty(_info.ReleaseUrl);
                StatusText.Text = "已下载并校验：" + dest + "。请退出随声听写后解压替换程序文件。";
            }
            catch (OperationCanceledException)
            {
                if (_closed || !ReferenceEquals(_downloadCts, cts)) return;
                BtnDownload.IsEnabled = true;
                BtnDownload.Content = "重新下载";
                BtnReleasePage.IsEnabled = !string.IsNullOrEmpty(_info.ReleaseUrl);
                StatusText.Text = "已取消下载。";
            }
            catch (Exception ex)
            {
                if (_closed || !ReferenceEquals(_downloadCts, cts)) return;
                BtnDownload.IsEnabled = true;
                BtnDownload.Content = "重试下载";
                BtnReleasePage.IsEnabled = !string.IsNullOrEmpty(_info.ReleaseUrl);
                StatusText.Text = "下载失败：" + ex.Message;
            }
            finally
            {
                if (ReferenceEquals(_downloadCts, cts)) _downloadCts = null;
                try { cts.Dispose(); } catch { }
                if (!_closed && _downloadCts == null) BtnDownload.IsEnabled = true;
            }
        }

        private static string FormatProgress(DownloadProgressInfo p)
        {
            if (p == null) return "正在下载更新包…";
            string mb = (p.Bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);
            string speed = p.SpeedMBs.ToString("0.0", CultureInfo.InvariantCulture);
            if (p.Total > 0)
            {
                string total = (p.Total / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);
                return "正在下载：" + p.Percent + "% · " + mb + " / " + total + " MB · " + speed + " MB/s";
            }
            return "正在下载：" + mb + " MB · " + speed + " MB/s";
        }

        private string ResolveDestination()
        {
            string downloads = "";
            try { downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"); } catch { }
            if (string.IsNullOrEmpty(downloads)) downloads = Path.Combine(Path.GetTempPath(), "TinyAsr.Wpf-updates");
            try { Directory.CreateDirectory(downloads); }
            catch
            {
                downloads = Path.Combine(Path.GetTempPath(), "TinyAsr.Wpf-updates");
                Directory.CreateDirectory(downloads);
            }
            string name = Path.GetFileName(_info.ZipName ?? "");
            if (string.IsNullOrEmpty(name)) name = "TinyAsr.Wpf-v" + _info.LatestVersion + "-win-x64.zip";
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) name += ".zip";
            return Path.Combine(downloads, name);
        }

        private void OpenDownloadFolder()
        {
            try
            {
                if (!string.IsNullOrEmpty(_downloadedPath) && File.Exists(_downloadedPath))
                {
                    var psi = new ProcessStartInfo("explorer.exe", "/select,\"" + _downloadedPath + "\"") { UseShellExecute = true };
                    Process.Start(psi);
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = "无法打开文件夹：" + ex.Message;
            }
        }

        private void BtnReleasePage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrEmpty(_info.ReleaseUrl)) return;
                var psi = new ProcessStartInfo(_info.ReleaseUrl) { UseShellExecute = true };
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                StatusText.Text = "无法打开发布页：" + ex.Message;
            }
        }
    }
}
