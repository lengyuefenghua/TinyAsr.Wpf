using System;
using System.Collections.Generic;
using System.Linq;

namespace TinyAsr.Wpf.Models
{
    public sealed class ModelInfo
    {
        public string Id { get; set; }              // 例如 zh.tzf
        public string DisplayName { get; set; }     // 例如 中文（普通话）
        public string Glyph { get; set; }           // 图标里的短文字
        public string Meta { get; set; }            // 语言说明
        public double SizeMB { get; set; }          // 约数，仅用于未开始下载时的展示
        public bool IsKnown { get; set; }
        public bool IsInstalled { get; set; }
        public bool IsCurrent { get; set; }
        public string InstalledPath { get; set; }
    }

    /// <summary>内置的官方模型目录（与 dkaraush/tinyasr 的 models/ 对应）。</summary>
    public static class ModelCatalog
    {
        public const string VadFileName = "silero_vad.onnx.gz";
        public const double VadSizeMB = 1.85;
        public const string DefaultModelId = "zh.tzf";

        public static readonly ModelInfo[] Known =
        {
            new ModelInfo { Id = "zh.tzf",        DisplayName = "中文（普通话）",              Glyph = "中", Meta = "简体 / 繁体",                       SizeMB = 35.5, IsKnown = true },
            new ModelInfo { Id = "yue.tzf",       DisplayName = "粤语",                        Glyph = "粤", Meta = "廣東話",                           SizeMB = 37.9, IsKnown = true },
            new ModelInfo { Id = "ja.tzf",        DisplayName = "日语",                        Glyph = "日", Meta = "日本語",                           SizeMB = 37.0, IsKnown = true },
            new ModelInfo { Id = "ko.tzf",        DisplayName = "韩语",                        Glyph = "한", Meta = "한국어",                           SizeMB = 36.0, IsKnown = true },
            new ModelInfo { Id = "en-fa.tzf",     DisplayName = "英语 & 波斯语",               Glyph = "EN", Meta = "English / فارسی",                 SizeMB = 28.7, IsKnown = true },
            new ModelInfo { Id = "en-ru-uk.tzf",  DisplayName = "英语、俄语、乌克兰语",        Glyph = "RU", Meta = "English / Русский / Українська",   SizeMB = 31.9, IsKnown = true },
            new ModelInfo { Id = "en-es-it-pt.tzf", DisplayName = "英语、西班牙语、意大利语、葡萄牙语", Glyph = "ES", Meta = "EN / ES / IT / PT",        SizeMB = 30.7, IsKnown = true },
            new ModelInfo { Id = "fr-de.tzf",     DisplayName = "法语 & 德语",                 Glyph = "FR", Meta = "Français / Deutsch",               SizeMB = 30.8, IsKnown = true },
            new ModelInfo { Id = "ar.tzf",        DisplayName = "阿拉伯语",                    Glyph = "AR", Meta = "العربية",                          SizeMB = 29.8, IsKnown = true },
            new ModelInfo { Id = "vi.tzf",        DisplayName = "越南语",                      Glyph = "VI", Meta = "Tiếng Việt",                      SizeMB = 35.1, IsKnown = true },
            new ModelInfo { Id = "th-lo.tzf",     DisplayName = "泰语 & 老挝语",               Glyph = "TH", Meta = "ไทย / ລາວ",                        SizeMB = 35.1, IsKnown = true },
        };

        public static ModelInfo FindKnown(string id)
        {
            return Known.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public const string SourceAuto = "auto";         // 官方优先，连接失败 / 超时 / 过慢时切国内镜像
        public const string SourceMirror = "mirror";     // 国内镜像优先，失败时回退官方
        public const string SourceOfficial = "official"; // 仅 GitHub 官方源

        private const string OfficialRawBase = "https://raw.githubusercontent.com/dkaraush/tinyasr/main/models/";
        private const string OfficialGithubBase = "https://github.com/dkaraush/tinyasr/raw/main/models/";
        private const string OfficialPagesBase = "https://dkaraush.github.io/tinyasr/models/";

        // 国内可访问的 GitHub 加速节点（gh-proxy 公益镜像）：在官方下载地址前加前缀即可转发。
        // 它们是第三方服务，可能限流或变动；仅转发下载，失败时会自动尝试其余候选地址。
        public static readonly string[] MirrorPrefixes =
        {
            "https://gh-proxy.com/",
            "https://hk.gh-proxy.org/",
            "https://ghproxy.net/",
        };

        /// <summary>给 GitHub 官方下载地址依次套上国内镜像前缀（用于模型、VAD 与更新包下载）。</summary>
        public static IEnumerable<string> MirrorUrls(string officialUrl)
        {
            if (string.IsNullOrEmpty(officialUrl)) yield break;
            foreach (var prefix in MirrorPrefixes) yield return prefix + officialUrl;
        }

        public static string NormalizeSource(string source)
        {
            if (string.Equals(source, SourceMirror, StringComparison.OrdinalIgnoreCase)) return SourceMirror;
            if (string.Equals(source, SourceOfficial, StringComparison.OrdinalIgnoreCase)) return SourceOfficial;
            return SourceAuto;
        }

        /// <summary>按下载源模式返回候选地址（按优先级排序，失败时由调用方依次重试）。</summary>
        public static IEnumerable<string> CandidateUrls(string fileName, string source = SourceAuto)
        {
            string officialRaw = OfficialRawBase + fileName;
            string officialGithub = OfficialGithubBase + fileName;
            string officialPages = OfficialPagesBase + fileName;
            var mirrors = new List<string>(MirrorPrefixes.Length);
            foreach (var prefix in MirrorPrefixes) mirrors.Add(prefix + officialRaw);

            string mode = NormalizeSource(source);
            if (mode == SourceOfficial)
            {
                yield return officialRaw;
                yield return officialGithub;
                yield return officialPages;
                yield break;
            }
            if (mode == SourceMirror)
            {
                foreach (var m in mirrors) yield return m;
                yield return officialRaw;
                yield return officialGithub;
                yield return officialPages;
                yield break;
            }

            // 自动：官方直连优先；官方第一个地址失败/超时/过慢就插入一个镜像，避免受限网络里把三个官方地址依次等完
            yield return officialRaw;
            yield return mirrors[0];
            yield return officialGithub;
            yield return mirrors[1];
            yield return officialPages;
            for (int i = 2; i < mirrors.Count; i++) yield return mirrors[i];
        }
    }
}
