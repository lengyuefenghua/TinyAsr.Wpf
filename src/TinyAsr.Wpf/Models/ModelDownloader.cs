using System;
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

    /// <summary>用 .NET Framework 自带的 HttpClient 从 dkaraush/tinyasr 官方仓库下载模型。</summary>
    public static class ModelDownloader
    {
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
            c.DefaultRequestHeaders.UserAgent.ParseAdd("TinyAsr-Wpf/0.1");
            return c;
        }

        /// <summary>下载一个文件到 destPath（自动尝试多个官方地址），并校验 gzip 文件头。</summary>
        public static async Task DownloadAsync(string fileName, string destPath, IProgress<DownloadProgressInfo> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destPath));
            string part = destPath + ".part";
            Exception last = null;
            try
            {
                foreach (var url in ModelCatalog.CandidateUrls(fileName))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        await DownloadOneAsync(url, destPath, progress, ct).ConfigureAwait(false);
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        last = ex;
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

        private static async Task DownloadOneAsync(string url, string destPath, IProgress<DownloadProgressInfo> progress, CancellationToken ct)
        {
            string part = destPath + ".part";
            using (var resp = await Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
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
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = await http.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                        if (n <= 0) break;
                        if (headGot < 2)
                        {
                            for (int i = 0; i < n && headGot < 2; i++) head[headGot++] = buffer[i];
                        }
                        await file.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                        bytes += n;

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
