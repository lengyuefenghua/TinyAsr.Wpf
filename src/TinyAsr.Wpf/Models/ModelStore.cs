using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace TinyAsr.Wpf.Models
{
    /// <summary>模型目录的扫描、安装状态判断与 .gz 解压缓存。</summary>
    public static class ModelStore
    {
        public static string FindInstalledFile(string dir, string id)
        {
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(id)) return null;
            string gz = Path.Combine(dir, id + ".gz");
            if (File.Exists(gz)) return gz;
            string plain = Path.Combine(dir, id);
            if (File.Exists(plain)) return plain;
            return null;
        }

        public static bool IsVadInstalled(string dir)
        {
            return FindVadFile(dir) != null;
        }

        public static string FindVadFile(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;
            string gz = Path.Combine(dir, ModelCatalog.VadFileName);
            if (File.Exists(gz)) return gz;
            string plain = Path.Combine(dir, "silero_vad.onnx");
            if (File.Exists(plain)) return plain;
            return null;
        }

        /// <summary>返回完整目录：已知模型（含未安装）+ 目录里额外的本地 .tzf / .tzf.gz 文件。</summary>
        public static List<ModelInfo> Discover(string dir, string currentId)
        {
            var result = new List<ModelInfo>();
            foreach (var k in ModelCatalog.Known)
            {
                var m = new ModelInfo
                {
                    Id = k.Id,
                    DisplayName = k.DisplayName,
                    Glyph = k.Glyph,
                    Meta = k.Meta,
                    SizeMB = k.SizeMB,
                    IsKnown = true,
                };
                m.InstalledPath = FindInstalledFile(dir, k.Id);
                m.IsInstalled = m.InstalledPath != null;
                m.IsCurrent = string.Equals(k.Id, currentId, StringComparison.OrdinalIgnoreCase);
                result.Add(m);
            }

            try
            {
                if (Directory.Exists(dir))
                {
                    foreach (var path in Directory.GetFiles(dir))
                    {
                        string name = Path.GetFileName(path);
                        string lower = name.ToLowerInvariant();
                        string id;
                        if (lower.EndsWith(".tzf.gz")) id = name.Substring(0, name.Length - 3);
                        else if (lower.EndsWith(".tzf")) id = name;
                        else continue;

                        if (ModelCatalog.FindKnown(id) != null) continue;
                        if (result.Any(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase))) continue;

                        double sizeMb = 0;
                        try { sizeMb = Math.Round(new FileInfo(path).Length / 1048576.0, 1); } catch { }
                        result.Add(new ModelInfo
                        {
                            Id = id,
                            DisplayName = "本地模型 · " + name,
                            Glyph = "本",
                            Meta = "自定义模型文件",
                            SizeMB = sizeMb,
                            IsKnown = false,
                            IsInstalled = true,
                            IsCurrent = string.Equals(id, currentId, StringComparison.OrdinalIgnoreCase),
                            InstalledPath = path,
                        });
                    }
                }
            }
            catch
            {
                // 目录不可读时仅展示已知列表
            }
            return result;
        }

        /// <summary>
        /// tinyasr 的 C API 需要未压缩的 .tzf / .onnx。
        /// 对 .gz 源文件解压到缓存目录（第二次启动直接复用），非 .gz 直接返回原路径。
        /// </summary>
        public static string EnsureRawFile(string sourcePath, string cacheDir, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
                {
                    error = "模型文件不存在";
                    return null;
                }
                if (!sourcePath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
                {
                    return sourcePath;
                }

                Directory.CreateDirectory(cacheDir);
                string rawName = Path.GetFileNameWithoutExtension(sourcePath);
                string dest = Path.Combine(cacheDir, rawName);
                string tmp = dest + ".tmp-" + System.Diagnostics.Process.GetCurrentProcess().Id;

                var srcInfo = new FileInfo(sourcePath);
                var dstInfo = new FileInfo(dest);
                if (dstInfo.Exists && dstInfo.Length > 0 && dstInfo.LastWriteTimeUtc >= srcInfo.LastWriteTimeUtc)
                {
                    return dest;
                }

                // 清理上次异常退出遗留的临时文件
                try
                {
                    foreach (var stale in Directory.GetFiles(cacheDir, rawName + ".tmp-*"))
                    {
                        try { File.Delete(stale); } catch { }
                    }
                }
                catch { }

                using (var input = File.OpenRead(sourcePath))
                using (var gz = new GZipStream(input, CompressionMode.Decompress))
                using (var output = File.Create(tmp))
                {
                    gz.CopyTo(output, 1024 * 1024);
                    output.Flush(true);
                }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(tmp, dest);
                return dest;
            }
            catch (Exception ex)
            {
                error = "解压模型失败：" + ex.Message;
                return null;
            }
        }
    }
}
