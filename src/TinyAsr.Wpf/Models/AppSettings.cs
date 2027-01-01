using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using TinyAsr.Wpf.Services;

namespace TinyAsr.Wpf.Models
{
    /// <summary>用户设置，保存在 %AppData%\TinyAsrWpf\settings.json。</summary>
    public sealed class AppSettings
    {
        public string Trigger { get; set; } = "rctrl";          // rctrl | ralt | menu | space | custom
        public int CustomTriggerVk { get; set; } = 0;           // 自定义触发键虚拟键码（Trigger=custom 时生效；0=未设置）
        public int SpaceThresholdMs { get; set; } = 350;
        // 默认用剪贴板粘贴：SendInput Unicode 会被部分中文输入法拦截（丢空格/候选变化），粘贴更稳
        public string InjectMethod { get; set; } = "paste";    // keysym | paste | clipboard
        public bool AppendSpace { get; set; } = true;
        public bool HideOnStart { get; set; } = true;
        public bool ShowOverlay { get; set; } = true;
        public bool CloseToTray { get; set; } = true;
        public bool AutoStart { get; set; } = false;            // 开机自动启动（登录时）
        public bool RunAsAdmin { get; set; } = false;           // 默认以标准权限启动；仅向管理员窗口输入时才需开启管理员模式
        public bool FilterFillers { get; set; } = true;         // 过滤语气词（嗯、呃、哦…；单个“啊”保留）
        public bool OnboardingDone { get; set; } = false;        // 是否已看过（或已有可用环境自动跳过）首次使用引导
        public int MicrophoneIndex { get; set; } = -1;          // -1 = 跟随系统默认输入设备；否则为 waveIn 设备索引
        public string MicrophoneName { get; set; } = "";        // 设备名称（用于设备重排/插拔后重新定位）
        public int Threads { get; set; } = 4;
        public string Language { get; set; } = "auto";
        public string ModelDir { get; set; } = "";
        public string ModelSource { get; set; } = ModelCatalog.SourceAuto; // auto | mirror | official（下载源）
        public string SelectedModelId { get; set; } = "zh.tzf";

        public static string ConfigDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TinyAsrWpf"); }
        }

        public static string ConfigPath
        {
            get { return Path.Combine(ConfigDir, "settings.json"); }
        }

        public static string CacheDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TinyAsrWpf", "cache"); }
        }

        public static string DefaultModelDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TinyAsrWpf", "models");
        }

        public string ResolveModelDir()
        {
            return string.IsNullOrWhiteSpace(ModelDir) ? DefaultModelDir() : ModelDir.Trim();
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var raw = File.ReadAllText(ConfigPath, Encoding.UTF8);
                    var s = new JavaScriptSerializer().Deserialize<AppSettings>(raw) ?? new AppSettings();
                    s.Normalize();
                    return s;
                }
            }
            catch
            {
                // 配置损坏时回退默认值
            }
            var def = new AppSettings();
            def.ModelDir = DefaultModelDir();
            return def;
        }

        public void Normalize()
        {
            if (Trigger != "rctrl" && Trigger != "ralt" && Trigger != "menu" && Trigger != "space" && Trigger != "custom") Trigger = "rctrl";
            if (!TriggerService.IsCustomKeyAllowed(CustomTriggerVk)) CustomTriggerVk = 0;
            if (Trigger == "custom" && CustomTriggerVk == 0) Trigger = "rctrl";
            if (InjectMethod != "keysym" && InjectMethod != "paste" && InjectMethod != "clipboard") InjectMethod = "paste";
            if (SpaceThresholdMs < 150) SpaceThresholdMs = 150;
            if (SpaceThresholdMs > 1500) SpaceThresholdMs = 1500;
            if (Threads < 1) Threads = 1;
            if (Threads > 16) Threads = 16;
            if (string.IsNullOrWhiteSpace(ModelDir)) ModelDir = DefaultModelDir();
            ModelSource = ModelCatalog.NormalizeSource(ModelSource);
            if (Language == null) Language = "auto";
            if (string.IsNullOrEmpty(SelectedModelId)) SelectedModelId = "zh.tzf";
            if (MicrophoneIndex < -1) MicrophoneIndex = -1;
            if (MicrophoneName == null) MicrophoneName = "";
            if (MicrophoneIndex < 0) MicrophoneName = "";
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                var json = new JavaScriptSerializer().Serialize(this);
                File.WriteAllText(ConfigPath, json, new UTF8Encoding(false));
            }
            catch
            {
                // 保存失败不阻塞主流程
            }
        }
    }
}
