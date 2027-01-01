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

        public static IEnumerable<string> CandidateUrls(string fileName)
        {
            yield return "https://raw.githubusercontent.com/dkaraush/tinyasr/main/models/" + fileName;
            yield return "https://github.com/dkaraush/tinyasr/raw/main/models/" + fileName;
            yield return "https://dkaraush.github.io/tinyasr/models/" + fileName;
        }
    }
}
