using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;

namespace TinyAsr.Updater
{
    public sealed class UpdateApplyResult
    {
        public bool Success { get; set; }
        public bool RolledBack { get; set; }
        public string Error { get; set; } = "";
        public int FilesReplaced { get; set; }
        public int FilesAdded { get; set; }
    }

    /// <summary>
    /// 自动更新核心：校验并解压发布包，备份旧文件后覆盖程序目录里的文件；
    /// 失败时回滚已修改的文件，并在 Finally 中清理临时目录、备份与更新包。
    /// </summary>
    public static class UpdateApplier
    {
        public const string PackageFolderName = "TinyAsr.Wpf-win-x64";
        public const string MainExeName = "TinyAsr.Wpf.exe";
        public const string UpdaterExeName = "TinyAsr.Updater.exe";

        private const long MaxExtractedBytes = 300L * 1024 * 1024;
        private const int MaxZipEntries = 500;

        private sealed class FileChange
        {
            public string Relative;
            public string Dest;
            public string Backup;
            public bool ExistedBefore;
        }

        public static string NormalizeDirectory(string dir)
        {
            string full = Path.GetFullPath(dir);
            if (full.Length > 3) full = full.TrimEnd('\\', '/');
            return full;
        }

        public static bool IsAdministrator()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        /// <summary>通过创建并删除探针文件判断程序目录是否可写。</summary>
        public static bool CanWriteDirectory(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            string probe = Path.Combine(dir, ".tinyasr-write-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.WriteByte(0);
                }
                return true;
            }
            catch { return false; }
            finally { try { if (File.Exists(probe)) File.Delete(probe); } catch { } }
        }

        public static string ComputeFileSha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new System.Text.StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>
        /// 应用更新包：成功返回 Success；失败返回 Error 并在可能时回滚。
        /// 无论成功失败都会清理临时目录、备份目录、下载的 zip 与 .part。
        /// </summary>
        public static UpdateApplyResult Apply(string zipPath, string targetDir, string expectedVersion, string expectedSha256, Action<string> log = null)
        {
            var result = new UpdateApplyResult();
            var changes = new List<FileChange>();
            Action<string> writeLog = m => { if (log != null) { try { log(m); } catch { } } };
            string workRoot = Path.Combine(Path.GetTempPath(), "TinyAsr.Wpf-updater");
            string runDir = Path.Combine(workRoot, "work-" + Guid.NewGuid().ToString("N"));
            string staging = Path.Combine(runDir, "staging");
            string backup = Path.Combine(runDir, "backup");
            try
            {
                if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
                    throw new FileNotFoundException("更新包不存在", zipPath ?? "");
                if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
                    throw new DirectoryNotFoundException("程序目录不存在");
                targetDir = NormalizeDirectory(targetDir);
                string targetRoot = targetDir.EndsWith("\\", StringComparison.Ordinal) ? targetDir : targetDir + "\\";

                writeLog("开始校验更新包：" + zipPath);
                if (!string.IsNullOrWhiteSpace(expectedSha256))
                {
                    string actual = ComputeFileSha256(zipPath);
                    if (!string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("更新包 SHA-256 校验失败");
                    writeLog("SHA-256 校验通过：" + actual);
                }

                Directory.CreateDirectory(staging);
                string stagingRoot = NormalizeDirectory(staging) + "\\";
                long totalBytes = 0;
                int entryCount = 0;
                using (var archive = ZipFile.OpenRead(zipPath))
                {
                    foreach (var entry in archive.Entries)
                    {
                        entryCount++;
                        if (entryCount > MaxZipEntries) throw new InvalidDataException("更新包文件数量过多");
                        string raw = (entry.FullName ?? "").Replace('/', '\\');
                        if (raw.Length == 0) continue;
                        if (raw.EndsWith("\\", StringComparison.Ordinal)) continue; // 目录项
                        if (raw.StartsWith("\\", StringComparison.Ordinal) || Path.IsPathRooted(raw) || raw.IndexOf(':') >= 0)
                            throw new InvalidDataException("更新包包含非法路径：" + entry.FullName);
                        string[] parts = raw.Split('\\');
                        for (int i = 0; i < parts.Length; i++)
                        {
                            if (parts[i].Length == 0 || parts[i] == "." || parts[i] == "..")
                                throw new InvalidDataException("更新包包含非法路径：" + entry.FullName);
                        }
                        if (!string.Equals(parts[0], PackageFolderName, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("更新包目录结构不正确：顶层文件夹必须是 " + PackageFolderName);
                        totalBytes += entry.Length;
                        if (totalBytes > MaxExtractedBytes) throw new InvalidDataException("更新包内容过大");
                        string dest = Path.GetFullPath(Path.Combine(staging, raw));
                        if (!dest.StartsWith(stagingRoot, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("更新包包含非法路径：" + entry.FullName);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        entry.ExtractToFile(dest, true);
                    }
                }

                string packageRoot = Path.Combine(staging, PackageFolderName);
                if (!Directory.Exists(packageRoot)) throw new InvalidDataException("更新包缺少 " + PackageFolderName + " 文件夹");
                string[] required = { MainExeName, "TinyAsr.Wpf.exe.config", "tinyasr.dll", UpdaterExeName };
                foreach (string rf in required)
                {
                    string p = Path.Combine(packageRoot, rf);
                    if (!File.Exists(p) || new FileInfo(p).Length == 0)
                        throw new InvalidDataException("更新包缺少必需文件：" + rf);
                }
                if (!string.IsNullOrWhiteSpace(expectedVersion) && !VersionMatches(Path.Combine(packageRoot, MainExeName), expectedVersion))
                    throw new InvalidDataException("更新包版本与预期不一致（预期 " + expectedVersion + "）");
                writeLog("更新包内容校验通过，准备替换文件");

                var files = Directory.GetFiles(packageRoot, "*", SearchOption.AllDirectories)
                    .Select(f => new { Full = f, Rel = f.Substring(packageRoot.Length).TrimStart('\\') })
                    .OrderBy(x => string.Equals(x.Rel, MainExeName, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(x => string.Equals(x.Rel, UpdaterExeName, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(x => x.Rel, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (files.Count == 0) throw new InvalidDataException("更新包为空");

                foreach (var f in files)
                {
                    string dest = Path.GetFullPath(Path.Combine(targetDir, f.Rel));
                    if (!dest.StartsWith(targetRoot, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("更新包包含非法目标路径：" + f.Rel);
                    bool existed = File.Exists(dest);
                    var change = new FileChange
                    {
                        Relative = f.Rel,
                        Dest = dest,
                        Backup = Path.Combine(backup, f.Rel),
                        ExistedBefore = existed,
                    };
                    changes.Add(change);
                    if (existed)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(change.Backup));
                        File.Copy(dest, change.Backup, true);
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    if (existed) { try { File.SetAttributes(dest, FileAttributes.Normal); } catch { } }
                    File.Copy(f.Full, dest, true);
                    if (existed) result.FilesReplaced++; else result.FilesAdded++;
                }

                result.Success = true;
                writeLog("文件替换完成：覆盖 " + result.FilesReplaced + " 个，新增 " + result.FilesAdded + " 个");
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                writeLog("更新失败：" + ex.Message);
                bool rollbackOk = true;
                for (int i = changes.Count - 1; i >= 0; i--)
                {
                    var c = changes[i];
                    try
                    {
                        if (c.ExistedBefore)
                        {
                            if (File.Exists(c.Backup))
                            {
                                try { if (File.Exists(c.Dest)) File.SetAttributes(c.Dest, FileAttributes.Normal); } catch { }
                                File.Copy(c.Backup, c.Dest, true);
                            }
                        }
                        else if (File.Exists(c.Dest))
                        {
                            File.Delete(c.Dest);
                        }
                    }
                    catch (Exception rex)
                    {
                        rollbackOk = false;
                        writeLog("回滚失败：" + c.Relative + " · " + rex.Message);
                    }
                }
                result.RolledBack = rollbackOk;
                if (changes.Count > 0) writeLog(rollbackOk ? "已回滚所有被修改的文件" : "回滚未完全成功，请查看日志");
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(zipPath))
                {
                    TryDeleteFile(zipPath);
                    TryDeleteFile(zipPath + ".part");
                }
                TryDeleteDirectory(runDir);
                try
                {
                    if (Directory.Exists(workRoot) && Directory.GetFileSystemEntries(workRoot).Length == 0)
                        Directory.Delete(workRoot);
                }
                catch { }
            }
            return result;
        }

        private static bool VersionMatches(string exePath, string expectedVersion)
        {
            string s = (expectedVersion ?? "").Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
            Version expected;
            if (!Version.TryParse(s, out expected)) return false;
            var fvi = FileVersionInfo.GetVersionInfo(exePath);
            int build = expected.Build < 0 ? 0 : expected.Build;
            return fvi.FileMajorPart == expected.Major && fvi.FileMinorPart == expected.Minor && fvi.FileBuildPart == build;
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void TryDeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }
    }
}
