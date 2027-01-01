using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace TinyAsr.Wpf.Models
{
    public sealed class DownloadProgressInfo
    {
        public long Bytes { get; set; }
        public long Total { get; set; }
        public double SpeedMBs { get; set; }
        public int Percent { get; set; }
    }

    /// <summary>
    /// 用 .NET Framework 自带的 HttpClient 下载模型：按下载源模式依次尝试官方地址与国内镜像，
    /// 每个地址都有响应超时、传输停滞超时与低速切换，避免某个地址卡住导致整体下不动。
    /// </summary>
    public static class ModelDownloader
    {
        private static readonly HttpClient Client = CreateClient();
        private const int ResponseTimeoutMs = 8000;    // 等待响应头的最长时间
        private const int StallTimeoutMs = 15000;      // 连续多久收不到数据视为连接卡死
        private const int SlowGraceMs = 20000;         // 开始接收数据后多久做低速判断
        private const long SlowMinBytes = 400 * 1024;  // 20 秒仍不足 400 KB（约 20 KB/s）则换下一个源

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
            c.DefaultRequestHeaders.UserAgent.ParseAdd("TinyAsr-Wpf/0.1");
            return c;
        }

        /// <summary>下载一个文件到 destPath（按下载源模式自动尝试多个地址），并校验 gzip 文件头。</summary>
        public static async Task DownloadAsync(string fileName, string destPath, IProgress<DownloadProgressInfo> progress, CancellationToken ct, string source = ModelCatalog.SourceAuto)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destPath));
            string part = destPath + ".part";
            Exception last = null;
            string mode = ModelCatalog.NormalizeSource(source);
            var urls = new List<string>(ModelCatalog.CandidateUrls(fileName, mode));
            try
            {
                for (int i = 0; i < urls.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        await DownloadOneAsync(urls[i], destPath, progress, ct, mode != ModelCatalog.SourceOfficial).ConfigureAwait(false);
                        return;
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // 当前地址响应超时或传输停滞：换下一个候选（官方/镜像）重试
                        last = new Exception("等待响应或传输超时（" + urls[i] + "）");
                        TryDelete(part);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        last = ex;
                        TryDelete(part);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                TryDelete(part);
                throw;
            }
            TryDelete(part);
            throw new Exception("下载失败：" + (last != null ? last.Message : "未知错误"));
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static async Task DownloadOneAsync(string url, string destPath, IProgress<DownloadProgressInfo> progress, CancellationToken ct, bool allowSlowAbort)
        {
            string part = destPath + ".part";
            using (var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                attemptCts.CancelAfter(ResponseTimeoutMs);
                using (var resp = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        throw new Exception("HTTP " + (int)resp.StatusCode + " · " + url);
                    }
                    long total = resp.Content.Headers.ContentLength ?? -1;
                    long bytes = 0;
                    byte[] head = new byte[2];
                    int headGot = 0;
                    var sw = Stopwatch.StartNew();
                    var emitSw = Stopwatch.StartNew();
                    var buffer = new byte[64 * 1024];

                    using (var http = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, true))
                    {
                        attemptCts.CancelAfter(StallTimeoutMs);
                        while (true)
                        {
                            ct.ThrowIfCancellationRequested();
                            int n = await http.ReadAsync(buffer, 0, buffer.Length, attemptCts.Token).ConfigureAwait(false);
                            attemptCts.CancelAfter(StallTimeoutMs);
                            if (n <= 0) break;
                            if (headGot < 2)
                            {
                                for (int i = 0; i < n && headGot < 2; i++) head[headGot++] = buffer[i];
                            }
                            await file.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                            bytes += n;

                            if (allowSlowAbort && bytes < SlowMinBytes && sw.ElapsedMilliseconds >= SlowGraceMs)
                            {
                                throw new IOException("下载速度过慢（" + (bytes / 1024) + " KB / " + (sw.ElapsedMilliseconds / 1000) + " 秒）");
                            }

                            if (emitSw.ElapsedMilliseconds >= 80 && progress != null)
                            {
                                emitSw.Restart();
                                double secs = Math.Max(0.05, sw.Elapsed.TotalSeconds);
                                progress.Report(new DownloadProgressInfo
                                {
                                    Bytes = bytes,
                                    Total = total,
                                    SpeedMBs = bytes / 1048576.0 / secs,
                                    Percent = total > 0 ? (int)Math.Min(100, bytes * 100 / total) : 0,
                                });
                            }
                        }
                        await file.FlushAsync(ct).ConfigureAwait(false);
                        file.Flush(true);
                    }

                    if (bytes < 1024 || headGot < 2 || head[0] != 0x1F || head[1] != 0x8B)
                    {
                        try { File.Delete(part); } catch { }
                        throw new Exception("下载内容不是有效的 gzip 文件");
                    }

                    if (File.Exists(destPath)) File.Delete(destPath);
                    File.Move(part, destPath);

                    if (progress != null)
                    {
                        double secs = Math.Max(0.05, sw.Elapsed.TotalSeconds);
                        progress.Report(new DownloadProgressInfo
                        {
                            Bytes = bytes,
                            Total = bytes,
                            SpeedMBs = bytes / 1048576.0 / secs,
                            Percent = 100,
                        });
                    }
                }
            }
        }
    }
}
