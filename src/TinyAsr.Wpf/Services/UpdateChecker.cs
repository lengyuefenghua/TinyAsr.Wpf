using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using TinyAsr.Wpf.Models;

namespace TinyAsr.Wpf.Services
{
    /// <summary>一次版本检查的结果（来自 GitHub Releases API 的 latest release）。</summary>
    public sealed class UpdateInfo
    {
        public bool HasUpdate { get; set; }
        public string CurrentVersion { get; set; } = "";
        public string LatestVersion { get; set; } = "";
        public string LatestTag { get; set; } = "";
        public string ReleaseName { get; set; } = "";
        public string ReleaseUrl { get; set; } = "";
        public string Notes { get; set; } = "";
        public string ZipName { get; set; } = "";
        public string ZipUrl { get; set; } = "";
        public long ZipSize { get; set; }
        public string Sha256Url { get; set; } = "";
    }

    /// <summary>
    /// 轻量更新检查：只读取 GitHub Releases 的 latest 发布信息并比较版本号；
    /// 发现新版本时由界面弹出更新说明，用户可打开发布页或下载 zip，关闭程序后手动解压替换。
    /// 不做静默下载、不自动覆盖程序文件；不依赖第三方库。
    /// </summary>
    public static class UpdateChecker
    {
        public const string RepoOwner = "lengyuefenghua";
        public const string RepoName = "TinyAsr.Wpf";
        public const string LatestReleaseApi = "https://api.github.com/repos/" + RepoOwner + "/" + RepoName + "/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/" + RepoOwner + "/" + RepoName + "/releases";

        private const int CheckTimeoutMs = 10000;
        private const int DownloadResponseTimeoutMs = 15000;
        private const int DownloadStallTimeoutMs = 25000;

        private static readonly HttpClient Client = CreateClient();

        private static HttpClient CreateClient()
        {
            try
            {
                ServicePointManager.SecurityProtocol =
                    SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            }
            catch { }
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.None,
            };
            var c = new HttpClient(handler);
            c.Timeout = Timeout.InfiniteTimeSpan;
            try { c.DefaultRequestHeaders.UserAgent.ParseAdd("TinyAsr-Wpf/" + CurrentVersion()); } catch { }
            return c;
        }

        /// <summary>当前程序版本（取 TinyAsr.Wpf 程序集版本，格式 major.minor.build）。</summary>
        public static string CurrentVersion()
        {
            try
            {
                var ver = typeof(UpdateChecker).Assembly.GetName().Version;
                if (ver != null) return FormatVersion(ver);
            }
            catch { }
            return "0.0.0";
        }

        public static string FormatVersion(Version v)
        {
            if (v == null) return "0.0.0";
            return v.Major + "." + v.Minor + "." + Math.Max(0, v.Build);
        }

        /// <summary>把标签 "v0.6.2" / "0.6.2" 规整为 "0.6.2"；无法解析时返回空字符串。</summary>
        public static string NormalizeTagVersion(string tag)
        {
            int[] parts;
            if (!TryParseVersion(tag, out parts)) return "";
            return parts[0] + "." + parts[1] + "." + parts[2];
        }

        /// <summary>candidate 是否比 current 新（按 major.minor.build 数值比较，而不是字符串比较）。</summary>
        public static bool IsNewerVersion(string candidate, string current)
        {
            int[] a, b;
            if (!TryParseVersion(candidate, out a)) return false;
            if (!TryParseVersion(current, out b)) return false;
            for (int i = 0; i < 3; i++)
            {
                if (a[i] != b[i]) return a[i] > b[i];
            }
            return false;
        }

        private static bool TryParseVersion(string text, out int[] parts)
        {
            parts = new[] { 0, 0, 0 };
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            if (s.Length > 0 && (s[0] == 'v' || s[0] == 'V')) s = s.Substring(1);
            // 去掉预发布 / 构建元数据后缀（latest 接口通常不会返回预发布版本，这里只做防御）
            int cut = s.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut >= 0) s = s.Substring(0, cut);
            if (s.Length == 0) return false;
            string[] segs = s.Split('.');
            if (segs.Length == 0) return false;
            for (int i = 0; i < 3; i++)
            {
                if (i >= segs.Length)
                {
                    parts[i] = 0;
                    continue;
                }
                int n;
                if (!int.TryParse(segs[i], out n) || n < 0) return false;
                parts[i] = n;
            }
            return true;
        }

        /// <summary>请求 GitHub Releases API 的 latest 发布并比较版本；网络或接口错误时抛出带中文说明的异常。</summary>
        public static async Task<UpdateInfo> CheckAsync()
        {
            using (var cts = new CancellationTokenSource(CheckTimeoutMs))
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi))
                    {
                        req.Headers.Accept.ParseAdd("application/vnd.github+json");
                        using (var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false))
                        {
                            int code = (int)resp.StatusCode;
                            if (code == 403)
                                throw new InvalidOperationException("GitHub API 访问受限（可能触发频率限制），请稍后再试，或直接打开发布页查看");
                            if (code == 404)
                                throw new InvalidOperationException("还没有已发布的正式版本");
                            if (!resp.IsSuccessStatusCode)
                                throw new InvalidOperationException("GitHub API 返回 HTTP " + code);
                            string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            return ParseReleaseJson(json, CurrentVersion());
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException("连接 GitHub 超时，请检查网络后重试");
                }
            }
        }

        /// <summary>解析 GitHub Releases API 的单个 release JSON（纯逻辑，供自测）。</summary>
        public static UpdateInfo ParseReleaseJson(string json, string currentVersion)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
            object raw;
            try { raw = ser.DeserializeObject(json); }
            catch (Exception ex) { throw new InvalidOperationException("GitHub 返回内容不是有效的 JSON：" + ex.Message); }
            var root = raw as Dictionary<string, object>;
            if (root == null) throw new InvalidOperationException("GitHub 返回内容格式不正确");

            string tag = GetString(root, "tag_name").Trim();
            string latest = NormalizeTagVersion(tag);
            if (latest.Length == 0) throw new InvalidOperationException("发布信息缺少有效版本号");
            string current = NormalizeTagVersion(currentVersion);
            if (current.Length == 0) current = currentVersion ?? "";

            var info = new UpdateInfo
            {
                CurrentVersion = current,
                LatestVersion = latest,
                LatestTag = tag,
                ReleaseName = GetString(root, "name").Trim(),
                ReleaseUrl = SafeGithubUrl(GetString(root, "html_url")),
                Notes = (GetString(root, "body") ?? "").Replace("\r\n", "\n").Trim(),
                HasUpdate = IsNewerVersion(latest, current),
            };
            if (info.ReleaseUrl.Length == 0 && tag.Length > 0)
                info.ReleaseUrl = ReleasesPageUrl + "/tag/" + Uri.EscapeDataString(tag);

            // 资产：更新包 zip 与其 .sha256 校验文件
            object[] assets = null;
            object tmp;
            if (root.TryGetValue("assets", out tmp)) assets = tmp as object[];
            if (assets != null)
            {
                foreach (var o in assets)
                {
                    var a = o as Dictionary<string, object>;
                    if (a == null) continue;
                    string name = GetString(a, "name").Trim();
                    string url = SafeGithubUrl(GetString(a, "browser_download_url"));
                    if (name.Length == 0 || url.Length == 0) continue;
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        bool preferred = name.StartsWith(RepoName, StringComparison.OrdinalIgnoreCase);
                        if (info.ZipUrl.Length == 0 || preferred && !info.ZipName.StartsWith(RepoName, StringComparison.OrdinalIgnoreCase))
                        {
                            info.ZipName = name;
                            info.ZipUrl = url;
                            info.ZipSize = GetLong(a, "size");
                        }
                    }
                }
                if (info.ZipName.Length > 0)
                {
                    foreach (var o in assets)
                    {
                        var a = o as Dictionary<string, object>;
                        if (a == null) continue;
                        string name = GetString(a, "name").Trim();
                        string url = SafeGithubUrl(GetString(a, "browser_download_url"));
                        if (url.Length == 0) continue;
                        if (string.Equals(name, info.ZipName + ".sha256", StringComparison.OrdinalIgnoreCase))
                        {
                            info.Sha256Url = url;
                            break;
                        }
                    }
                }
            }
            return info;
        }

        /// <summary>下载更新 zip 到 destPath，校验 zip 文件头与（若提供）.sha256，先写 .part 再原子替换。</summary>
        public static async Task DownloadAsync(UpdateInfo info, string destPath, IProgress<DownloadProgressInfo> progress, CancellationToken ct)
        {
            if (info == null || string.IsNullOrEmpty(info.ZipUrl))
                throw new InvalidOperationException("该版本没有可下载的更新包，请打开发布页手动下载");
            string dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string part = destPath + ".part";
            try
            {
                using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    attemptCts.CancelAfter(DownloadResponseTimeoutMs);
                    using (var req = new HttpRequestMessage(HttpMethod.Get, info.ZipUrl))
                    using (var resp = await Client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode)
                            throw new InvalidOperationException("下载失败：HTTP " + (int)resp.StatusCode);
                        long total = resp.Content.Headers.ContentLength ?? info.ZipSize;
                        long bytes = 0;
                        var sw = Stopwatch.StartNew();
                        var emitSw = Stopwatch.StartNew();
                        var buffer = new byte[64 * 1024];
                        using (var http = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, true))
                        {
                            attemptCts.CancelAfter(DownloadStallTimeoutMs);
                            while (true)
                            {
                                ct.ThrowIfCancellationRequested();
                                int n = await http.ReadAsync(buffer, 0, buffer.Length, attemptCts.Token).ConfigureAwait(false);
                                attemptCts.CancelAfter(DownloadStallTimeoutMs);
                                if (n <= 0) break;
                                await file.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                                bytes += n;
                                if (emitSw.ElapsedMilliseconds >= 120 && progress != null)
                                {
                                    emitSw.Restart();
                                    progress.Report(NewProgress(bytes, total, sw));
                                }
                            }
                            await file.FlushAsync(ct).ConfigureAwait(false);
                            file.Flush(true);
                        }
                        if (bytes < 1024) throw new InvalidOperationException("下载的更新包为空或不完整");
                        byte[] head = new byte[2];
                        using (var fs = File.OpenRead(part))
                        {
                            if (fs.Read(head, 0, 2) != 2 || head[0] != 0x50 || head[1] != 0x4B)
                                throw new InvalidOperationException("下载的更新包不是有效的 zip 文件");
                        }

                        if (!string.IsNullOrEmpty(info.Sha256Url))
                        {
                            string expected = await FetchExpectedSha256Async(info.Sha256Url, ct).ConfigureAwait(false);
                            if (expected.Length > 0)
                            {
                                string actual = ComputeSha256(part);
                                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidOperationException("更新包 SHA-256 校验失败，已丢弃下载文件");
                            }
                        }

                        if (File.Exists(destPath)) File.Delete(destPath);
                        File.Move(part, destPath);
                        if (progress != null) progress.Report(NewProgress(bytes, bytes, sw));
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("下载超时或连接中断，请检查网络后重试");
            }
            finally
            {
                TryDelete(part);
            }
        }

        private static DownloadProgressInfo NewProgress(long bytes, long total, Stopwatch sw)
        {
            double secs = Math.Max(0.05, sw.Elapsed.TotalSeconds);
            return new DownloadProgressInfo
            {
                Bytes = bytes,
                Total = total,
                SpeedMBs = bytes / 1048576.0 / secs,
                Percent = total > 0 ? (int)Math.Min(100, bytes * 100 / total) : 0,
            };
        }

        private static async Task<string> FetchExpectedSha256Async(string url, CancellationToken ct)
        {
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(CheckTimeoutMs);
                    using (var resp = await Client.GetAsync(url, cts.Token).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return "";
                        string text = (await resp.Content.ReadAsStringAsync().ConfigureAwait(false) ?? "").Trim();
                        int cut = text.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
                        string token = cut >= 0 ? text.Substring(0, cut) : text;
                        if (token.Length != 64) return "";
                        for (int i = 0; i < token.Length; i++)
                        {
                            char c = token[i];
                            bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                            if (!hex) return "";
                        }
                        return token;
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return "";
            }
            catch
            {
                return "";
            }
        }

        private static string ComputeSha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                var hash = sha.ComputeHash(fs);
                var sb = new System.Text.StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        /// <summary>只接受 GitHub 的 https 链接，避免把界面按钮指向任意地址。</summary>
        private static string SafeGithubUrl(string url)
        {
            string u = (url ?? "").Trim();
            if (u.Length == 0) return "";
            Uri uri;
            if (!Uri.TryCreate(u, UriKind.Absolute, out uri)) return "";
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return "";
            string host = uri.Host.ToLowerInvariant();
            if (host == "github.com" || host == "www.github.com" || host == "api.github.com" || host == "objects.githubusercontent.com")
                return u;
            return "";
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            object v;
            return dict.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : "";
        }

        private static long GetLong(Dictionary<string, object> dict, string key)
        {
            object v;
            if (!dict.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt64(v); } catch { return 0; }
        }
    }
}
