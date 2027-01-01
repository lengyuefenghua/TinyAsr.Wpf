using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TinyAsr.Wpf.Models;
using TinyAsr.Wpf.Services;

namespace EngineSmoke
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0] : "engine";
            Console.OutputEncoding = Encoding.UTF8;
            if (mode == "mic") return TestMic(args);
            if (mode == "inject") return TestInject();
            if (mode == "trigger") return TestTrigger();
            if (mode == "download") return TestDownload();
            if (mode == "hud") return TestHud(args.Length > 1 ? args[1] : "speak", args.Length > 2 ? int.Parse(args[2]) : 8);
            if (mode == "commit") return TestCommit();
            if (mode == "onboarding") return TestOnboarding();
            if (mode == "update") return TestUpdate(args.Length > 1 && args[1] == "live", args.Length > 1 && args[1] == "ui");
            if (mode == "updater") return TestUpdater();
            if (mode == "overlay") return TestOverlayLifecycle();
            return TestEngine(args.Length > 1 ? args[1] : "scripts\\tts-test.wav");
        }

        // 更新检查纯逻辑回归（不联网）：版本号解析/比较、GitHub Release JSON 解析、
        // 更新包 zip 与 .sha256 资产选择、非 GitHub https 链接过滤。传 live 时额外真实请求一次 API。
        private static int TestUpdate(bool live, bool ui)
        {
            try
            {
                bool verOk = UpdateChecker.NormalizeTagVersion("v0.6.2") == "0.6.2"
                    && UpdateChecker.NormalizeTagVersion(" 0.10.0 ") == "0.10.0"
                    && UpdateChecker.NormalizeTagVersion("bad") == ""
                    && UpdateChecker.IsNewerVersion("v0.6.2", "0.6.1")
                    && UpdateChecker.IsNewerVersion("0.6.10", "0.6.2")
                    && UpdateChecker.IsNewerVersion("v0.7", "0.6.2")
                    && !UpdateChecker.IsNewerVersion("v0.6.2", "0.6.2")
                    && !UpdateChecker.IsNewerVersion("v0.6.1", "0.6.2")
                    && !UpdateChecker.IsNewerVersion("garbage", "0.6.2");
                Console.WriteLine("[update] versions=" + verOk + " current=" + UpdateChecker.CurrentVersion());

                const string sample = @"{
                  ""tag_name"": ""v0.6.3"",
                  ""name"": ""随声听写 v0.6.3"",
                  ""html_url"": ""https://github.com/lengyuefenghua/TinyAsr.Wpf/releases/tag/v0.6.3"",
                  ""body"": ""## [0.6.3]\r\n\r\n### 修复\r\n- 测试更新说明"",
                  ""assets"": [
                    { ""name"": ""TinyAsr.Wpf-win-x64.zip.sha256"", ""size"": 96, ""browser_download_url"": ""https://github.com/lengyuefenghua/TinyAsr.Wpf/releases/download/v0.6.3/TinyAsr.Wpf-win-x64.zip.sha256"" },
                    { ""name"": ""TinyAsr.Wpf-win-x64.zip"", ""size"": 7340032, ""digest"": ""sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"", ""browser_download_url"": ""https://github.com/lengyuefenghua/TinyAsr.Wpf/releases/download/v0.6.3/TinyAsr.Wpf-win-x64.zip"" }
                  ]
                }";
                var info = UpdateChecker.ParseReleaseJson(sample, "0.6.2");
                bool parseOk = info.HasUpdate && info.LatestVersion == "0.6.3" && info.LatestTag == "v0.6.3"
                    && info.CurrentVersion == "0.6.2"
                    && info.ReleaseUrl == "https://github.com/lengyuefenghua/TinyAsr.Wpf/releases/tag/v0.6.3"
                    && info.Notes.IndexOf("测试更新说明", StringComparison.Ordinal) >= 0
                    && info.ZipName == "TinyAsr.Wpf-win-x64.zip"
                    && info.ZipUrl.EndsWith("/TinyAsr.Wpf-win-x64.zip", StringComparison.Ordinal)
                    && info.ZipSize == 7340032
                    && info.ZipSha256 == "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
                    && info.Sha256Url.EndsWith("/TinyAsr.Wpf-win-x64.zip.sha256", StringComparison.Ordinal);
                var same = UpdateChecker.ParseReleaseJson(sample, "0.6.3");
                bool sameOk = !same.HasUpdate && same.LatestVersion == "0.6.3";
                const string older = @"{""tag_name"":""v0.6.1"",""html_url"":""https://github.com/lengyuefenghua/TinyAsr.Wpf/releases/tag/v0.6.1"",""body"":"""",""assets"":[ {""name"":""TinyAsr.Wpf-v0.6.1-win-x64.zip"",""size"":1024,""browser_download_url"":""http://evil.example/TinyAsr.Wpf-v0.6.1-win-x64.zip""} ]}";
                var oldInfo = UpdateChecker.ParseReleaseJson(older, "0.6.2");
                bool olderOk = !oldInfo.HasUpdate && oldInfo.ZipUrl == "" && oldInfo.ReleaseUrl.StartsWith("https://github.com/", StringComparison.Ordinal);
                Console.WriteLine("[update] parse=" + parseOk + " same=" + sameOk + " olderAndUnsafeZipFiltered=" + olderOk);

                // 更新包下载源候选地址：官方 / gh-proxy 镜像的优先级，以及 .sha256 小文件始终官方优先
                var candInfo = new UpdateInfo
                {
                    ZipUrl = "https://github.com/lengyuefenghua/TinyAsr.Wpf/releases/download/v0.6.4/TinyAsr.Wpf-v0.6.4-win-x64.zip",
                    Sha256Url = "https://github.com/lengyuefenghua/TinyAsr.Wpf/releases/download/v0.6.4/TinyAsr.Wpf-v0.6.4-win-x64.zip.sha256",
                };
                var autoUrls = UpdateChecker.CandidateDownloadUrls(candInfo, ModelCatalog.SourceAuto);
                var mirrorUrls = UpdateChecker.CandidateDownloadUrls(candInfo, ModelCatalog.SourceMirror);
                var officialUrls = UpdateChecker.CandidateDownloadUrls(candInfo, ModelCatalog.SourceOfficial);
                var shaMirror = UpdateChecker.CandidateSha256Urls(candInfo, ModelCatalog.SourceMirror);
                var objectUrls = UpdateChecker.CandidateDownloadUrls(new UpdateInfo { ZipUrl = "https://objects.githubusercontent.com/a.zip" }, ModelCatalog.SourceAuto);
                int mirrorCount = ModelCatalog.MirrorPrefixes.Length;
                bool mirrorsOk = true;
                for (int i = 0; i < mirrorCount; i++)
                {
                    string expect = ModelCatalog.MirrorPrefixes[i] + candInfo.ZipUrl;
                    if (autoUrls.Count <= i + 1 || autoUrls[i + 1] != expect) mirrorsOk = false;
                    if (mirrorUrls.Count <= i || mirrorUrls[i] != expect) mirrorsOk = false;
                }
                bool candOk = autoUrls.Count == 1 + mirrorCount && mirrorUrls.Count == 1 + mirrorCount && officialUrls.Count == 1
                    && autoUrls[0] == candInfo.ZipUrl && mirrorUrls[mirrorCount] == candInfo.ZipUrl && officialUrls[0] == candInfo.ZipUrl
                    && mirrorsOk
                    && shaMirror.Count == 1 + mirrorCount && shaMirror[0] == candInfo.Sha256Url
                    && shaMirror[1] == ModelCatalog.MirrorPrefixes[0] + candInfo.Sha256Url
                    && objectUrls.Count == 1 && objectUrls[0] == "https://objects.githubusercontent.com/a.zip"
                    && UpdateChecker.CandidateDownloadUrls(null, "auto").Count == 0
                    && UpdateChecker.CandidateSha256Urls(new UpdateInfo { Sha256Url = candInfo.Sha256Url, ZipSha256 = new string('a', 64) }, "auto").Count == 0;
                Console.WriteLine("[update] mirrorCandidates=" + candOk + " auto=" + autoUrls.Count + " mirror=" + mirrorUrls.Count + " official=" + officialUrls.Count);

                bool uiOk = true;
                if (ui)
                {
                    var app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                    if (app.Resources.MergedDictionaries.Count == 0)
                    {
                        app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/TinyAsr.Wpf;component/Themes/Styles.xaml", UriKind.Absolute)
                        });
                    }
                    var w = new TinyAsr.Wpf.UpdateWindow(info, ModelCatalog.SourceMirror);
                    w.Show();
                    WaitUi(300);
                    uiOk = w.IsVisible;
                    w.Close();
                    WaitUi(100);
                    uiOk = uiOk && !w.IsVisible;
                    var ap = new TinyAsr.Wpf.AdminPromptWindow(true);
                    ap.Show();
                    WaitUi(300);
                    bool apShown = ap.IsVisible;
                    ap.Close();
                    WaitUi(100);
                    uiOk = uiOk && apShown && !ap.IsVisible;
                    Console.WriteLine("[update] UpdateWindow and AdminPromptWindow shown and closed=" + uiOk);
                }

                bool ok = verOk && parseOk && sameOk && olderOk && candOk && uiOk;
                if (live)
                {
                    try
                    {
                        var liveInfo = UpdateChecker.CheckAsync().GetAwaiter().GetResult();
                        Console.WriteLine("[update] live latest=" + liveInfo.LatestTag + " current=" + liveInfo.CurrentVersion
                            + " hasUpdate=" + liveInfo.HasUpdate + " zip=" + liveInfo.ZipName);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[update] live failed: " + ex.Message);
                        ok = false;
                    }
                }
                Console.WriteLine("[update] " + (ok ? "PASS" : "FAIL"));
                return ok ? 0 : 3;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[update] FAILED: " + ex);
                return 2;
            }
        }

        // 悬浮条生命周期回归（不依赖真实键鼠 / 真实窗口激活）：
        // 录音中途的定稿不能提前淡出；后续实时文本仍能显示；Complete 之后才停留并淡出。
        private static int TestOverlayLifecycle()
        {
            try
            {
                var app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                if (app.Resources.MergedDictionaries.Count == 0)
                {
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/TinyAsr.Wpf;component/Themes/Styles.xaml", UriKind.Absolute)
                    });
                }
                var overlay = new TinyAsr.Wpf.OverlayWindow();
                var t = typeof(TinyAsr.Wpf.OverlayWindow);
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var sflags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
                Func<string, object> field = name => t.GetField(name, flags).GetValue(overlay);
                Func<bool> active = () => (bool)field("_active");
                Func<bool> hasFinal = () => (bool)field("_hasFinal");
                var bubbleText = (System.Windows.Controls.TextBlock)t.GetField("BubbleText", flags).GetValue(overlay);
                var bubbleHost = (System.Windows.Controls.StackPanel)t.GetField("BubbleHost", flags).GetValue(overlay);
                var bubble = (System.Windows.Controls.Border)t.GetField("Bubble", flags).GetValue(overlay);
                var micBadge = (System.Windows.Controls.Border)t.GetField("MicBadge", flags).GetValue(overlay);
                var recFill = (System.Windows.Media.Brush)t.GetField("MicRecordingFill", sflags).GetValue(null);
                var idleFill = (System.Windows.Media.Brush)t.GetField("MicIdleFill", sflags).GetValue(null);
                overlay.LevelProvider = () => 0.0005;

                // 1) 中途定稿：超过原来的 1.1s 停留 + 0.23s 淡出时间，悬浮条仍可见、保持红石红、气泡为定稿文字
                overlay.Begin();
                WaitUi(150);
                overlay.Commit("第一句。");
                WaitUi(1500);
                bool midStays = overlay.IsVisible && active() && hasFinal()
                    && bubbleHost.Visibility == System.Windows.Visibility.Visible && bubbleText.Text == "第一句。"
                    && ReferenceEquals(micBadge.Background, recFill);

                // 2) 下一句实时文本：显示在已定稿句子之后（换行），且不提前淡出
                overlay.SetText("第二句正在说");
                WaitUi(1300);
                bool nextPartial = overlay.IsVisible && active() && !hasFinal()
                    && bubbleText.Text == "第一句。\n第二句正在说"
                    && ReferenceEquals(micBadge.Background, recFill)
                    && bubbleHost.Visibility == System.Windows.Visibility.Visible;

                // 3) 第二句定稿：追加为第二行；再来第三句实时文本后定稿，全部保留
                overlay.Commit("第二句。");
                WaitUi(120);
                bool secondCommit = bubbleText.Text == "第一句。\n第二句。";
                overlay.SetText("第三句正在说");
                WaitUi(120);
                bool thirdPartial = bubbleText.Text == "第一句。\n第二句。\n第三句正在说";
                overlay.Commit("第三句。");
                WaitUi(120);
                bool thirdCommit = bubbleText.Text == "第一句。\n第二句。\n第三句。" && hasFinal() && active();
                Console.WriteLine("[overlay] midCommitStays=" + midStays + " nextPartial=" + nextPartial + " secondCommit=" + secondCommit
                    + " thirdPartial=" + thirdPartial + " thirdCommit=" + thirdCommit);

                // 4) 结束时保留全部已定稿行，方块变石头灰，停留约 1.1s + 淡出后隐藏并恢复默认高度
                overlay.Complete();
                WaitUi(700);
                bool finalHolds = overlay.IsVisible && active() && ReferenceEquals(micBadge.Background, idleFill)
                    && bubbleText.Text == "第一句。\n第二句。\n第三句。";
                WaitUi(950);
                bool finalHides = !overlay.IsVisible && !active() && Math.Abs(overlay.Height - 300) < 0.5;
                Console.WriteLine("[overlay] finalHolds=" + finalHolds + " finalHides=" + finalHides);

                // 5) 空实时文本不会清掉已定稿句子
                overlay.Begin();
                WaitUi(150);
                overlay.Commit("保留句。");
                overlay.SetText("临时句");
                overlay.SetText("");
                WaitUi(100);
                bool emptyKeepsFinal = bubbleText.Text == "保留句。" && bubbleHost.Visibility == System.Windows.Visibility.Visible;
                overlay.Cancel();
                WaitUi(600);

                // 6) 无定稿的 Complete：约 260ms grace + 230ms 淡出后隐藏
                overlay.Begin();
                WaitUi(150);
                overlay.SetText("还没定稿");
                overlay.Complete();
                WaitUi(900);
                bool noFinalHides = !overlay.IsVisible && !active();

                // 7) Complete 先到（无定稿 grace 内）、最终定稿随后到 -> 改为停留约 1.1s 再淡出
                overlay.Begin();
                WaitUi(150);
                overlay.Complete();
                WaitUi(120);
                overlay.Commit("迟到的定稿。");
                WaitUi(650);
                bool lateCommitHolds = overlay.IsVisible && active() && bubbleText.Text == "迟到的定稿。";
                WaitUi(850);
                bool lateCommitHides = !overlay.IsVisible && !active();
                Console.WriteLine("[overlay] emptyKeepsFinal=" + emptyKeepsFinal + " noFinalHides=" + noFinalHides
                    + " lateCommitHolds=" + lateCommitHolds + " lateCommitHides=" + lateCommitHides);

                // 8) 长会话：所有定稿逐行累积并完整显示在窗口内；窗口向上撑高时麦克风位置保持不动
                overlay.Begin();
                WaitUi(200);
                double micYBefore = overlay.Top + micBadge.TranslatePoint(new System.Windows.Point(28, 28), overlay).Y;
                var longParts = new List<string>();
                for (int i = 1; i <= 8; i++)
                {
                    overlay.SetText("第" + i + "句正在说，这是一段比较长的实时识别文字用来验证自动换行。");
                    overlay.Commit("第" + i + "句已经定稿，这是一段比较长的句子用来验证逐句换行和全部内容都显示。");
                    longParts.Add("第" + i + "句已经定稿，这是一段比较长的句子用来验证逐句换行和全部内容都显示。");
                }
                overlay.SetText("第9句正在说。");
                longParts.Add("第9句正在说。");
                WaitUi(250);
                string expectedLong = string.Join("\n", longParts);
                var bubbleTop = bubble.TranslatePoint(new System.Windows.Point(0, 0), overlay);
                var bubbleBottom = bubble.TranslatePoint(new System.Windows.Point(0, bubble.ActualHeight), overlay);
                double micYAfter = overlay.Top + micBadge.TranslatePoint(new System.Windows.Point(28, 28), overlay).Y;
                bool longOk = bubbleText.Text == expectedLong
                    && overlay.Width == 740 && overlay.Height > 300
                    && bubbleTop.Y >= -0.5 && bubbleBottom.Y <= overlay.ActualHeight + 0.5
                    && Math.Abs(micYAfter - micYBefore) < 3.0
                    && bubbleText.TextTrimming == System.Windows.TextTrimming.None
                    && double.IsInfinity(bubbleText.MaxHeight);
                bool micInside = micBadge.TranslatePoint(new System.Windows.Point(0, 0), overlay).Y + micBadge.ActualHeight <= overlay.ActualHeight + 0.5;
                Console.WriteLine("[overlay] longContent=" + longOk + " height=" + overlay.Height + " bubbleTop=" + bubbleTop.Y.ToString("0.0")
                    + " bubbleBottom=" + bubbleBottom.Y.ToString("0.0") + " micDelta=" + (micYAfter - micYBefore).ToString("0.0") + " micInside=" + micInside);
                // 最后一句定稿、松开/结束：全部内容保留到淡出
                overlay.Commit("第9句。");
                overlay.Release();
                overlay.Complete();
                WaitUi(700);
                string expectedFinalLong = string.Join("\n", longParts.GetRange(0, longParts.Count - 1)) + "\n第9句。";
                var bubbleTopFinal = bubble.TranslatePoint(new System.Windows.Point(0, 0), overlay);
                var bubbleBottomFinal = bubble.TranslatePoint(new System.Windows.Point(0, bubble.ActualHeight), overlay);
                bool longHolds = overlay.IsVisible && bubbleText.Text == expectedFinalLong
                    && bubbleTopFinal.Y >= -0.5 && bubbleBottomFinal.Y <= overlay.ActualHeight + 0.5;
                overlay.Cancel();
                WaitUi(600);
                bool longHides = !overlay.IsVisible && Math.Abs(overlay.Height - 300) < 0.5;
                Console.WriteLine("[overlay] longHolds=" + longHolds + " longHides=" + longHides);

                bool ok = midStays && nextPartial && secondCommit && thirdPartial && thirdCommit
                    && finalHolds && finalHides && emptyKeepsFinal && noFinalHides && lateCommitHolds && lateCommitHides
                    && longOk && micInside && longHolds && longHides;
                Console.WriteLine("[overlay] " + (ok ? "PASS" : "FAIL"));
                overlay.Close();
                return ok ? 0 : 3;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[overlay] FAILED: " + ex);
                return 2;
            }
        }

        private static void WaitUi(int ms)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        // 首次使用引导的纯逻辑与配置兼容回归（不涉及界面、不读写磁盘）
        private static int TestOnboarding()
        {
            bool setupOk = OnboardingPolicy.NeedsSetup(false, false)
                && OnboardingPolicy.NeedsSetup(true, false)
                && OnboardingPolicy.NeedsSetup(false, true)
                && !OnboardingPolicy.NeedsSetup(true, true);
            bool wizardOk = OnboardingPolicy.ShouldShowWizard(false, false, false, false)
                && OnboardingPolicy.ShouldShowWizard(true, false, false, false)
                && OnboardingPolicy.ShouldShowWizard(false, true, false, false)
                && !OnboardingPolicy.ShouldShowWizard(true, true, false, false)
                && !OnboardingPolicy.ShouldShowWizard(false, false, true, false)
                && !OnboardingPolicy.ShouldShowWizard(false, false, false, true);
            bool markOk = OnboardingPolicy.ShouldAutoMarkDone(true, true, false)
                && !OnboardingPolicy.ShouldAutoMarkDone(true, true, true)
                && !OnboardingPolicy.ShouldAutoMarkDone(true, false, false)
                && !OnboardingPolicy.ShouldAutoMarkDone(false, true, false)
                && !OnboardingPolicy.ShouldAutoMarkDone(false, false, false);
            Console.WriteLine("[onboarding] policy needsSetup=" + setupOk + " wizard=" + wizardOk + " autoMarkDone=" + markOk);

            bool defaultsOk = false, oldCompatOk = false, roundTripOk = false;
            try
            {
                var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                var defaults = new AppSettings();
                // 新配置默认标准权限（不弹 UAC），首次引导里默认开启开机自启由向导处理
                defaultsOk = defaults.OnboardingDone == false && defaults.RunAsAdmin == false;

                // 旧版 settings.json 没有 OnboardingDone / RunAsAdmin 字段：应回落为 false，其余字段保持
                var old = ser.Deserialize<AppSettings>("{\"Trigger\":\"custom\",\"CustomTriggerVk\":160}");
                oldCompatOk = old != null && old.OnboardingDone == false && old.RunAsAdmin == false && old.Trigger == "custom" && old.CustomTriggerVk == 160;

                // 新字段序列化 / 反序列化往返
                var s = new AppSettings { OnboardingDone = true };
                string json = ser.Serialize(s);
                var back = ser.Deserialize<AppSettings>(json);
                roundTripOk = back != null && back.OnboardingDone == true && json.IndexOf("OnboardingDone", StringComparison.Ordinal) >= 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[onboarding] settings FAILED: " + ex.Message);
            }
            Console.WriteLine("[onboarding] settings defaults=" + defaultsOk + " oldCompat=" + oldCompatOk + " roundTrip=" + roundTripOk);

            bool ok = setupOk && wizardOk && markOk && defaultsOk && oldCompatOk && roundTripOk;
            Console.WriteLine("[onboarding] " + (ok ? "PASS" : "FAIL"));
            return ok ? 0 : 3;
        }

        // 识别记录（稿纸时间线）与统计的回归：通过反射调用 MainWindow.Engine_CommitReceived，不弹主窗口
        private static int TestCommit()
        {
            try
            {
                var app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                if (app.Resources.MergedDictionaries.Count == 0)
                {
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/TinyAsr.Wpf;component/Themes/Styles.xaml", UriKind.Absolute)
                    });
                }
                var win = new TinyAsr.Wpf.MainWindow();
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var t = typeof(TinyAsr.Wpf.MainWindow);
                t.GetField("_sessionPreviewOnly", flags).SetValue(win, true);
                t.GetField("_recordingUi", flags).SetValue(win, true);
                var commit = t.GetMethod("Engine_CommitReceived", flags);
                const string a = "今天下午三点开会，记得带上项目文档。";
                const string b = "第二句测试。";
                commit.Invoke(win, new object[] { a });
                commit.Invoke(win, new object[] { b });
                var frame = new System.Windows.Threading.DispatcherFrame();
                var end = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                end.Tick += (s, e) => { end.Stop(); frame.Continue = false; };
                end.Start();
                System.Windows.Threading.Dispatcher.PushFrame(frame);

                var panel = (System.Windows.Controls.StackPanel)t.GetField("TranscriptPanel", flags).GetValue(win);
                var count = (System.Windows.Controls.TextBlock)t.GetField("StatCountText", flags).GetValue(win);
                var chars = (System.Windows.Controls.TextBlock)t.GetField("StatCharsText", flags).GetValue(win);
                var empty = (System.Windows.Controls.StackPanel)t.GetField("EmptyTranscript", flags).GetValue(win);
                int expect = a.Length + b.Length;
                bool ok = panel.Children.Count == 2 && count.Text == "2" && chars.Text == expect.ToString() && empty.Visibility != System.Windows.Visibility.Visible;
                Console.WriteLine("[commit] records=" + panel.Children.Count + " stats=" + count.Text + " 条 / " + chars.Text + " 字 (expect " + expect + ") emptyHidden=" + (empty.Visibility != System.Windows.Visibility.Visible));
                var clear = t.GetMethod("BtnClear_Click", flags);
                clear.Invoke(win, new object[] { win, new System.Windows.RoutedEventArgs() });
                ok = ok && panel.Children.Count == 0 && count.Text == "0" && chars.Text == "0" && empty.Visibility == System.Windows.Visibility.Visible;
                Console.WriteLine("[commit] after clear records=" + panel.Children.Count + " stats=" + count.Text + "/" + chars.Text + " -> " + (ok ? "PASS" : "FAIL"));
                t.GetMethod("Cleanup", flags).Invoke(win, null);
                return ok ? 0 : 3;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[commit] FAILED: " + ex);
                return 2;
            }
        }

        // 悬浮识别条视觉自测：不依赖真实麦克风，用合成电平/示例文字驱动真实 OverlayWindow
        private static int TestHud(string stage, int seconds)
        {
            try
            {
                var app = System.Windows.Application.Current ?? new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/TinyAsr.Wpf;component/Themes/Styles.xaml", UriKind.Absolute)
                });
                var overlay = new TinyAsr.Wpf.OverlayWindow();
                bool speaking = stage == "speak" || stage == "final";
                overlay.LevelProvider = speaking
                    ? (Func<double>)(() => 0.085 + 0.045 * Math.Sin(Environment.TickCount / 130.0))
                    : () => 0.0005;
                overlay.Begin();
                if (speaking)
                {
                    overlay.SetText("今天下午三点开会，记得带上项目文档…");
                    if (stage == "final")
                    {
                        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                        t.Tick += (s, e) => { t.Stop(); overlay.Commit("今天下午三点开会，记得带上项目文档。"); };
                        t.Start();
                    }
                }
                Console.WriteLine("[hud] stage=" + stage + " begin, visible=" + overlay.IsVisible);
                var probe = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                probe.Tick += (s, e) => Console.WriteLine("[hud] visible=" + overlay.IsVisible);
                probe.Start();
                var frame = new System.Windows.Threading.DispatcherFrame();
                var end = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(1, seconds)) };
                end.Tick += (s, e) => { end.Stop(); frame.Continue = false; };
                end.Start();
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                Console.WriteLine("[hud] done visible=" + overlay.IsVisible);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[hud] FAILED: " + ex);
                return 2;
            }
        }

        private static string Sha256(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                var h = sha.ComputeHash(fs);
                var sb = new StringBuilder();
                foreach (var b in h) sb.Append(b.ToString("x2"));
                sb.Append("  ").Append(Path.GetFileName(path));
                return sb.ToString();
            }
        }

        private static int TestDownload()
        {
            string dir = Path.Combine(Path.GetTempPath(), "suisheng-dl-test");
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, "silero_vad.onnx.gz");
            int reports = 0;
            var progress = new Progress<DownloadProgressInfo>(p => Interlocked.Increment(ref reports));
            var sw = Stopwatch.StartNew();
            try
            {
                ModelDownloader.DownloadAsync("silero_vad.onnx.gz", dest, progress, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Console.WriteLine("[download] FAILED: " + ex.GetBaseException().Message);
                return 2;
            }
            sw.Stop();
            long len = new FileInfo(dest).Length;
            string hash = Sha256(dest);
            // 可选：设置 TINYASR_TEST_MODEL_DIR 指向一份已知的模型目录时，顺便校验下载文件与本机副本一致
            string localDir = Environment.GetEnvironmentVariable("TINYASR_TEST_MODEL_DIR");
            string localPath = string.IsNullOrWhiteSpace(localDir) ? null : Path.Combine(localDir, "silero_vad.onnx.gz");
            bool same = string.IsNullOrEmpty(localPath) || !File.Exists(localPath) || hash == Sha256(localPath);
            Console.WriteLine("[download] bytes=" + len + " in " + sw.ElapsedMilliseconds + " ms, progress reports=" + reports);
            Console.WriteLine("[download] sha256=" + hash + " matchesLocal=" + (string.IsNullOrEmpty(localPath) || !File.Exists(localPath) ? "skipped" : same.ToString()));

            // 国内镜像通道：优先走 gh-proxy 前缀，下载内容必须与官方一致
            string destMirror = Path.Combine(dir, "mirror", "silero_vad.onnx.gz");
            string mirrorHash = "";
            var swMirror = Stopwatch.StartNew();
            try
            {
                ModelDownloader.DownloadAsync("silero_vad.onnx.gz", destMirror, null, CancellationToken.None, ModelCatalog.SourceMirror).GetAwaiter().GetResult();
                mirrorHash = Sha256(destMirror);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[download] mirror FAILED: " + ex.GetBaseException().Message);
            }
            swMirror.Stop();
            bool mirrorSame = mirrorHash.Length > 0 && mirrorHash == hash;
            Console.WriteLine("[download] mirror bytes=" + (File.Exists(destMirror) ? new FileInfo(destMirror).Length : 0) + " in " + swMirror.ElapsedMilliseconds + " ms, sha256=" + (mirrorHash.Length > 0 ? mirrorHash : "(failed)") + " sameAsOfficial=" + mirrorSame);

            // 取消测试
            string dest2 = Path.Combine(dir, "cancel-ja.tzf.gz");
            var cts = new CancellationTokenSource();
            var task = ModelDownloader.DownloadAsync("ja.tzf.gz", dest2, null, cts.Token);
            Thread.Sleep(400);
            cts.Cancel();
            bool canceled = false;
            try { task.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { canceled = true; }
            catch (AggregateException ae) { canceled = ae.GetBaseException() is OperationCanceledException; }
            catch (Exception ex) { Console.WriteLine("[download] cancel unexpected: " + ex.GetType().Name + " " + ex.Message); }
            bool clean = !File.Exists(dest2) && !File.Exists(dest2 + ".part");
            Console.WriteLine("[download] cancel canceled=" + canceled + " filesCleaned=" + clean);
            int rc = len == 1936861 && same && mirrorSame && reports > 0 && canceled && clean ? 0 : 3;
            Console.WriteLine("[download] " + (rc == 0 ? "PASS" : "FAIL"));
            return rc;
        }

        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

        private static bool ForceForeground(IntPtr hwnd)
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == hwnd) return true;
            uint pid;
            uint fgThread = GetWindowThreadProcessId(fg, out pid);
            uint myThread = GetCurrentThreadId();
            bool attached = AttachThreadInput(myThread, fgThread, true);
            // 轻点 Alt 解除系统的前台锁定（否则后台线程的 SetForegroundWindow 会被忽略）
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
            BringWindowToTop(hwnd);
            bool ok = SetForegroundWindow(hwnd);
            if (attached) AttachThreadInput(myThread, fgThread, false);
            return ok;
        }

        private static void Pump(int ms)
        {
            var end = Environment.TickCount + ms;
            while (Environment.TickCount < end)
            {
                System.Windows.Forms.Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        private static void EnsureForeground(System.Windows.Forms.Form form, System.Windows.Forms.TextBox tb)
        {
            for (int i = 0; i < 40 && GetForegroundWindow() != form.Handle; i++)
            {
                ForceForeground(form.Handle);
                form.Activate();
                tb.Focus();
                Pump(80);
            }
            Pump(150);
        }

        // 触发键回归：自定义按键（F8）按住/松开、按键捕获、切换为 F9 后旧键不再触发
        private static int TestTrigger()
        {
            Environment.SetEnvironmentVariable("SUISHENG_TEST_INJECTED", "1");
            var signals = new List<TriggerSignal>();
            var captured = new List<int>();
            var gate = new object();
            var svc = new TriggerService { CustomVk = 0x77, TriggerKey = "custom" };
            svc.Signaled += s => { lock (gate) signals.Add(s); };
            svc.KeyCaptured += vk => { lock (gate) captured.Add(vk); };
            try
            {
                svc.Start();
                if (!string.IsNullOrEmpty(svc.LastError))
                {
                    Console.WriteLine("[trigger] hook failed: " + svc.LastError);
                    return 2;
                }
                Thread.Sleep(150);

                bool allowedOk = TriggerService.IsCustomKeyAllowed(0x77) && TriggerService.IsCustomKeyAllowed(0x87)
                    && TriggerService.IsCustomKeyAllowed(0xA2) && TriggerService.IsCustomKeyAllowed(0xA4)
                    && TriggerService.IsCustomKeyAllowed(0x04) && TriggerService.IsCustomKeyAllowed(0x05) && TriggerService.IsCustomKeyAllowed(0x06)
                    && !TriggerService.IsCustomKeyAllowed(0x1B) && !TriggerService.IsCustomKeyAllowed(0x20)
                    && !TriggerService.IsCustomKeyAllowed(0x0D) && !TriggerService.IsCustomKeyAllowed(0x41);
                bool namesOk = TriggerService.KeyDisplayName(0x77) == "F8" && TriggerService.KeyDisplayName(0x87) == "F24"
                    && TriggerService.KeyDisplayName(0x22) == "PageDown" && TriggerService.KeyDisplayName(0xA2) == "左 Ctrl"
                    && TriggerService.KeyDisplayName(0x04) == "鼠标中键" && TriggerService.KeyDisplayName(0x05) == "鼠标侧键 后退"
                    && TriggerService.KeyDisplayName(0x06) == "鼠标侧键 前进";

                // 1) 自定义键 F8：按住开始、松开结束
                TapKey(0x77, 160);
                TriggerSignal[] s1;
                lock (gate) s1 = signals.ToArray();
                bool holdOk = s1.Length == 2 && s1[0] == TriggerSignal.Start && s1[1] == TriggerSignal.Stop;
                Console.WriteLine("[trigger] custom F8 hold/release -> " + string.Join(",", Array.ConvertAll(s1, x => x.ToString())));

                // 2) 捕获模式：F9 与 Esc 被捕获且不会触发听写
                lock (gate) captured.Clear();
                svc.BeginCapture();
                Thread.Sleep(120);
                TapKey(0x78, 70);
                Thread.Sleep(120);
                TapKey(0x1B, 60);
                Thread.Sleep(150);
                int[] cap;
                int sigCount;
                lock (gate) { cap = captured.ToArray(); sigCount = signals.Count; }
                bool captureOk = cap.Length >= 2 && cap[0] == 0x78 && cap[1] == 0x1B && sigCount == 2;
                Console.WriteLine("[trigger] capture -> " + string.Join(",", Array.ConvertAll(cap, x => "0x" + x.ToString("X2"))) + " signals=" + sigCount);
                svc.CancelCapture();

                // 3) 切换自定义键为 F9：F9 触发，F24 不触发
                svc.CustomVk = 0x78;
                Thread.Sleep(100);
                lock (gate) signals.Clear();
                TapKey(0x78, 120);
                TapKey(0x87, 60);
                Thread.Sleep(120);
                TriggerSignal[] s2;
                lock (gate) s2 = signals.ToArray();
                bool switchOk = s2.Length == 2 && s2[0] == TriggerSignal.Start && s2[1] == TriggerSignal.Stop;
                Console.WriteLine("[trigger] switch custom to F9 -> " + string.Join(",", Array.ConvertAll(s2, x => x.ToString())));

                // 4) 自定义鼠标侧键 1（后退）：按住/松开
                svc.CustomVk = 0x05;
                Thread.Sleep(100);
                lock (gate) signals.Clear();
                TapMouse(0x0080, 0x0100, 0x0001, 140); // MOUSEEVENTF_XDOWN/XUP, XBUTTON1
                Thread.Sleep(100);
                TriggerSignal[] s3;
                lock (gate) s3 = signals.ToArray();
                bool mouseHoldOk = s3.Length == 2 && s3[0] == TriggerSignal.Start && s3[1] == TriggerSignal.Stop;
                Console.WriteLine("[trigger] custom XButton1 hold/release -> " + string.Join(",", Array.ConvertAll(s3, x => x.ToString())));

                // 5) 捕获鼠标侧键 2（前进）：只捕获为 0x06，不触发听写
                lock (gate) captured.Clear();
                svc.BeginCapture();
                Thread.Sleep(120);
                TapMouse(0x0080, 0x0100, 0x0002, 70); // XBUTTON2
                Thread.Sleep(150);
                int[] cap2;
                int sigCount2;
                lock (gate) { cap2 = captured.ToArray(); sigCount2 = signals.Count; }
                bool mouseCaptureOk = cap2.Length >= 1 && cap2[0] == 0x06 && sigCount2 == 2;
                Console.WriteLine("[trigger] capture mouse -> " + string.Join(",", Array.ConvertAll(cap2, x => "0x" + x.ToString("X2"))) + " signals=" + sigCount2);
                svc.CancelCapture();

                // 6) 自定义鼠标中键：按住/松开
                svc.CustomVk = 0x04;
                Thread.Sleep(100);
                lock (gate) signals.Clear();
                TapMouse(0x0020, 0x0040, 0, 120); // MOUSEEVENTF_MIDDLEDOWN/UP
                Thread.Sleep(100);
                TriggerSignal[] s4;
                lock (gate) s4 = signals.ToArray();
                bool middleOk = s4.Length == 2 && s4[0] == TriggerSignal.Start && s4[1] == TriggerSignal.Stop;
                Console.WriteLine("[trigger] custom middle hold/release -> " + string.Join(",", Array.ConvertAll(s4, x => x.ToString())));

                bool ok = allowedOk && namesOk && holdOk && captureOk && switchOk && mouseHoldOk && mouseCaptureOk && middleOk;
                Console.WriteLine("[trigger] allowed=" + allowedOk + " names=" + namesOk + " hold=" + holdOk + " capture=" + captureOk + " switch=" + switchOk
                    + " mouseHold=" + mouseHoldOk + " mouseCapture=" + mouseCaptureOk + " middle=" + middleOk);
                Console.WriteLine("[trigger] " + (ok ? "PASS" : "FAIL"));
                return ok ? 0 : 3;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[trigger] FAILED: " + ex);
                return 2;
            }
            finally
            {
                try { svc.Dispose(); } catch { }
            }
        }

        private static void TapKey(int vk, int holdMs)
        {
            keybd_event((byte)vk, 0, 0, UIntPtr.Zero);
            Thread.Sleep(holdMs);
            keybd_event((byte)vk, 0, 2, UIntPtr.Zero);
            Thread.Sleep(40);
        }

        private static void TapMouse(uint downFlag, uint upFlag, uint data, int holdMs)
        {
            mouse_event(downFlag, 0, 0, data, UIntPtr.Zero);
            Thread.Sleep(holdMs);
            mouse_event(upFlag, 0, 0, data, UIntPtr.Zero);
            Thread.Sleep(40);
        }

        private static int TestInject()
        {
            var form = new System.Windows.Forms.Form { Width = 520, Height = 140, TopMost = true, StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen, Text = "InjectTarget" };
            var tb = new System.Windows.Forms.TextBox { Multiline = true, Dock = System.Windows.Forms.DockStyle.Fill, Font = new System.Drawing.Font("Microsoft YaHei UI", 12f) };
            form.Controls.Add(tb);
            form.Show();
            form.TopMost = true;
            // 测试宿主（终端/桌面代理）可能短暂抢回前台，重试直到测试窗体成为前台窗口
            EnsureForeground(form, tb);
            Console.WriteLine("[inject] form.Handle=0x" + form.Handle.ToString("X") + " foreground=0x" + GetForegroundWindow().ToString("X") + " fgPid=" + TinyAsr.Wpf.Native.Win32.GetForegroundProcessId() + " myPid=" + Process.GetCurrentProcess().Id);

            string r1 = "", clipAfter = "";
            try { System.Windows.Clipboard.SetText("原始剪贴板C"); } catch { }
            var injector = new TextInjector();
            var outcomeGate = new object();
            var outcomes = new List<InjectFeedback>();
            injector.Feedback += fb => { lock (outcomeGate) outcomes.Add(fb); };
            for (int attempt = 0; attempt < 2; attempt++)
            {
                EnsureForeground(form, tb);
                injector.EnqueueText("剪贴板XYZ", "paste", "剪贴板XYZ");
                Pump(1200);
                r1 = tb.Text;
                if (r1 == "剪贴板XYZ") break;
                // 焦点在粘贴途中被抢走时重试一次（并恢复测试用的原始剪贴板文本）
                try { System.Windows.Clipboard.SetText("原始剪贴板C"); } catch { }
            }
            try { clipAfter = System.Windows.Clipboard.GetText(); } catch (Exception ex) { clipAfter = "ERR " + ex.Message; }

            injector.EnqueueText("只复制", "clipboard");
            Pump(500);
            string clipOnly = "";
            try { clipOnly = System.Windows.Clipboard.GetText(); } catch { }
            string r3 = tb.Text;

            bool feedbackOk = false;
            lock (outcomeGate)
            {
                bool typed = false, copied = false;
                foreach (var fb in outcomes)
                {
                    if (fb.Outcome == InjectOutcome.Typed && fb.RecordText == "剪贴板XYZ") typed = true;
                    if (fb.Outcome == InjectOutcome.Copied && fb.Method == "clipboard") copied = true;
                }
                feedbackOk = typed && copied;
            }

            Console.WriteLine("[inject] after paste: [" + r1 + "] | clipboard restored: " + clipAfter);
            Console.WriteLine("[inject] after clipboard-only: textbox=[" + r3 + "] clipboard=[" + clipOnly + "] feedback=" + feedbackOk);
            injector.Dispose();
            form.Close();
            // 注：直接打字（SendInput Unicode）在中文输入法激活时会被 IME 接管（测试机的微软拼音会把字母转成候选词），
            // 因此默认改为剪贴板粘贴；这里只验证粘贴与仅复制路径。
            bool ok = r1 == "剪贴板XYZ" && clipAfter == "原始剪贴板C" && r3 == r1 && clipOnly == "只复制" && feedbackOk;
            Console.WriteLine("[inject] " + (ok ? "PASS" : "FAIL"));
            return ok ? 0 : 2;
        }

        // ---------------- WAV ----------------
        private static float[] ReadWav16kMono(string path)
        {
            byte[] b = File.ReadAllBytes(path);
            int pos = 12;
            int rate = 0, channels = 0, bits = 0;
            int dataPos = -1, dataLen = 0;
            while (pos + 8 <= b.Length)
            {
                string id = Encoding.ASCII.GetString(b, pos, 4);
                int size = BitConverter.ToInt32(b, pos + 4);
                if (id == "fmt ")
                {
                    channels = BitConverter.ToInt16(b, pos + 10);
                    rate = BitConverter.ToInt32(b, pos + 12);
                    bits = BitConverter.ToInt16(b, pos + 22);
                }
                else if (id == "data")
                {
                    dataPos = pos + 8;
                    dataLen = Math.Min(size, b.Length - dataPos);
                    break;
                }
                pos += 8 + size + (size & 1);
            }
            if (dataPos < 0 || bits != 16) throw new Exception("unsupported wav");
            int total = dataLen / 2;
            var raw = new float[total];
            for (int i = 0; i < total; i++)
            {
                short s = BitConverter.ToInt16(b, dataPos + i * 2);
                raw[i] = s / 32768f;
            }
            if (channels > 1)
            {
                var mono = new float[total / channels];
                for (int i = 0; i < mono.Length; i++)
                {
                    float sum = 0;
                    for (int c = 0; c < channels; c++) sum += raw[i * channels + c];
                    mono[i] = sum / channels;
                }
                raw = mono;
            }
            if (rate == 16000) return raw;
            // 线性重采样到 16k
            double step = rate / 16000.0;
            int outN = (int)(raw.Length / step);
            var res = new float[outN];
            for (int i = 0; i < outN; i++)
            {
                double p = i * step;
                int k = (int)p;
                double f = p - k;
                float a = raw[Math.Min(k, raw.Length - 1)];
                float c = raw[Math.Min(k + 1, raw.Length - 1)];
                res[i] = (float)(a + (c - a) * f);
            }
            return res;
        }

        // ---------------- Engine ----------------
        private static int TestEngine(string wavRel)
        {
            string repo = FindRepoRoot();
            string wav = Path.IsPathRooted(wavRel) ? wavRel : Path.Combine(repo, wavRel);
            var samples = ReadWav16kMono(wav);
            Console.WriteLine("[engine] wav samples @16k = " + samples.Length + " (" + (samples.Length / 16000.0).ToString("0.00") + " s)");

            string err1, err2;
            string modelDir = Environment.GetEnvironmentVariable("TINYASR_TEST_MODEL_DIR");
            if (string.IsNullOrWhiteSpace(modelDir)) modelDir = AppSettings.DefaultModelDir();
            string rawAsr = ModelStore.EnsureRawFile(Path.Combine(modelDir, "zh.tzf.gz"), AppSettings.CacheDir, out err1);
            string rawVad = ModelStore.EnsureRawFile(Path.Combine(modelDir, "silero_vad.onnx.gz"), AppSettings.CacheDir, out err2);
            if (rawAsr == null || rawVad == null)
            {
                Console.WriteLine("prepare failed: " + (err1 ?? err2) + " (模型目录: " + modelDir + "；可先用程序下载模型，或设置 TINYASR_TEST_MODEL_DIR)");
                return 2;
            }

            var ready = new ManualResetEventSlim(false);
            var recording = new ManualResetEventSlim(false);
            var done = new ManualResetEventSlim(false);
            var commits = new List<string>();
            int commitCount = 0;
            var engine = new AsrEngine();
            engine.StateChanged += (st, msg) =>
            {
                Console.WriteLine("[state] " + st + " " + msg);
                if (st == EngineState.Ready) { if (done.IsSet || commitCount > 0) done.Set(); else ready.Set(); }
                if (st == EngineState.Recording) recording.Set();
                if (st == EngineState.Error) { Console.WriteLine("[error] " + msg); done.Set(); ready.Set(); }
            };
            engine.PartialReceived += t => { if (!string.IsNullOrEmpty(t)) Console.WriteLine("[partial] " + t); };
            engine.CommitReceived += t => { commitCount++; commits.Add(t); Console.WriteLine("[commit] " + t); };

            engine.ReloadModel(rawAsr, rawVad, 4);
            if (!ready.Wait(20000)) { Console.WriteLine("model load timeout"); return 3; }

            engine.BeginSession();
            if (!recording.Wait(5000)) { Console.WriteLine("session start failed"); return 4; }
            var sw = Stopwatch.StartNew();
            // 按 40ms 一帧喂入，模拟实时
            for (int off = 0; off < samples.Length; off += 640)
            {
                int n = Math.Min(640, samples.Length - off);
                var frame = new float[n];
                Array.Copy(samples, off, frame, 0, n);
                engine.PushAudio(frame);
                if (sw.ElapsedMilliseconds < samples.Length / 16) Thread.Sleep(1);
            }
            engine.EndSession(false);
            if (!done.Wait(20000)) { Console.WriteLine("finish timeout"); return 5; }
            Thread.Sleep(300);
            Console.WriteLine("[result] commits=" + commits.Count + " -> " + string.Join(" | ", commits));
            engine.Dispose();
            return commits.Count > 0 ? 0 : 6;
        }

        // 自动更新器核心回归（纯离线、临时目录）：正常替换并清理 zip/临时/备份、
        // 中途失败回滚、SHA 校验失败、版本不符、非法包路径。
        private static int TestUpdater()
        {
            string baseDir = Path.Combine(Path.GetTempPath(), "TinyAsr.Wpf-updater-test-" + Guid.NewGuid().ToString("N"));
            string tempRoot = Path.Combine(Path.GetTempPath(), "TinyAsr.Wpf-updater");
            try
            {
                Directory.CreateDirectory(baseDir);

                // 1) 正常更新：覆盖旧文件、新增新文件、保留用户文件，并清理 zip / 工作目录 / 备份
                string target1 = Path.Combine(baseDir, "case1", "TinyAsr.Wpf-win-x64");
                Directory.CreateDirectory(Path.Combine(target1, "docs"));
                File.WriteAllText(Path.Combine(target1, "TinyAsr.Wpf.exe"), "old-exe");
                File.WriteAllText(Path.Combine(target1, "TinyAsr.Wpf.exe.config"), "old-config");
                File.WriteAllText(Path.Combine(target1, "tinyasr.dll"), "old-dll");
                File.WriteAllText(Path.Combine(target1, "TinyAsr.Updater.exe"), "old-updater");
                File.WriteAllText(Path.Combine(target1, "docs", "USAGE.md"), "old-doc");
                File.WriteAllText(Path.Combine(target1, "keep.txt"), "user-file");
                string zip1 = Path.Combine(baseDir, "TinyAsr.Wpf-win-x64.zip");
                CreateUpdateZip(zip1, new Dictionary<string, string>
                {
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Wpf.exe", "new-exe" },
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Wpf.exe.config", "new-config" },
                    { "TinyAsr.Wpf-win-x64/tinyasr.dll", "new-dll" },
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Updater.exe", "new-updater" },
                    { "TinyAsr.Wpf-win-x64/docs/USAGE.md", "new-doc" },   // 正斜杠
                    { "TinyAsr.Wpf-win-x64\\README.md", "new-readme" },    // 反斜杠（Compress-Archive 风格）
                });
                string sha1 = ComputeSha256ForTest(zip1);
                int beforeWork = CountUpdaterWorkDirs(tempRoot);
                var logs1 = new List<string>();
                var r1 = TinyAsr.Updater.UpdateApplier.Apply(zip1, target1, "", sha1, logs1.Add);
                bool ok1 = r1.Success && r1.FilesReplaced == 5 && r1.FilesAdded == 1
                    && File.ReadAllText(Path.Combine(target1, "TinyAsr.Wpf.exe")) == "new-exe"
                    && File.ReadAllText(Path.Combine(target1, "tinyasr.dll")) == "new-dll"
                    && File.ReadAllText(Path.Combine(target1, "TinyAsr.Updater.exe")) == "new-updater"
                    && File.ReadAllText(Path.Combine(target1, "docs", "USAGE.md")) == "new-doc"
                    && File.ReadAllText(Path.Combine(target1, "README.md")) == "new-readme"
                    && File.ReadAllText(Path.Combine(target1, "keep.txt")) == "user-file"
                    && !File.Exists(zip1) && !File.Exists(zip1 + ".part")
                    && CountUpdaterWorkDirs(tempRoot) == beforeWork
                    && Directory.GetFiles(Path.GetDirectoryName(target1), "*.zip*").Length == 0
                    && logs1.Count > 0;
                Console.WriteLine("[updater] replaceAndCleanup=" + ok1 + " replaced=" + r1.FilesReplaced + " added=" + r1.FilesAdded + " workDirs=" + beforeWork + "->" + CountUpdaterWorkDirs(tempRoot));

                // 2) 中途失败回滚：目标路径被同名目录占用导致 File.Copy 失败，之前改动的文件要恢复
                string target2 = Path.Combine(baseDir, "case2", "TinyAsr.Wpf-win-x64");
                Directory.CreateDirectory(target2);
                File.WriteAllText(Path.Combine(target2, "TinyAsr.Wpf.exe"), "old-exe");
                File.WriteAllText(Path.Combine(target2, "TinyAsr.Wpf.exe.config"), "old-config");
                File.WriteAllText(Path.Combine(target2, "tinyasr.dll"), "old-dll");
                File.WriteAllText(Path.Combine(target2, "TinyAsr.Updater.exe"), "old-updater");
                File.WriteAllText(Path.Combine(target2, "a.txt"), "old-a");
                Directory.CreateDirectory(Path.Combine(target2, "z-fail.txt")); // 让最后写入的 z-fail.txt 无法作为文件覆盖
                string zip2 = Path.Combine(baseDir, "rollback.zip");
                CreateUpdateZip(zip2, new Dictionary<string, string>
                {
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Wpf.exe", "new-exe" },
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Wpf.exe.config", "new-config" },
                    { "TinyAsr.Wpf-win-x64/tinyasr.dll", "new-dll" },
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Updater.exe", "new-updater" },
                    { "TinyAsr.Wpf-win-x64/a.txt", "new-a" },
                    { "TinyAsr.Wpf-win-x64/b.txt", "new-b" },
                    { "TinyAsr.Wpf-win-x64/z-fail.txt", "new-fail" },
                });
                beforeWork = CountUpdaterWorkDirs(tempRoot);
                var r2 = TinyAsr.Updater.UpdateApplier.Apply(zip2, target2, "", "", null);
                bool ok2 = !r2.Success && r2.RolledBack && !string.IsNullOrEmpty(r2.Error)
                    && File.ReadAllText(Path.Combine(target2, "TinyAsr.Wpf.exe")) == "old-exe"
                    && File.ReadAllText(Path.Combine(target2, "TinyAsr.Wpf.exe.config")) == "old-config"
                    && File.ReadAllText(Path.Combine(target2, "tinyasr.dll")) == "old-dll"
                    && File.ReadAllText(Path.Combine(target2, "TinyAsr.Updater.exe")) == "old-updater"
                    && File.ReadAllText(Path.Combine(target2, "a.txt")) == "old-a"
                    && !File.Exists(Path.Combine(target2, "b.txt"))
                    && Directory.Exists(Path.Combine(target2, "z-fail.txt"))
                    && !File.Exists(zip2)
                    && CountUpdaterWorkDirs(tempRoot) == beforeWork;
                Console.WriteLine("[updater] rollback=" + ok2 + " err=" + r2.Error + " rolledBack=" + r2.RolledBack + " workDirs=" + CountUpdaterWorkDirs(tempRoot));

                // 3) SHA 不匹配 / 版本不符 / 非法顶层或路径穿越：拒绝且不触碰目标目录，zip 与临时目录仍被清理
                string target3 = Path.Combine(baseDir, "case3", "TinyAsr.Wpf-win-x64");
                Directory.CreateDirectory(target3);
                File.WriteAllText(Path.Combine(target3, "TinyAsr.Wpf.exe"), "old-exe");
                File.WriteAllText(Path.Combine(target3, "keep.txt"), "keep");
                beforeWork = CountUpdaterWorkDirs(tempRoot);

                string zipSha = Path.Combine(baseDir, "badsha.zip");
                CreateUpdateZip(zipSha, new Dictionary<string, string>
                {
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Wpf.exe", "new-exe" },
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Wpf.exe.config", "new-config" },
                    { "TinyAsr.Wpf-win-x64/tinyasr.dll", "new-dll" },
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Updater.exe", "new-updater" },
                });
                var rSha = TinyAsr.Updater.UpdateApplier.Apply(zipSha, target3, "", new string('0', 64), null);
                bool okSha = !rSha.Success && File.ReadAllText(Path.Combine(target3, "TinyAsr.Wpf.exe")) == "old-exe" && !File.Exists(zipSha);

                string zipVer = Path.Combine(baseDir, "badver.zip");
                CreateUpdateZip(zipVer, new Dictionary<string, string>
                {
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Wpf.exe", "new-exe" },
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Wpf.exe.config", "new-config" },
                    { "TinyAsr.Wpf-win-x64/tinyasr.dll", "new-dll" },
                    { "TinyAsr.Wpf-win-x64/TinyAsr.Updater.exe", "new-updater" },
                });
                var rVer = TinyAsr.Updater.UpdateApplier.Apply(zipVer, target3, "9.9.9", "", null);
                bool okVer = !rVer.Success && File.ReadAllText(Path.Combine(target3, "TinyAsr.Wpf.exe")) == "old-exe" && !File.Exists(zipVer);

                string zipLayout = Path.Combine(baseDir, "badlayout.zip");
                CreateUpdateZip(zipLayout, new Dictionary<string, string>
                {
                    { "OtherFolder/TinyAsr.Wpf.exe", "new-exe" },
                });
                var rLayout = TinyAsr.Updater.UpdateApplier.Apply(zipLayout, target3, "", "", null);
                bool okLayout = !rLayout.Success && File.ReadAllText(Path.Combine(target3, "TinyAsr.Wpf.exe")) == "old-exe"
                    && !File.Exists(Path.Combine(baseDir, "case3", "TinyAsr.Wpf.exe")) && !File.Exists(zipLayout);

                string zipSlip = Path.Combine(baseDir, "zipslip.zip");
                CreateUpdateZip(zipSlip, new Dictionary<string, string>
                {
                    { "TinyAsr.Wpf-win-x64/../../evil.txt", "evil" },
                });
                var rSlip = TinyAsr.Updater.UpdateApplier.Apply(zipSlip, target3, "", "", null);
                bool okSlip = !rSlip.Success && !File.Exists(Path.Combine(baseDir, "evil.txt")) && !File.Exists(Path.Combine(baseDir, "case3", "evil.txt"))
                    && !File.Exists(Path.Combine(target3, "evil.txt")) && !File.Exists(zipSlip);

                bool okClean = CountUpdaterWorkDirs(tempRoot) == beforeWork;
                bool ok3 = okSha && okVer && okLayout && okSlip && okClean;
                Console.WriteLine("[updater] rejectBadPackages=" + ok3 + " sha=" + okSha + " version=" + okVer + " layout=" + okLayout + " zipSlip=" + okSlip + " cleanup=" + okClean);

                bool ok = ok1 && ok2 && ok3;
                Console.WriteLine("[updater] " + (ok ? "PASS" : "FAIL"));
                return ok ? 0 : 3;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[updater] FAILED: " + ex);
                return 2;
            }
            finally
            {
                try { if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true); } catch { }
            }
        }

        private static void CreateUpdateZip(string zipPath, Dictionary<string, string> entries)
        {
            if (File.Exists(zipPath)) File.Delete(zipPath);
            using (var fs = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var kv in entries)
                {
                    var entry = archive.CreateEntry(kv.Key, CompressionLevel.Optimal);
                    using (var s = entry.Open())
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(kv.Value ?? "");
                        s.Write(bytes, 0, bytes.Length);
                    }
                }
            }
        }

        private static string ComputeSha256ForTest(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static int CountUpdaterWorkDirs(string root)
        {
            try { return Directory.Exists(root) ? Directory.GetDirectories(root, "work-*").Length : 0; }
            catch { return -1; }
        }

        private static string FindRepoRoot()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 8 && dir != null; i++)
            {
                if (File.Exists(Path.Combine(dir, "TinyAsr.Wpf.sln")) || Directory.Exists(Path.Combine(dir, "src")) && Directory.Exists(Path.Combine(dir, "native"))) return dir;
                var parent = Directory.GetParent(dir);
                dir = parent != null ? parent.FullName : null;
            }
            return Directory.GetCurrentDirectory();
        }

        // ---------------- 麦克风采集检查 ----------------
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern bool sndPlaySound(string lpszSound, uint fuSound);

        private static int TestMic(string[] args)
        {
            int seconds = 5;
            if (args.Length > 1) int.TryParse(args[1], out seconds);
            int frames = 0, loudFrames = 0;
            double maxRms = 0, sumRms = 0;
            var capture = new AudioCapture();
            capture.FrameReady += f =>
            {
                double sum = 0;
                for (int i = 0; i < f.Length; i++) sum += f[i] * f[i];
                double rms = Math.Sqrt(sum / f.Length);
                Interlocked.Increment(ref frames);
                if (rms > 0.01) Interlocked.Increment(ref loudFrames);
                lock (capture)
                {
                    if (rms > maxRms) maxRms = rms;
                    sumRms += rms;
                }
            };
            string err;
            bool ok = capture.Start(out err);
            Console.WriteLine("[mic] start=" + ok + " err=" + (err ?? "-") + " rate=" + capture.CaptureRate + " label=" + capture.DeviceLabel);
            if (!ok) return 2;
            string wav = args.Length > 2 ? args[2] : Path.Combine(FindRepoRoot(), "scripts\\tts-test.wav");
            // 异步播放 wav 并同时采集
            bool played = sndPlaySound(wav, 0x00020000 | 0x00000001); // SND_ASYNC | SND_FILENAME
            Console.WriteLine("[mic] playing " + wav + " -> " + played);
            Thread.Sleep(seconds * 1000);
            sndPlaySound(null, 0);
            capture.Dispose();
            int n = frames;
            Console.WriteLine("[mic] frames=" + n + " loudFrames=" + loudFrames + " avgRms=" + (n > 0 ? sumRms / n : 0).ToString("0.0000") + " maxRms=" + maxRms.ToString("0.0000"));
            return n > 0 ? 0 : 3;
        }
    }
}
